using AetherRGB.Core.Devices;
using AetherRGB.Core.Diagnostics;

namespace AetherRGB.Providers.AsusAuraCore;

/// <summary>Direkter USB/HID-Treiber für ASUS Aura Core (Tastatur mit 4 Zonen oder GA15DH-
/// Notebook-LED-Leiste mit 20 LEDs im echten Direct-Modus), ohne OpenRGB. Protokoll ist 1:1 aus
/// OpenRGB übernommen und dort bereits gegen echte Hardware verifiziert (siehe
/// <see cref="AuraCoreProtocol"/>).</summary>
public sealed class AuraCoreDeviceProvider : IDeviceProvider, IProviderLog
{
    public string ProviderId => "asusauracore";
    public bool IsConnected { get; private set; }

    public event Action<LogLevel, string>? Log;

    private readonly AuraCoreDevice _device = new();

    public Task ConnectAsync(CancellationToken ct = default)
    {
        void Diag(string msg) => Log?.Invoke(LogLevel.Debug, $"[asusauracore] {msg}");
        IsConnected = _device.TryOpen(Diag);
        if (!IsConnected)
            Log?.Invoke(LogLevel.Warning, "ASUS Aura Core: kein passendes Gerät gefunden oder Identifikation fehlgeschlagen.");
        else
            Log?.Invoke(LogLevel.Info, $"ASUS Aura Core: Gerätetyp {_device.Descriptor!.Type} erkannt ({_device.Descriptor.LedCount} LEDs).");
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<RgbDevice>> GetDevicesAsync(CancellationToken ct = default)
    {
        if (!IsConnected || _device.Descriptor is null) return Task.FromResult<IReadOnlyList<RgbDevice>>(Array.Empty<RgbDevice>());

        var descriptor = _device.Descriptor;
        var zoneName = descriptor.Type == AuraCoreProtocol.DeviceType.Keyboard ? "Tastatur" : "GA15DH-LED-Leiste";
        var device = new RgbDevice
        {
            Id = $"{ProviderId}:{descriptor.Type.ToString().ToLowerInvariant()}",
            Name = descriptor.Type == AuraCoreProtocol.DeviceType.Keyboard ? "ASUS Aura Core Tastatur" : "ASUS Aura Core GA15DH",
            Vendor = DeviceVendor.AsusAura,
            Zones = new[] { new LedZone { Index = 0, Name = zoneName, LedCount = descriptor.LedCount } },
            IsOnline = true
        };
        return Task.FromResult<IReadOnlyList<RgbDevice>>(new[] { device });
    }

    public Task SetZoneColorAsync(string deviceId, int zoneIndex, RgbColor color, CancellationToken ct = default)
    {
        if (!IsConnected || _device.Descriptor is null) return Task.CompletedTask;
        return SetZoneColorsAsync(deviceId, zoneIndex, Enumerable.Repeat(color, _device.Descriptor.LedCount).ToArray(), ct);
    }

    public Task SetZoneColorsAsync(string deviceId, int zoneIndex, IReadOnlyList<RgbColor> colors, CancellationToken ct = default)
    {
        if (!IsConnected || _device.Descriptor is null || colors.Count == 0) return Task.CompletedTask;

        if (_device.Descriptor.SupportsDirect)
        {
            var tuples = colors.Select(c => (c.R, c.G, c.B)).ToList();
            _device.SendDirectColors(tuples);
        }
        else
        {
            for (int i = 0; i < colors.Count && i < _device.Descriptor.LedCount; i++)
                _device.SendStaticUpdate(i, colors[i].R, colors[i].G, colors[i].B);
        }
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _device.Dispose();
        return ValueTask.CompletedTask;
    }
}
