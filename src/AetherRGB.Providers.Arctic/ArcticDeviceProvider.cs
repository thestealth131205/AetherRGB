using AetherRGB.Core.Devices;
using AetherRGB.Core.Diagnostics;

namespace AetherRGB.Providers.Arctic;

/// <summary>Direkter Seriell-Treiber für den Arctic-4-Kanal-RGB-Controller (CH341-USB-Seriell-Adapter),
/// ohne OpenRGB als Zwischenschicht. Protokoll ist 1:1 aus OpenRGB übernommen und dort bereits
/// gegen echte Hardware verifiziert (siehe <see cref="ArcticProtocol"/>) — anders als beim
/// Redragon-Provider ist hier kein "sicherer Test zuerst" nötig.
///
/// Der Controller braucht laut Originaltreiber mindestens alle 1000ms ein Update, sonst schaltet er
/// ab — ein Keepalive-Thread wiederholt deshalb die letzte Farbe, wenn länger nichts gesendet wurde.</summary>
public sealed class ArcticDeviceProvider : IDeviceProvider, IProviderLog
{
    public string ProviderId => "arctic";
    public bool IsConnected { get; private set; }

    public event Action<LogLevel, string>? Log;

    private static readonly TimeSpan KeepaliveInterval = TimeSpan.FromMilliseconds(500);

    private readonly ArcticSerialTransport _transport = new();
    private RgbColor[] _lastColors = CreateDefaultColors();
    private DateTime _lastUpdateUtc = DateTime.MinValue;
    private CancellationTokenSource? _keepaliveCts;
    private Task? _keepaliveTask;

    private static RgbColor[] CreateDefaultColors() =>
        Enumerable.Repeat(RgbColor.Black, ArcticProtocol.ChannelCount).ToArray();

    public Task ConnectAsync(CancellationToken ct = default)
    {
        void Diag(string msg) => Log?.Invoke(LogLevel.Debug, $"[arctic] {msg}");

        foreach (var portName in ArcticSerialTransport.FindCandidatePorts())
        {
            using var candidate = new ArcticSerialTransport();
            if (!candidate.TryOpen(portName, Diag)) continue;

            try
            {
                candidate.Port!.Write(ArcticProtocol.BuildIdentifyCommand(), 0, ArcticProtocol.BuildIdentifyCommand().Length);
                Thread.Sleep(100);
                var response = new byte[15];
                int read = candidate.Port.Read(response, 0, response.Length);
                if (read == response.Length && ArcticProtocol.IsValidIdentifyResponse(response))
                {
                    candidate.Dispose();
                    if (_transport.TryOpen(portName, Diag))
                    {
                        IsConnected = true;
                        StartKeepalive();
                        Log?.Invoke(LogLevel.Info, $"Arctic: Controller auf {portName} gefunden und verbunden.");
                        return Task.CompletedTask;
                    }
                }
            }
            catch (Exception ex)
            {
                Diag($"Identify auf {portName} fehlgeschlagen: {ex.Message}");
            }
        }

        IsConnected = false;
        Log?.Invoke(LogLevel.Warning, "Arctic: kein Controller gefunden (CH341-USB-Seriell-Adapter mit gültiger IDENTIFY-Antwort).");
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<RgbDevice>> GetDevicesAsync(CancellationToken ct = default)
    {
        if (!IsConnected || _transport.Port is null)
            return Task.FromResult<IReadOnlyList<RgbDevice>>(Array.Empty<RgbDevice>());

        var zones = new LedZone[ArcticProtocol.ChannelCount];
        for (int i = 0; i < zones.Length; i++)
            zones[i] = new LedZone { Index = i, Name = $"LED-Strip-Kanal {i}", LedCount = 1 };

        var device = new RgbDevice
        {
            Id = $"{ProviderId}:{_transport.PortName}",
            Name = "Arctic RGB Controller (4 Kanäle)",
            Vendor = DeviceVendor.Generic,
            Zones = zones,
            IsOnline = true
        };
        return Task.FromResult<IReadOnlyList<RgbDevice>>(new[] { device });
    }

    public Task SetZoneColorAsync(string deviceId, int zoneIndex, RgbColor color, CancellationToken ct = default)
    {
        if (!IsConnected || zoneIndex < 0 || zoneIndex >= _lastColors.Length) return Task.CompletedTask;
        _lastColors[zoneIndex] = color;
        SendColors();
        return Task.CompletedTask;
    }

    public Task SetZoneColorsAsync(string deviceId, int zoneIndex, IReadOnlyList<RgbColor> colors, CancellationToken ct = default)
    {
        // Jede Zone ist nur 1 LED groß — die erste (einzige) Farbe reicht.
        if (colors.Count > 0) return SetZoneColorAsync(deviceId, zoneIndex, colors[0], ct);
        return Task.CompletedTask;
    }

    private void SendColors()
    {
        if (_transport.Port is not { IsOpen: true } port) return;
        try
        {
            var buffer = ArcticProtocol.BuildSetChannelsCommand(_lastColors);
            port.Write(buffer, 0, buffer.Length);
            _lastUpdateUtc = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            Log?.Invoke(LogLevel.Warning, $"Arctic: Senden fehlgeschlagen: {ex.Message}");
        }
    }

    private void StartKeepalive()
    {
        _keepaliveCts = new CancellationTokenSource();
        var token = _keepaliveCts.Token;
        _lastUpdateUtc = DateTime.UtcNow;
        _keepaliveTask = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                var sinceUpdate = DateTime.UtcNow - _lastUpdateUtc;
                if (sinceUpdate >= KeepaliveInterval)
                    SendColors();
                try { await Task.Delay(KeepaliveInterval, token); } catch (TaskCanceledException) { }
            }
        }, token);
    }

    public async ValueTask DisposeAsync()
    {
        if (_keepaliveCts is not null)
        {
            _keepaliveCts.Cancel();
            try { if (_keepaliveTask is not null) await _keepaliveTask; } catch (Exception) { }
            _keepaliveCts.Dispose();
        }
        _transport.Dispose();
    }
}
