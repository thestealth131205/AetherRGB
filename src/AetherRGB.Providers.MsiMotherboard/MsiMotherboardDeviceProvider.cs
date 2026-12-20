using AetherRGB.Core.Devices;
using AetherRGB.Core.Diagnostics;

namespace AetherRGB.Providers.MsiMotherboard;

/// <summary>Direkter USB/HID-Treiber für MSI-Mystic-Light-Mainboards (112-Byte-Feature-Report-
/// Generation und — für verifizierte Boards — 185-Byte-Generation im Per-LED-Modus, siehe
/// <see cref="MsiMotherboard185Device"/>), ohne OpenRGB und ohne MSI Center. Protokoll 1:1 aus dem quelloffenen, OpenRGB-eigenen Treiber übernommen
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
    private MsiMotherboard185Device? _device185;

    /// <summary>185-Byte-Generation (Per-LED-Direktmodus) zulassen. Aus, solange das MSI-SDK-Backend
    /// dieselben Header über MSI Center steuert.</summary>
    public bool Enable185 { get; set; } = true;
    /// <summary>LED-Anzahl JRAINBOW1/2; 0 = im Board hinterlegten Wert verwenden.</summary>
    public int JRainbow1Leds { get; set; }
    public int JRainbow2Leds { get; set; }
    public int MaxFps { get; set; } = 30;

    private static readonly string[] Zones185 = { "Onboard / PCH", "JRGB1", "JRAINBOW1", "JRAINBOW2" };

    private static readonly (string Name, MsiZone112 Zone)[] SingleLedZones =
    {
        ("JRGB1", MsiZone112.JRgb1),
        ("JRAINBOW1", MsiZone112.JRainbow1),
        ("JCORSAIR", MsiZone112.JCorsair),
    };

    public Task ConnectAsync(CancellationToken ct = default)
    {
        void Diag(string msg) => Log?.Invoke(LogLevel.Debug, $"[msimotherboard] {msg}");
        if (IsConnected) return Task.CompletedTask;
        IsConnected = _device.TryOpen(Diag);
        if (IsConnected)
        {
            Log?.Invoke(LogLevel.Info, $"MSI Mainboard: verbunden ('{_device.ProductName}').");
            return Task.CompletedTask;
        }

        if (Enable185)
        {
            var d = new MsiMotherboard185Device
            {
                MaxFps = MaxFps,
                Diag = msg => Log?.Invoke(LogLevel.Debug, $"[msimotherboard] {msg}")
            };
            if (d.TryOpen(JRainbow1Leds, JRainbow2Leds))
            {
                _device185 = d;
                IsConnected = true;
                Log?.Invoke(LogLevel.Info, $"MSI Mainboard: {d.BoardName} per USB-HID verbunden (185-Byte-Generation, Per-LED).");
                if (IsMysticLightServiceRunning())
                    Log?.Invoke(LogLevel.Warning, "MSI Mainboard: Der MSI-Center-Dienst (Mystic_Light_Service) läuft und kann die Board-LEDs zurücksetzen. In MSI Center Mystic Light nicht benutzen (aber auch nicht im BIOS „EZ LED Control“ abschalten, sonst bleibt alles dunkel).");
                return Task.CompletedTask;
            }
            d.Dispose();
        }

        Log?.Invoke(LogLevel.Warning, "MSI Mainboard: kein unterstützter Mystic-Light-Controller gefunden.");
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<RgbDevice>> GetDevicesAsync(CancellationToken ct = default)
    {
        if (!IsConnected) return Task.FromResult<IReadOnlyList<RgbDevice>>(Array.Empty<RgbDevice>());

        if (_device185 is { } d185)
        {
            int[] counts = { d185.OnboardLeds, d185.JrgbLeds, d185.JRainbow1Leds, d185.JRainbow2Leds };
            var z185 = new List<LedZone>();
            for (int i = 0; i < Zones185.Length; i++)
                if (counts[i] > 0) z185.Add(new LedZone { Index = i, Name = Zones185[i], LedCount = counts[i] });
            return Task.FromResult<IReadOnlyList<RgbDevice>>(new[]
            {
                new RgbDevice
                {
                    Id = $"{ProviderId}:device",
                    Name = $"MSI {d185.BoardName}",
                    Vendor = DeviceVendor.MsiMysticLight,
                    Zones = z185,
                    IsOnline = true
                }
            });
        }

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

        if (_device185 is not null)
        {
            Set185(zoneIndex, new[] { (color.R, color.G, color.B) });
            return Task.CompletedTask;
        }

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

        if (_device185 is not null)
        {
            Set185(zoneIndex, colors.Select(c => (c.R, c.G, c.B)).ToArray());
            return Task.CompletedTask;
        }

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

    private void Set185(int zoneIndex, IReadOnlyList<(byte R, byte G, byte B)> colors)
    {
        if (zoneIndex is < 0 or > 3) return;
        _device185!.SetColors((MsiMotherboard185Device.Area)zoneIndex, colors);
    }

    private static bool IsMysticLightServiceRunning()
    {
        try { return System.Diagnostics.Process.GetProcessesByName("Mystic_Light_Service").Length > 0 || System.Diagnostics.Process.GetProcessesByName("LEDKeeper2").Length > 0; }
        catch { return false; }
    }

    public ValueTask DisposeAsync()
    {
        _device.Dispose();
        _device185?.Dispose();
        _device185 = null;
        IsConnected = false;
        return ValueTask.CompletedTask;
    }
}
