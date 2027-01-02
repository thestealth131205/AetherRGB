using AetherRGB.Core.Devices;

namespace AetherRGB.Providers.AsRockPolychrome;

/// <summary>Baut die rohen HID-Pakete für den ASRock-Polychrome-USB-Controller. Byte-Layout, Offsets
/// und Befehls-Codes sind 1:1 aus dem offiziellen, quelloffenen OpenRGB-Treiber übernommen
/// (ASRockPolychromeUSBController.cpp, GPL-2.0-or-later), nicht geraten — anders als beim
/// Redragon-Provider ist hier keine Trial-and-Error-Diagnose nötig, weil das Protokoll bereits von
/// einem etablierten Projekt gegen echte Hardware verifiziert ist.
///
/// Die Original-Implementierung arbeitet mit einem festen 65-Byte-Paket (Byte 0 ist dabei immer die
/// Report-ID 0x00 — hidapi unter Windows erwartet sie als führendes Byte beim Schreiben). Hier wird
/// stattdessen die vom Gerät tatsächlich gemeldete Report-Länge verwendet (Lektion aus dem
/// Redragon-Fall: ein falsch angenommener fester Puffer scheitert sonst lautlos) — bei diesem
/// Controller ist das laut Treiber ohnehin immer 65, die Flexibilität ist nur eine Absicherung.</summary>
public static class PolychromeHidProtocol
{
    private const int DefaultLength = 65;

    private const byte CmdReadZoneConfig = 0x11;
    private const byte CmdReadHeader = 0x14;
    private const byte CmdWriteHeader = 0x15;
    private const byte CmdSetZone = 0x10;
    private const byte InitialChunkMarker = 0xE3;
    private const byte SendChunkMarker = 0xE4;

    public const byte LedCountCfg = 0x02;
    public const byte RgSwapCfg = 0x03;
    public const byte HeaderAvailabilityCfg = 0x01;
    public const byte ZoneUnavailable = 0x1E;

    /// <summary>"Chroma Connect"/Direct-Modus — jede LED einzeln, Voraussetzung für
    /// <see cref="BuildWriteAllZonesChunks"/>.</summary>
    public const byte ModeDirect = 0x0F;
    public const byte SpeedDefault = 0xE0;

    /// <summary>Fester Modus: eine Farbe je Zone, vom Controller dauerhaft gespeichert.</summary>
    public const byte ModeStatic = 0x01;

    private static byte[] NewPacket(int length) => new byte[Math.Max(length, DefaultLength)];

    public static byte[] BuildReadHeader(byte cfg, int length = DefaultLength)
    {
        var p = NewPacket(length);
        p[0x01] = CmdReadHeader;
        p[0x03] = cfg;
        return p;
    }

    public static byte[] BuildWriteHeader(byte cfg, byte[] data, int length = DefaultLength)
    {
        var p = NewPacket(length);
        p[0x01] = CmdWriteHeader;
        p[0x03] = cfg;
        Array.Copy(data, 0, p, 0x04, data.Length);
        return p;
    }

    public static byte[] BuildReadZoneConfig(PolychromeZoneType zone, int length = DefaultLength)
    {
        var p = NewPacket(length);
        p[0x01] = CmdReadZoneConfig;
        p[0x03] = (byte)zone;
        return p;
    }

    /// <summary>Setzt Modus/Farbe einer einzelnen Zone — hier nur verwendet, um eine Zone einmalig in
    /// den Direct-Modus zu schalten (<see cref="ModeDirect"/>), bevor
    /// <see cref="BuildWriteAllZonesChunks"/> die eigentlichen Pro-LED-Farben sendet.</summary>
    public static byte[] BuildWriteZone(PolychromeZoneType zone, byte mode, byte speed, RgbColor color, bool rgSwap, bool allZone, int length = DefaultLength)
    {
        var p = NewPacket(length);
        p[0x01] = CmdSetZone;
        p[0x03] = (byte)zone;
        p[0x04] = mode;
        if (rgSwap)
        {
            p[0x05] = color.R;
            p[0x06] = color.G;
        }
        else
        {
            p[0x05] = color.G;
            p[0x06] = color.R;
        }
        p[0x07] = color.B;
        p[0x08] = speed;
        p[0x09] = 0xFF;
        p[0x10] = allZone ? (byte)1 : (byte)0;
        return p;
    }

    /// <summary>RGSwap-Bitmaske schreiben (ein Bit pro Zone, Reihenfolge RGB1..Audio) — persistiert im
    /// Controller, genau wie beim Original wird das beim Verbinden einmal geschrieben.</summary>
    public static byte[] BuildWriteRgSwap(bool[] perZone, int length = DefaultLength)
    {
        byte mask = 0;
        for (int i = 0; i < 8 && i < perZone.Length; i++)
            if (perZone[i]) mask |= (byte)(1 << i);
        return BuildWriteHeader(RgSwapCfg, new[] { mask }, length);
    }

    /// <summary>Ein Kanal mit seinen aktuellen LED-Farben, für <see cref="BuildWriteAllZonesChunks"/> —
    /// entspricht einem Eintrag in der OpenRGB-"zones"-Liste (bereits auf vorhandene Kanäle gefiltert,
    /// in derselben Reihenfolge wie beim Verbinden gelesen). <paramref name="IsAddressable"/> entspricht
    /// <c>PolychromeDeviceType::ADDRESSABLE</c> im Original und bestimmt die Padding-Größe (siehe
    /// <see cref="BuildWriteAllZonesChunks"/>).</summary>
    public readonly record struct ChannelColors(bool RgSwap, bool IsAddressable, IReadOnlyList<RgbColor> Colors);

    /// <summary>Addressierbare Header unterstützen im Original laut Zone-Setup bis zu 100 LEDs
    /// (<c>ASROCK_ADDRESSABLE_MAX_LEDS</c>) — unabhängig davon, wie viele tatsächlich angeschlossen
    /// sind. Dieser Wert fließt in <see cref="BuildWriteAllZonesChunks"/> in die Puffergröße ein, nicht
    /// die tatsächliche LED-Zahl.</summary>
    public const int AddressableMaxLeds = 100;

    /// <summary>Baut die Paketfolge für den Direct-Modus (Chroma Connect) — alle Kanäle in einer Reihe
    /// zusammengefasst, genau wie <c>PolychromeUSBController::WriteAllZones</c>: das erste Paket trägt
    /// 18 LEDs (54 Byte, ab Offset 9), jedes weitere 19 LEDs (57 Byte, ab Offset 5). Am Ende wird auf
    /// <c>(Summe der leds_max aller Kanäle + 8) * 3</c> Byte mit Null aufgefüllt — exakt wie im Original
    /// (<c>max_led_count += zones[zone_idx].leds_max</c>), wobei leds_max bei addressierbaren Headern
    /// <see cref="AddressableMaxLeds"/> ist, bei festen Headern die tatsächliche LED-Zahl. Eine pauschale
    /// "+8 LEDs"-Marge wäre bei mehreren addressierbaren Zonen deutlich zu klein und würde den letzten
    /// Kanal nicht vollständig übernehmen.</summary>
    public static IEnumerable<byte[]> BuildWriteAllZonesChunks(IReadOnlyList<ChannelColors> channels, int length = DefaultLength)
    {
        var combined = new List<byte>();
        int maxLedCount = 0;
        foreach (var channel in channels)
        {
            foreach (var color in channel.Colors)
            {
                if (channel.RgSwap)
                {
                    combined.Add(color.R);
                    combined.Add(color.G);
                }
                else
                {
                    combined.Add(color.G);
                    combined.Add(color.R);
                }
                combined.Add(color.B);
            }
            maxLedCount += channel.IsAddressable ? AddressableMaxLeds : channel.Colors.Count;
        }
        int paddedSize = (maxLedCount + 8) * 3;
        while (combined.Count < paddedSize) combined.Add(0);

        bool first = true;
        int offset = 0;
        while (offset < combined.Count)
        {
            var p = NewPacket(length);
            p[0x01] = CmdSetZone;
            p[0x03] = 0xFF;
            p[0x04] = first ? InitialChunkMarker : SendChunkMarker;
            if (first) p[0x07] = 0xFF;
            p[0x40] = 0x65;

            int ledOffset = first ? 9 : 5;
            int capacity = first ? 54 : 57;
            int take = Math.Min(capacity, combined.Count - offset);
            for (int i = 0; i < take; i++)
                p[ledOffset + i] = combined[offset + i];

            offset += take;
            first = false;
            yield return p;
        }
    }
}
