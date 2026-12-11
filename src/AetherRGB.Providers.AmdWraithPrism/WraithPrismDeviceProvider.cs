using AetherRGB.Core.Devices;
using AetherRGB.Core.Diagnostics;

namespace AetherRGB.Providers.AmdWraithPrism;

/// <summary>Direkter USB/HID-Treiber für den AMD Wraith Prism (Cooler-Master-Kühler mit Logo-, Fan-
/// und 15-LED-Ring-Zone), ohne OpenRGB. Protokoll ist 1:1 aus OpenRGB übernommen und dort bereits
/// gegen echte Hardware verifiziert (siehe <see cref="WraithPrismProtocol"/>) — nur der geräteseitige
/// Direct-Modus wird genutzt, keine der eingebauten Effekte (Breathing/Rainbow/...).</summary>
public sealed class WraithPrismDeviceProvider : IDeviceProvider, IProviderLog
{
    public string ProviderId => "amdwraithprism";
    public bool IsConnected { get; private set; }

    public event Action<LogLevel, string>? Log;

    private readonly WraithPrismHidTransport _transport = new();
    private static readonly int[] LogoFanLedIds = { WraithPrismProtocol.LogoLedId, WraithPrismProtocol.FanLedId };

    public Task ConnectAsync(CancellationToken ct = default)
    {
        void Diag(string msg) => Log?.Invoke(LogLevel.Debug, $"[amdwraithprism] {msg}");

        IsConnected = _transport.TryOpen(Diag);
        if (!IsConnected)
        {
            Log?.Invoke(LogLevel.Warning, "AMD Wraith Prism: kein passendes HID-Gerät gefunden oder Öffnen fehlgeschlagen.");
            return Task.CompletedTask;
        }

        // In den Direct-Modus schalten, damit SetZoneColorAsync sofort wirkt statt vom gerätesietigen
        // Effekt überschrieben zu werden.
        _transport.WriteAndRead(WraithPrismProtocol.BuildEnableCommand(direct: true), Diag);
        _transport.WriteAndRead(WraithPrismProtocol.BuildApplyCommand(), Diag);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<RgbDevice>> GetDevicesAsync(CancellationToken ct = default)
    {
        if (!IsConnected) return Task.FromResult<IReadOnlyList<RgbDevice>>(Array.Empty<RgbDevice>());

        var device = new RgbDevice
        {
            Id = $"{ProviderId}:cooler",
            Name = "AMD Wraith Prism",
            Vendor = DeviceVendor.Generic,
            Zones = new[]
            {
                new LedZone { Index = 0, Name = "Logo", LedCount = 1 },
                new LedZone { Index = 1, Name = "Fan", LedCount = 1 },
                new LedZone { Index = 2, Name = "Ring", LedCount = WraithPrismProtocol.RingLedIds.Length }
            },
            IsOnline = true
        };
        return Task.FromResult<IReadOnlyList<RgbDevice>>(new[] { device });
    }

    public Task SetZoneColorAsync(string deviceId, int zoneIndex, RgbColor color, CancellationToken ct = default)
    {
        if (!IsConnected) return Task.CompletedTask;
        void Diag(string msg) => Log?.Invoke(LogLevel.Debug, $"[amdwraithprism] {msg}");

        switch (zoneIndex)
        {
            case 0: // Logo
                _transport.WriteAndRead(WraithPrismProtocol.BuildDirectPacket(new[] { WraithPrismProtocol.LogoLedId }, new[] { color }), Diag);
                break;
            case 1: // Fan
                _transport.WriteAndRead(WraithPrismProtocol.BuildDirectPacket(new[] { WraithPrismProtocol.FanLedId }, new[] { color }), Diag);
                break;
            case 2: // Ring (Sammelfarbe für alle 15 LEDs)
                var colors = Enumerable.Repeat(color, WraithPrismProtocol.RingLedIds.Length).ToArray();
                _transport.WriteAndRead(WraithPrismProtocol.BuildDirectPacket(WraithPrismProtocol.RingLedIds, colors), Diag);
                break;
        }
        return Task.CompletedTask;
    }

    public Task SetZoneColorsAsync(string deviceId, int zoneIndex, IReadOnlyList<RgbColor> colors, CancellationToken ct = default)
    {
        if (!IsConnected || colors.Count == 0) return Task.CompletedTask;
        void Diag(string msg) => Log?.Invoke(LogLevel.Debug, $"[amdwraithprism] {msg}");

        switch (zoneIndex)
        {
            case 0:
                _transport.WriteAndRead(WraithPrismProtocol.BuildDirectPacket(new[] { WraithPrismProtocol.LogoLedId }, new[] { colors[0] }), Diag);
                break;
            case 1:
                _transport.WriteAndRead(WraithPrismProtocol.BuildDirectPacket(new[] { WraithPrismProtocol.FanLedId }, new[] { colors[0] }), Diag);
                break;
            case 2:
                var ringCount = WraithPrismProtocol.RingLedIds.Length;
                var ringColors = new RgbColor[ringCount];
                for (int i = 0; i < ringCount; i++) ringColors[i] = colors[i % colors.Count];
                _transport.WriteAndRead(WraithPrismProtocol.BuildDirectPacket(WraithPrismProtocol.RingLedIds, ringColors), Diag);
                break;
        }
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _transport.Dispose();
        return ValueTask.CompletedTask;
    }
}
