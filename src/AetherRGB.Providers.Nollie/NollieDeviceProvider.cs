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

    public event Action<LogLevel, string>? Log;

    private readonly NollieHidTransport _transport = new();

    public Task ConnectAsync(CancellationToken ct = default)
    {
        IsConnected = _transport.TryOpen(msg => Log?.Invoke(LogLevel.Info, msg));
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
        if (!IsConnected || _transport.Spec is not { } spec || colors.Count == 0) return Task.CompletedTask;
        void Diag(string msg) => Log?.Invoke(LogLevel.Debug, $"[nollie] {msg}");

        int channel = spec.ChannelIndex is { Count: > 0 } map && zoneIndex < map.Count ? map[zoneIndex] : zoneIndex;

        if (spec.Family == NollieProtocolFamily.HighSpeed)
        {
            bool flag1 = channel == NollieDevices.Flag1Channel;
            bool flag2 = channel == NollieDevices.Flag2Channel;
            var packet = NollieHidProtocol.BuildHighSpeedPacket(channel, colors, flag1, flag2);
            _transport.WriteOutputReport(packet, Diag);
            // Original-Treiber wartet hier kurz, damit der Controller den Lastschalter (MOS)
            // sicher umschaltet, bevor das nächste Paket kommt — betrifft nur 2 von 32 Kanälen.
            if (flag1 || flag2) Thread.Sleep(8);
        }
        else
        {
            foreach (var packet in NollieHidProtocol.BuildFastSendPackets(spec, channel, colors))
                _transport.WriteOutputReport(packet, Diag);
            _transport.WriteOutputReport(NollieHidProtocol.BuildFastSendShow(), Diag);
        }

        return Task.CompletedTask;
    }

    private int ResolveLedsPerChannel(NollieDeviceSpec spec) =>
        LedsPerChannelOverride > 0 ? LedsPerChannelOverride : spec.DefaultLedsPerChannel;

    public ValueTask DisposeAsync()
    {
        _transport.Dispose();
        return ValueTask.CompletedTask;
    }
}
