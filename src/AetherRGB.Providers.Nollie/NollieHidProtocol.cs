using AetherRGB.Core.Devices;

namespace AetherRGB.Providers.Nollie;

/// <summary>Baut die rohen HID-Pakete für Nollie-ARGB-Hubs auf. 1:1 portiert aus
/// NollieController.cpp (OpenRGB, GPL-2.0-or-later) — SendPacket (HighSpeed) und SendPacketFS
/// (FastSend). Anders als beim Redragon-Provider ist dieses Protokoll bereits gegen echte Hardware
/// verifiziert, es wird hier nur auf AetherRGBs Zonen-Modell übertragen, nicht neu geraten.</summary>
public static class NollieHidProtocol
{
    public const int FastSendPacketLength = 65;
    public const int HighSpeedPacketLength = 1025;
    private const int ColorsPerFastSendPacket = 21;

    /// <summary>Ein Kanal kann mehr LEDs haben, als in ein 65-Byte-FastSend-Paket passen (max. 21
    /// Farben) — dann werden mehrere Pakete mit fortlaufender Paket-ID gesendet.</summary>
    public static IEnumerable<byte[]> BuildFastSendPackets(NollieDeviceSpec spec, int channel, IReadOnlyList<RgbColor> colors)
    {
        int packetCount = (colors.Count + ColorsPerFastSendPacket - 1) / ColorsPerFastSendPacket;
        int colorIdx = 0;
        for (int packetIdx = 0; packetIdx < packetCount; packetIdx++)
        {
            int colorsInPacket = Math.Min(ColorsPerFastSendPacket, colors.Count - colorIdx);
            var buf = new byte[FastSendPacketLength];
            buf[0] = 0x00;
            buf[1] = (byte)(packetIdx + channel * spec.PacketGroup);
            for (int i = 0; i < colorsInPacket; i++)
            {
                var c = colors[colorIdx + i];
                if (spec.SwapGreenRed)
                {
                    buf[2 + i * 3] = c.G;
                    buf[3 + i * 3] = c.R;
                }
                else
                {
                    buf[2 + i * 3] = c.R;
                    buf[3 + i * 3] = c.G;
                }
                buf[4 + i * 3] = c.B;
            }
            colorIdx += colorsInPacket;
            yield return buf;
        }
    }

    /// <summary>FastSend-Geräte übernehmen neu gesendete Kanalfarben erst nach diesem separaten
    /// Befehl (buf[1] = 0xFF) — ein Kanal ohne diesen Aufruf bleibt auf der zuletzt gezeigten Farbe.</summary>
    public static byte[] BuildFastSendShow()
    {
        var buf = new byte[FastSendPacketLength];
        buf[1] = 0xFF;
        return buf;
    }

    /// <summary>HighSpeed-Geräte (16/32 Kanäle) bekommen jeden Kanal als ein einziges großes Paket,
    /// das sofort angezeigt wird — kein separater Show-Befehl nötig. Die Kanäle 15 und 31 schalten
    /// beim reinen 32-Kanal-Gerät zusätzlich einen Lastschalter (MOS); dafür braucht das Paket ein
    /// Flag-Byte und der Aufrufer muss danach kurz warten (siehe <see cref="NollieDevices.Flag1Channel"/>).</summary>
    public static byte[] BuildHighSpeedPacket(int channel, IReadOnlyList<RgbColor> colors, bool flag1, bool flag2)
    {
        var buf = new byte[HighSpeedPacketLength];
        buf[1] = (byte)channel;
        buf[2] = flag1 ? (byte)1 : flag2 ? (byte)2 : (byte)0;
        buf[3] = (byte)(colors.Count / 256);
        buf[4] = (byte)(colors.Count % 256);
        for (int i = 0; i < colors.Count; i++)
        {
            buf[5 + i * 3] = colors[i].G;
            buf[6 + i * 3] = colors[i].R;
            buf[7 + i * 3] = colors[i].B;
        }
        return buf;
    }
}
