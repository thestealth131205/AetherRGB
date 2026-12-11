using AetherRGB.Core.Devices;

namespace AetherRGB.Providers.AsusAuraUsb;

/// <summary>Befehls-Codes und Paketaufbau für den ASUS-Aura-USB-Controller (Mainboard-ARGB-Header
/// und eigenständige "Addressable"/"Terminal"-USB-Controller). 1:1 aus dem offiziellen,
/// quelloffenen OpenRGB-Treiber übernommen (Controllers/AsusAuraUSBController, Martin Hartl alias
/// inlart / Adam Honse alias CalcProgrammer1, GPL-2.0-or-later). Nur der Direct-Modus wird
/// abgebildet — die vielen geräteinternen Effekte (Breathing, Rainbow, Chase, ...) sind hier bewusst
/// nicht nachgebaut, weil AetherRGBs Effekt-Engine ohnehin pro LED selbst rechnet.</summary>
public static class AuraUsbProtocol
{
    public const byte ModeDirect = 0xFF;
    private const byte RequestFirmwareVersion = 0x82;
    private const byte RequestConfigTable = 0xB0;
    private const byte ControlModeDirect = 0x40;
    private const byte DirectCmdApply = 0x80;
    private const byte DirectCmd8BitOverflow = 0x10;
    private const byte MainboardEffect = 0x35;
    private const byte AddressableEffect = 0x3B;
    private const int LedsPerPacket = 0x14;
    private const int PacketSize = 65;

    public enum DeviceType { Fixed, Addressable }
    public sealed record ChannelInfo(byte EffectChannel, byte DirectChannel, int LedCount, int HeaderCount, DeviceType Type);

    public static byte[] BuildFirmwareVersionRequest()
    {
        var buf = new byte[PacketSize];
        buf[0] = 0xEC; buf[1] = RequestFirmwareVersion;
        return buf;
    }

    public static byte[] BuildConfigTableRequest()
    {
        var buf = new byte[PacketSize];
        buf[0] = 0xEC; buf[1] = RequestConfigTable;
        return buf;
    }

    /// <summary>AULA3-AR32-Firmware beginnt ihre Effekt-Kanalzählung bei 0, alle anderen bei 1 —
    /// Erkennung über die Versionszeichenkette, genau wie im Original.</summary>
    public static List<ChannelInfo> BuildMainboardChannels(byte[] configTable, string firmwareVersion)
    {
        var channels = new List<ChannelInfo>();
        int totalMainboardLeds = configTable[0x1B];
        int rgbHeaders = configTable[0x1D];
        int addressableHeaders = configTable[0x02];
        byte effectChannel = 0;

        if (totalMainboardLeds < rgbHeaders) rgbHeaders = 0;

        if (totalMainboardLeds > 0)
        {
            bool fromZero = firmwareVersion.StartsWith("AULA3-AR32", StringComparison.Ordinal);
            byte mainboardEffectChannel = fromZero ? (byte)addressableHeaders : effectChannel;
            channels.Add(new ChannelInfo(mainboardEffectChannel, 0x04, totalMainboardLeds, rgbHeaders, DeviceType.Fixed));
            if (!fromZero) effectChannel++;
        }

        for (int i = 0; i < addressableHeaders; i++)
        {
            channels.Add(new ChannelInfo(effectChannel, (byte)i, 0, 0, DeviceType.Addressable));
            effectChannel++;
        }
        return channels;
    }

    /// <summary>Reine Addressable-/Terminal-USB-Controller (kein Mainboard-Anteil) — jeder Header ist
    /// ein eigener Kanal, alle auf demselben festen Effekt-Kanal 0x01.</summary>
    public static List<ChannelInfo> BuildAddressableOnlyChannels(byte[] configTable)
    {
        var channels = new List<ChannelInfo>();
        int headerCount = configTable[0x02];
        for (int i = 0; i < headerCount; i++)
            channels.Add(new ChannelInfo(0x01, (byte)i, 0, 0, DeviceType.Addressable));
        return channels;
    }

    public static byte[] BuildSendGen1()
    {
        var buf = new byte[PacketSize];
        buf[0] = 0xEC; buf[1] = 0x52; buf[2] = 0x53; buf[3] = 0x00; buf[4] = 0x01;
        return buf;
    }

    public static byte[] BuildMainboardEffect(byte channel, byte mode)
    {
        var buf = new byte[PacketSize];
        buf[0] = 0xEC; buf[1] = MainboardEffect; buf[2] = channel; buf[3] = 0x00; buf[4] = 0x00; buf[5] = mode;
        return buf;
    }

    public static byte[] BuildAddressableEffect(byte channel, byte mode, byte r, byte g, byte b)
    {
        var buf = new byte[PacketSize];
        buf[0] = 0xEC; buf[1] = AddressableEffect; buf[2] = channel; buf[3] = 0x00; buf[4] = mode; buf[5] = r; buf[6] = g; buf[7] = b;
        return buf;
    }

    /// <summary>Direct-Modus-Pakete für einen Kanal — bis zu 20 LEDs je Paket, das letzte Paket im
    /// Kanal trägt das "Apply"-Flag. Bei mehr als 255 LEDs kommt ein 8-Bit-Overflow-Flag hinzu
    /// (nötig, weil der Offset-Byte sonst nicht über 255 hinauszählen kann).</summary>
    public static IEnumerable<byte[]> BuildDirectPackets(byte directChannel, IReadOnlyList<RgbColor> colors)
    {
        byte command = directChannel;
        int offset = 0;
        int ledsInPacket = LedsPerPacket;
        int configured = 0;
        int total = colors.Count;

        while (configured < total)
        {
            if (configured + ledsInPacket < total)
            {
                configured += ledsInPacket;
            }
            else
            {
                command |= DirectCmdApply;
                ledsInPacket = total - configured;
                configured = total;
            }

            var buf = new byte[PacketSize];
            buf[0] = 0xEC; buf[1] = ControlModeDirect; buf[2] = command; buf[3] = (byte)offset; buf[4] = (byte)ledsInPacket;

            for (int i = 0; i < ledsInPacket; i++)
            {
                var c = colors[configured - ledsInPacket + i];
                buf[5 + i * 3] = c.R;
                buf[6 + i * 3] = c.G;
                buf[7 + i * 3] = c.B;
            }
            yield return buf;

            offset += ledsInPacket;
            if (configured > 255)
            {
                command |= DirectCmd8BitOverflow;
                offset = configured - 256;
            }
        }
    }
}
