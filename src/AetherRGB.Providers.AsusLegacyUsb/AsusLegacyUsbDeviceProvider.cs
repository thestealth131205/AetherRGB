using AetherRGB.Core.Devices;
using AetherRGB.Core.Diagnostics;

namespace AetherRGB.Providers.AsusLegacyUsb;

/// <summary>Direkter USB/HID-Treiber für ältere ASUS-Peripherie ohne Mystic-Light/Aura-Sync
/// (Strix-Claw-Maus, Sagaris-GK1100-Tastatur, Cerberus-Mech-Tastatur), ohne OpenRGB. Jedes der drei
/// Geräte wird unabhängig gesucht — es können auch mehrere gleichzeitig angeschlossen sein.
/// Protokolle sind 1:1 aus OpenRGB übernommen (siehe <see cref="StrixClawDevice"/>,
/// <see cref="SagarisKeyboardDevice"/>, <see cref="CerberusKeyboardDevice"/>).</summary>
public sealed class AsusLegacyUsbDeviceProvider : IDeviceProvider, IProviderLog
{
    public string ProviderId => "asuslegacyusb";
    public bool IsConnected { get; private set; }

    public event Action<LogLevel, string>? Log;

    private StrixClawDevice? _strixClaw;
    private SagarisKeyboardDevice? _sagaris;
    private CerberusKeyboardDevice? _cerberus;

    public Task ConnectAsync(CancellationToken ct = default)
    {
        void Diag(string msg) => Log?.Invoke(LogLevel.Debug, $"[asuslegacyusb] {msg}");

        var strixClaw = new StrixClawDevice();
        if (strixClaw.TryOpen(Diag)) _strixClaw = strixClaw;
        else strixClaw.Dispose();

        var sagaris = new SagarisKeyboardDevice();
        if (sagaris.TryOpen(Diag)) _sagaris = sagaris;
        else sagaris.Dispose();

        var cerberus = new CerberusKeyboardDevice();
        if (cerberus.TryOpen(Diag)) _cerberus = cerberus;
        else cerberus.Dispose();

        IsConnected = _strixClaw is not null || _sagaris is not null || _cerberus is not null;
        if (!IsConnected)
            Log?.Invoke(LogLevel.Warning, "ASUS-Legacy-USB: kein Strix-Claw/Sagaris/Cerberus-Gerät gefunden.");
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<RgbDevice>> GetDevicesAsync(CancellationToken ct = default)
    {
        var devices = new List<RgbDevice>();

        if (_strixClaw is not null)
            devices.Add(new RgbDevice
            {
                Id = $"{ProviderId}:strixclaw",
                Name = "ASUS ROG Strix Claw (nur An/Aus + Helligkeit, keine echte RGB-Farbe)",
                Vendor = DeviceVendor.AsusAura,
                Zones = new[]
                {
                    new LedZone { Index = 0, Name = "Scrollrad (an/aus)", LedCount = 1 },
                    new LedZone { Index = 1, Name = "Logo (nur Helligkeit)", LedCount = 1 }
                },
                IsOnline = true
            });

        if (_sagaris is not null)
            devices.Add(new RgbDevice
            {
                Id = $"{ProviderId}:sagaris",
                Name = "ASUS Sagaris GK1100 (7-Farben-Palette, 4-Bit je Kanal)",
                Vendor = DeviceVendor.AsusAura,
                Zones = new[] { new LedZone { Index = 0, Name = "Palette", LedCount = SagarisKeyboardDevice.ColorCount } },
                IsOnline = true
            });

        if (_cerberus is not null)
            devices.Add(new RgbDevice
            {
                Id = $"{ProviderId}:cerberus",
                Name = "ASUS Cerberus Mech (105 Tasten einzeln ansteuerbar)",
                Vendor = DeviceVendor.AsusAura,
                Zones = new[] { new LedZone { Index = 0, Name = "Tastatur", LedCount = CerberusKeyboardDevice.KeyCount } },
                IsOnline = true
            });

        return Task.FromResult<IReadOnlyList<RgbDevice>>(devices);
    }

    public Task SetZoneColorAsync(string deviceId, int zoneIndex, RgbColor color, CancellationToken ct = default)
    {
        switch (deviceId)
        {
            case var id when id == $"{ProviderId}:strixclaw":
                if (zoneIndex == 0) _strixClaw?.SetScrollWheelLed(color.R > 0 || color.G > 0 || color.B > 0);
                else if (zoneIndex == 1) _strixClaw?.SetLogoBrightness(Math.Max(color.R, Math.Max(color.G, color.B)));
                break;
            case var id when id == $"{ProviderId}:sagaris":
                _sagaris?.SetPalette(Enumerable.Repeat(color, SagarisKeyboardDevice.ColorCount).ToArray());
                break;
            case var id when id == $"{ProviderId}:cerberus":
                _cerberus?.SetAllKeys(Enumerable.Repeat(color, CerberusKeyboardDevice.KeyCount).ToArray());
                break;
        }
        return Task.CompletedTask;
    }

    public Task SetZoneColorsAsync(string deviceId, int zoneIndex, IReadOnlyList<RgbColor> colors, CancellationToken ct = default)
    {
        if (colors.Count == 0) return Task.CompletedTask;
        if (deviceId == $"{ProviderId}:sagaris") { _sagaris?.SetPalette(colors); return Task.CompletedTask; }
        if (deviceId == $"{ProviderId}:cerberus") { _cerberus?.SetAllKeys(colors); return Task.CompletedTask; }
        return SetZoneColorAsync(deviceId, zoneIndex, colors[0], ct);
    }

    public ValueTask DisposeAsync()
    {
        _strixClaw?.Dispose();
        _sagaris?.Dispose();
        _cerberus?.Dispose();
        return ValueTask.CompletedTask;
    }
}
