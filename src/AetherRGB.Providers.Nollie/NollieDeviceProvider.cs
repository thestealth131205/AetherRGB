using System.Threading;
using AetherRGB.Core.Devices;
using AetherRGB.Core.Diagnostics;

namespace AetherRGB.Providers.Nollie;

/// <summary>Direkter USB/HID-Treiber für Nollie-ARGB-Hubs (auch unter Handelsmarken wie "Nobbie"
/// oder "Prism8" verkauft, baugleiche Hardware) — ohne OpenRGB als Zwischenschicht nötig.
///
/// Anders als beim Redragon-Provider ist dieses Protokoll kein Rateversuch: Die Vendor-/Produkt-IDs
/// und das Paketformat stammen 1:1 aus dem quelloffenen, gegen echte Hardware verifizierten
/// OpenRGB-Treiber (siehe <see cref="NollieDevices"/>). Die Suche ist deshalb standardmäßig aktiv,
/// ganz ohne manuelle Vendor-/Produkt-ID-Eingabe — ein angeschlossener Hub erscheint beim nächsten
/// "Geräte suchen" (oder automatisch beim regelmäßigen Hintergrund-Rescan) von selbst.</summary>
public sealed class NollieDeviceProvider : IDeviceProvider, IProviderLog
{
    public string ProviderId => "nollie";
    public bool IsConnected { get; private set; }

    /// <summary>0 = die vom erkannten Modell gemeldete Standard-LED-Zahl je Kanal verwenden (z. B.
    /// 126 beim Nollie 8CH). Überschreibbar, falls kürzere/längere Strips angeschlossen sind.</summary>
    public int LedsPerChannelOverride { get; set; }

    private int _targetFps = 30;

    /// <summary>Wiedergabe-/Ansteuerungsrate zum Hub (wie der FPS-Regler in der Nollie-Originalsoftware).
    /// Standard 30, geklemmt auf 1..80 — höhere Werte brachten am Original-Hub keinen sichtbaren
    /// Vorteil mehr und erhöhen nur unnötig die USB-Last.</summary>
    public int TargetFps
    {
        get => _targetFps;
        set => _targetFps = Math.Clamp(value, 1, 80);
    }

    public event Action<LogLevel, string>? Log;

    private readonly NollieHidTransport _transport = new();

    // Sende-Thread: neuester Frame je Kanal (Index = Zone), zuletzt gesendeter Stand zum Überspringen.
    private readonly object _gate = new();
    private readonly AutoResetEvent _wake = new(false);
    private RgbColor[]?[] _pending = Array.Empty<RgbColor[]?>();
    private RgbColor[]?[] _lastSent = Array.Empty<RgbColor[]?>();
    private Thread? _sender;
    private volatile bool _stopping;

    public Task ConnectAsync(CancellationToken ct = default)
    {
        IsConnected = _transport.TryOpen(msg => Log?.Invoke(LogLevel.Info, msg));
        _lastSent = Array.Empty<RgbColor[]?>(); // Nach (Neu-)Verbinden alles einmal vollständig senden.
        if (!IsConnected)
            Log?.Invoke(LogLevel.Debug, "Nollie: kein bekannter ARGB-Hub am USB gefunden (normal, falls keiner angeschlossen ist).");
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<RgbDevice>> GetDevicesAsync(CancellationToken ct = default)
    {
        if (!IsConnected || _transport.Spec is not { } spec)
            return Task.FromResult<IReadOnlyList<RgbDevice>>(Array.Empty<RgbDevice>());

        int ledsPerChannel = ResolveLedsPerChannel(spec);
        var zones = Enumerable.Range(0, spec.Channels)
            .Select(i => new LedZone { Index = i, Name = $"Kanal {i + 1}", LedCount = ledsPerChannel })
            .ToList();

        var device = new RgbDevice
        {
            Id = $"{ProviderId}:0",
            Name = spec.DisplayName,
            Vendor = DeviceVendor.Generic,
            Zones = zones,
            IsOnline = true
        };
        return Task.FromResult<IReadOnlyList<RgbDevice>>(new[] { device });
    }

    public Task SetZoneColorAsync(string deviceId, int zoneIndex, RgbColor color, CancellationToken ct = default)
    {
        if (_transport.Spec is not { } spec) return Task.CompletedTask;
        int leds = ResolveLedsPerChannel(spec);
        return SetZoneColorsAsync(deviceId, zoneIndex, Enumerable.Repeat(color, leds).ToList(), ct);
    }

    public Task SetZoneColorsAsync(string deviceId, int zoneIndex, IReadOnlyList<RgbColor> colors, CancellationToken ct = default)
    {
        if (!IsConnected || _transport.Spec is not { } spec || colors.Count == 0 || zoneIndex < 0 || zoneIndex >= spec.Channels)
            return Task.CompletedTask;

        // Nicht hier im Takt-Thread der Effekt-Engine schreiben: Die HID-Schreibzugriffe blockieren, und der Takt-Timer
        // feuert unabhängig davon weiter — dann stauen sich Frames im Threadpool und die LEDs laufen sekundenlang
        // hinterher. Stattdessen nur den neuesten Frame je Kanal ablegen; der Sende-Thread schickt ihn.
        lock (_gate)
        {
            if (_pending.Length != spec.Channels) _pending = new RgbColor[]?[spec.Channels];
            _pending[zoneIndex] = colors.ToArray();
        }
        EnsureSender();
        _wake.Set();
        return Task.CompletedTask;
    }

    private void EnsureSender()
    {
        if (_sender is not null) return;
        lock (_gate)
        {
            if (_sender is not null) return;
            _sender = new Thread(SendLoop) { IsBackground = true, Name = "Nollie-Sender" };
            _sender.Start();
        }
    }

    /// <summary>Schickt pro Durchlauf alle geänderten Kanäle und danach — wie OpenRGBs
    /// RGBController_Nollie::DeviceUpdateLEDs — genau einen „Anzeigen“-Befehl (FastSend). Zwischenstände, die
    /// während eines Durchlaufs eintreffen, werden verworfen (neuester Frame gewinnt), so entsteht kein Rückstau.</summary>
    private void SendLoop()
    {
        void Diag(string msg) => Log?.Invoke(LogLevel.Debug, $"[nollie] {msg}");
        var lastSendAt = DateTime.MinValue;
        while (!_stopping)
        {
            _wake.WaitOne(500);
            if (_stopping) break;

            // Auf die eingestellte Wiedergaberate drosseln (Standard 30 FPS, wie im Nollie-Original):
            // Liefert die Effekt-Engine schneller neue Frames, als der Hub abspielen soll, wird hier
            // gewartet statt jeden Frame durchzureichen — Zwischenstände gewinnt sowieso nur der neueste.
            double minIntervalMs = 1000.0 / TargetFps;
            double sinceLastMs = (DateTime.UtcNow - lastSendAt).TotalMilliseconds;
            if (sinceLastMs < minIntervalMs)
                Thread.Sleep((int)(minIntervalMs - sinceLastMs));
            if (_stopping) break;

            // Kurz warten, damit alle Kanäle desselben Engine-Takts in einem Durchlauf (mit einem Show) landen.
            Thread.Sleep(2);
            lastSendAt = DateTime.UtcNow;

            RgbColor[]?[] batch;
            lock (_gate)
            {
                batch = _pending;
                _pending = new RgbColor[]?[batch.Length];
            }
            if (_transport.Spec is not { } spec) continue;
            if (_lastSent.Length != batch.Length) _lastSent = new RgbColor[]?[batch.Length];

            try
            {
                bool sentAny = false;
                for (int zoneIndex = 0; zoneIndex < batch.Length; zoneIndex++)
                {
                    if (batch[zoneIndex] is not { } colors) continue;
                    // Unveränderte Kanäle (z. B. statische Farbe) nicht erneut übertragen.
                    if (_lastSent[zoneIndex] is { } last && last.AsSpan().SequenceEqual(colors)) continue;
                    SendChannel(spec, zoneIndex, colors, Diag);
                    _lastSent[zoneIndex] = colors;
                    sentAny = true;
                }
                if (sentAny && spec.Family == NollieProtocolFamily.FastSend)
                    _transport.WriteOutputReport(NollieHidProtocol.BuildFastSendShow(), Diag);
            }
            catch (Exception ex) { Diag("Senden fehlgeschlagen: " + ex.Message); }
        }
    }

    private void SendChannel(NollieDeviceSpec spec, int zoneIndex, IReadOnlyList<RgbColor> colors, Action<string> diag)
    {
        int channel = spec.ChannelIndex is { Count: > 0 } map && zoneIndex < map.Count ? map[zoneIndex] : zoneIndex;

        if (spec.Family == NollieProtocolFamily.HighSpeed)
        {
            bool flag1 = channel == NollieDevices.Flag1Channel;
            bool flag2 = channel == NollieDevices.Flag2Channel;
            var packet = NollieHidProtocol.BuildHighSpeedPacket(channel, colors, flag1, flag2);
            _transport.WriteOutputReport(packet, diag);
            // Original-Treiber wartet hier kurz, damit der Controller den Lastschalter (MOS)
            // sicher umschaltet, bevor das nächste Paket kommt — betrifft nur 2 von 32 Kanälen.
            if (flag1 || flag2) Thread.Sleep(8);
        }
        else
        {
            foreach (var packet in NollieHidProtocol.BuildFastSendPackets(spec, channel, colors))
                _transport.WriteOutputReport(packet, diag);
        }
    }

    private int ResolveLedsPerChannel(NollieDeviceSpec spec) =>
        LedsPerChannelOverride > 0 ? LedsPerChannelOverride : spec.DefaultLedsPerChannel;

    public ValueTask DisposeAsync()
    {
        _stopping = true;
        _wake.Set();
        _sender?.Join(1000);
        _transport.Dispose();
        _wake.Dispose();
        return ValueTask.CompletedTask;
    }
}
