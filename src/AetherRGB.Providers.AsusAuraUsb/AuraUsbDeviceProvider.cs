using AetherRGB.Core.Devices;
using AetherRGB.Core.Diagnostics;

namespace AetherRGB.Providers.AsusAuraUsb;

/// <summary>Direkter USB/HID-Treiber für ASUS-Aura-Mainboard-ARGB-Header und eigenständige
/// Addressable-/Terminal-USB-Controller, ohne OpenRGB — der "echte" ASUS-Aura-Mainboard-Fall, den
/// CLAUDE.md als Kernziel nennt. Nur Direct-Modus; Protokoll 1:1 aus OpenRGB übernommen (siehe
/// <see cref="AuraUsbProtocol"/>).
///
/// Addressable-Header melden ihre LED-Zahl nicht selbst (das weiß nur der Nutzer, der den Strip
/// angeschlossen hat) — <see cref="AddressableLedCountOverride"/> legt fest, wie viele LEDs pro
/// Header angenommen werden, analog zum Nollie-Provider.</summary>
public sealed class AuraUsbDeviceProvider : IDeviceProvider, IProviderLog
{
    public string ProviderId => "asusauraUsb";
    public bool IsConnected { get; private set; }
    public int AddressableLedCountOverride { get; set; } = 30;

    public event Action<LogLevel, string>? Log;

    private readonly AuraUsbDevice _device = new();
    private readonly HashSet<int> _initializedChannels = new();

    public Task ConnectAsync(CancellationToken ct = default)
    {
        void Diag(string msg) => Log?.Invoke(LogLevel.Debug, $"[asusauraUsb] {msg}");
        _initializedChannels.Clear();
        IsConnected = _device.TryOpen(Diag);
        if (!IsConnected)
            Log?.Invoke(LogLevel.Warning, "ASUS Aura USB: kein Mainboard-/Addressable-Controller gefunden.");
        else
            Log?.Invoke(LogLevel.Info, $"ASUS Aura USB: {_device.Channels.Count} Kanal/Kanäle erkannt ({(_device.IsMainboardType ? "Mainboard" : "Addressable/Terminal")}).");
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<RgbDevice>> GetDevicesAsync(CancellationToken ct = default)
    {
        if (!IsConnected) return Task.FromResult<IReadOnlyList<RgbDevice>>(Array.Empty<RgbDevice>());

        var zones = new List<LedZone>();
        for (int i = 0; i < _device.Channels.Count; i++)
        {
            var ch = _device.Channels[i];
            int ledCount = ch.Type == AuraUsbProtocol.DeviceType.Fixed ? ch.LedCount : AddressableLedCountOverride;
            string name = ch.Type == AuraUsbProtocol.DeviceType.Fixed ? "Aura Mainboard" : $"Addressable RGB Header {i + 1}";
            zones.Add(new LedZone { Index = i, Name = name, LedCount = ledCount });
        }

        var device = new RgbDevice
        {
            Id = $"{ProviderId}:device",
            Name = _device.IsMainboardType ? "ASUS Aura USB Mainboard" : "ASUS Aura USB Addressable/Terminal",
            Vendor = DeviceVendor.AsusAura,
            Zones = zones,
            IsOnline = true
        };
        return Task.FromResult<IReadOnlyList<RgbDevice>>(new[] { device });
    }

    public Task SetZoneColorAsync(string deviceId, int zoneIndex, RgbColor color, CancellationToken ct = default)
    {
        if (!IsConnected || zoneIndex < 0 || zoneIndex >= _device.Channels.Count) return Task.CompletedTask;
        var ch = _device.Channels[zoneIndex];
        int ledCount = ch.Type == AuraUsbProtocol.DeviceType.Fixed ? ch.LedCount : AddressableLedCountOverride;
        return SetZoneColorsAsync(deviceId, zoneIndex, Enumerable.Repeat(color, ledCount).ToArray(), ct);
    }

    public Task SetZoneColorsAsync(string deviceId, int zoneIndex, IReadOnlyList<RgbColor> colors, CancellationToken ct = default)
    {
        if (!IsConnected || zoneIndex < 0 || zoneIndex >= _device.Channels.Count || colors.Count == 0) return Task.CompletedTask;

        if (_initializedChannels.Add(zoneIndex))
            _device.InitDirectMode(zoneIndex);

        _device.SendChannelColors(zoneIndex, colors);
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _device.Dispose();
        return ValueTask.CompletedTask;
    }
}
