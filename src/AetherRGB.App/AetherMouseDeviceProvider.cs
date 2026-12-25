// SPDX-License-Identifier: GPL-3.0-or-later
using AetherRGB.Core.Devices;

namespace AetherRGB.App;

/// <summary>Die RGB-Beleuchtung der AetherMouse als normales Gerät für die Effekt-Engine: sechs WS2812B unter der
/// Wabenschale, eine Zone. Die Farben gehen über die AetherMouse-Bridge (eigene DLL) per Vendor-HID an den Dongle und
/// von dort per Funk an die Maus; die Seite „Maus“ zeigt sie live an den echten LED-Positionen. Spielt die Maus eines
/// ihrer eigenen Beleuchtungsprofile (Tab „RGB“), zeigt sie diese Farben nicht.</summary>
internal sealed class AetherMouseDeviceProvider : IDeviceProvider
{
    public const string DeviceId = "aethermouse:mouse";

    private readonly AetherMouse.Bridge.AetherMouseService _service;
    private readonly byte[] _frame = new byte[AetherMouse.Bridge.AetherMouseService.LedCount * 3];

    public AetherMouseDeviceProvider(AetherMouse.Bridge.AetherMouseService service) => _service = service;

    public string ProviderId => "aethermouse";

    /// <summary>Das Gerät gibt es, sobald die Maus über den Dongle verbunden ist (schläft sie nur, bleibt es). Ohne Dongle
    /// oder mit ausgeschalteter Bridge verschwindet es aus der Geräteliste; eine Platzierung auf der Effekt-Fläche bleibt
    /// erhalten und wird wieder benutzt, sobald die Maus zurück ist.</summary>
    public bool IsConnected => _service.MouseConnected;

    public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;

    public Task<IReadOnlyList<RgbDevice>> GetDevicesAsync(CancellationToken ct = default)
    {
        if (!_service.MouseConnected)
            return Task.FromResult<IReadOnlyList<RgbDevice>>(Array.Empty<RgbDevice>());
        var device = new RgbDevice
        {
            Id = DeviceId,
            Name = "AetherMouse",
            Vendor = DeviceVendor.Generic,
            Zones = new[] { new LedZone { Index = 0, Name = "Beleuchtung", LedCount = AetherMouse.Bridge.AetherMouseService.LedCount } },
            IsOnline = true,
        };
        return Task.FromResult<IReadOnlyList<RgbDevice>>(new[] { device });
    }

    public Task SetZoneColorAsync(string deviceId, int zoneIndex, RgbColor color, CancellationToken ct = default)
    {
        lock (_frame)
        {
            for (int i = 0; i < _frame.Length; i += 3)
            {
                _frame[i] = color.R;
                _frame[i + 1] = color.G;
                _frame[i + 2] = color.B;
            }
            _service.SetLedColors(_frame);
        }
        return Task.CompletedTask;
    }

    public Task SetZoneColorsAsync(string deviceId, int zoneIndex, IReadOnlyList<RgbColor> colors, CancellationToken ct = default)
    {
        lock (_frame)
        {
            Array.Clear(_frame);
            int n = Math.Min(colors.Count, AetherMouse.Bridge.AetherMouseService.LedCount);
            for (int i = 0; i < n; i++)
            {
                _frame[3 * i] = colors[i].R;
                _frame[3 * i + 1] = colors[i].G;
                _frame[3 * i + 2] = colors[i].B;
            }
            _service.SetLedColors(_frame);
        }
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask; // die Bridge gehört dem Hauptfenster
}
