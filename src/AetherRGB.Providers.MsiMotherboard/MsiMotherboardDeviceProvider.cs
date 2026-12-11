using AetherRGB.Core.Devices;
using AetherRGB.Core.Diagnostics;

namespace AetherRGB.Providers.MsiMotherboard;

/// <summary>Direkter USB/HID-Treiber für MSI-Mystic-Light-Mainboards (112-Byte-Feature-Report-
/// Generation), ohne OpenRGB. Protokoll 1:1 aus dem quelloffenen, OpenRGB-eigenen Treiber übernommen
/// (siehe <see cref="MsiMotherboard112Protocol"/>/<see cref="MsiMotherboard112Device"/>) — anders als
/// der ältere, ausdrücklich als experimentell/unverifiziert markierte Rateversuch in
/// <c>AetherRGB.Providers.MsiMysticLight</c> (<c>MsiMysticLightProtocol</c>), der bei MSI-Boards mangels
/// öffentlicher Spezifikation weiterhin als separate, eigenständige Option bestehen bleibt.
///
/// Zonen: JRGB1, JRAINBOW1, JCORSAIR (je 1 LED) und eine "Onboard LEDs"-Sammelzone mit bis zu 7
/// einzeln ansteuerbaren Teil-LEDs — exakt wie <c>RGBController_MSIMotherboard112::SetupZones</c>.</summary>
public sealed class MsiMotherboardDeviceProvider : IDeviceProvider, IProviderLog
{
    public string ProviderId => "msimotherboard";
    public bool IsConnected { get; private set; }

    public event Action<LogLevel, string>? Log;

    private readonly MsiMotherboard112Device _device = new();

    private static readonly (string Name, MsiZone112 Zone)[] SingleLedZones =
    {
        ("JRGB1", MsiZone112.JRgb1),
        ("JRAINBOW1", MsiZone112.JRainbow1),
        ("JCORSAIR", MsiZone112.JCorsair),
    };

    public Task ConnectAsync(CancellationToken ct = default)
    {
        void Diag(string msg) => Log?.Invoke(LogLevel.Debug, $"[msimotherboard] {msg}");
        IsConnected = _device.TryOpen(Diag);
        if (!IsConnected)
            Log?.Invoke(LogLevel.Warning, "MSI Mainboard: kein 112-Byte-Mystic-Light-Controller gefunden.");
        else
            Log?.Invoke(LogLevel.Info, $"MSI Mainboard: verbunden ('{_device.ProductName}').");
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<RgbDevice>> GetDevicesAsync(CancellationToken ct = default)
    {
        if (!IsConnected) return Task.FromResult<IReadOnlyList<RgbDevice>>(Array.Empty<RgbDevice>());

        var zones = new List<LedZone>();
        for (int i = 0; i < SingleLedZones.Length; i++)
            zones.Add(new LedZone { Index = i, Name = SingleLedZones[i].Name, LedCount = 1 });
        zones.Add(new LedZone { Index = SingleLedZones.Length, Name = "Onboard LEDs", LedCount = MsiMotherboard112Protocol.OnBoardLeds.Length });

        var device = new RgbDevice
        {
            Id = $"{ProviderId}:device",
            Name = "MSI Mystic Light Mainboard (112-Byte)",
            Vendor = DeviceVendor.MsiMysticLight,
            Zones = zones,
            IsOnline = true
        };
        return Task.FromResult<IReadOnlyList<RgbDevice>>(new[] { device });
    }

    public Task SetZoneColorAsync(string deviceId, int zoneIndex, RgbColor color, CancellationToken ct = default)
    {
        if (!IsConnected) return Task.CompletedTask;

        if (zoneIndex >= 0 && zoneIndex < SingleLedZones.Length)
        {
            _device.SetZoneColor(SingleLedZones[zoneIndex].Zone, color.R, color.G, color.B);
        }
        else if (zoneIndex == SingleLedZones.Length)
        {
            var colors = Enumerable.Repeat((color.R, color.G, color.B), MsiMotherboard112Protocol.OnBoardLeds.Length).ToArray();
            _device.SetOnBoardLedColors(colors);
        }
        return Task.CompletedTask;
    }

    public Task SetZoneColorsAsync(string deviceId, int zoneIndex, IReadOnlyList<RgbColor> colors, CancellationToken ct = default)
    {
        if (!IsConnected || colors.Count == 0) return Task.CompletedTask;

        if (zoneIndex >= 0 && zoneIndex < SingleLedZones.Length)
        {
            var c = colors[0];
            _device.SetZoneColor(SingleLedZones[zoneIndex].Zone, c.R, c.G, c.B);
        }
        else if (zoneIndex == SingleLedZones.Length)
        {
            _device.SetOnBoardLedColors(colors.Select(c => (c.R, c.G, c.B)).ToArray());
        }
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _device.Dispose();
        return ValueTask.CompletedTask;
    }
}
