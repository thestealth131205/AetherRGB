using AetherRGB.Core.Devices;
using HidSharp;

namespace AetherRGB.Providers.AsusAuraUsb;

/// <summary>Öffnet einen ASUS-Aura-USB-Controller (Mainboard-ARGB-Header oder eigenständiger
/// Addressable-/Terminal-USB-Controller) und baut die Kanalliste aus der vom Gerät gemeldeten
/// Konfigurationstabelle — genau wie der Originaltreiber, nicht geraten.</summary>
public sealed class AuraUsbDevice : IDisposable
{
    public const int VendorId = 0x0B05;

    // Mainboard- und Liquid-Cooler-PIDs (nutzen AuraMainboardController-Logik)
    public static readonly int[] MainboardProductIds = { 0x18F3, 0x1939, 0x19AF, 0x1AA6, 0x1BED, 0x1B29 };
    // Reine Addressable-/Terminal-PIDs (nutzen AuraAddressableController-Logik)
    public static readonly int[] AddressableProductIds = { 0x1867, 0x1872, 0x18A3, 0x18A5, 0x1889 };

    private HidStream? _stream;
    public bool IsMainboardType { get; private set; }
    public List<AuraUsbProtocol.ChannelInfo> Channels { get; } = new();

    public bool TryOpen(Action<string>? log = null)
    {
        foreach (var pid in MainboardProductIds.Concat(AddressableProductIds))
        {
            foreach (var device in DeviceList.Local.GetHidDevices(VendorId, pid))
            {
                try
                {
                    if (!device.TryOpen(out var stream)) continue;
                    _stream = stream;
                    bool isMainboard = MainboardProductIds.Contains(pid);
                    if (Identify(isMainboard, log)) { IsMainboardType = isMainboard; return true; }
                    stream.Dispose();
                    _stream = null;
                }
                catch (Exception ex)
                {
                    log?.Invoke($"ASUS Aura USB: Öffnen von {device.DevicePath} fehlgeschlagen: {ex.Message}");
                }
            }
        }
        return false;
    }

    private bool Identify(bool isMainboard, Action<string>? log)
    {
        if (_stream is null) return false;

        string firmwareVersion = "";
        try
        {
            _stream.Write(AuraUsbProtocol.BuildFirmwareVersionRequest());
            var reply = new byte[65];
            _stream.Read(reply);
            if (reply[1] == 0x02)
                firmwareVersion = System.Text.Encoding.ASCII.GetString(reply, 2, 16).TrimEnd('\0');
        }
        catch (Exception ex)
        {
            log?.Invoke($"ASUS Aura USB: Firmware-Abfrage fehlgeschlagen: {ex.Message}");
            return false;
        }

        try
        {
            _stream.Write(AuraUsbProtocol.BuildConfigTableRequest());
            var reply = new byte[65];
            _stream.Read(reply);
            if (reply[1] != 0x30)
            {
                log?.Invoke("ASUS Aura USB: Konfigurationstabelle konnte nicht gelesen werden (falsche Antwort-ID).");
                return false;
            }
            var configTable = reply.Skip(4).Take(60).ToArray();

            Channels.Clear();
            Channels.AddRange(isMainboard
                ? AuraUsbProtocol.BuildMainboardChannels(configTable, firmwareVersion)
                : AuraUsbProtocol.BuildAddressableOnlyChannels(configTable));

            if (isMainboard) TrySend(AuraUsbProtocol.BuildSendGen1());
            return Channels.Count > 0;
        }
        catch (Exception ex)
        {
            log?.Invoke($"ASUS Aura USB: Konfigurationstabelle-Abfrage fehlgeschlagen: {ex.Message}");
            return false;
        }
    }

    private bool TrySend(byte[] buf)
    {
        try { _stream!.Write(buf); return true; }
        catch { return false; }
    }

    /// <summary>Schaltet einen Kanal in den Direct-Modus — bei Mainboard-Kanälen reicht der reine
    /// Effekt-Befehl, bei Addressable-Kanälen muss zusätzlich eine (hier ignorierte) Farbe mit.</summary>
    public void InitDirectMode(int channelIndex)
    {
        var channel = Channels[channelIndex];
        if (IsMainboardType)
            TrySend(AuraUsbProtocol.BuildMainboardEffect(channel.EffectChannel, AuraUsbProtocol.ModeDirect));
        else
            TrySend(AuraUsbProtocol.BuildAddressableEffect(channel.EffectChannel, AuraUsbProtocol.ModeDirect, 0, 0, 0));
    }

    public void SendChannelColors(int channelIndex, IReadOnlyList<RgbColor> colors)
    {
        var channel = Channels[channelIndex];
        foreach (var packet in AuraUsbProtocol.BuildDirectPackets(channel.DirectChannel, colors))
            TrySend(packet);
    }

    public void Dispose()
    {
        _stream?.Dispose();
        _stream = null;
    }
}
