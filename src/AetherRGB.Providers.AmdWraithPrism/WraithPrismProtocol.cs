using AetherRGB.Core.Devices;

namespace AetherRGB.Providers.AmdWraithPrism;

/// <summary>Baut die rohen HID-Pakete für den AMD Wraith Prism (nur Direct-Modus — die
/// geräteinternen Effekte wie Breathing/Rainbow/Chase sind hier bewusst nicht nachgebaut, weil
/// AetherRGBs Effekt-Engine sowieso pro LED selbst rechnet und direkt sendet).
///
/// Byte-Layout und Befehls-Codes sind 1:1 aus dem offiziellen, quelloffenen OpenRGB-Treiber
/// übernommen (Controllers/AMDWraithPrismController/AMDWraithPrismController.cpp, Adam Honse alias
/// CalcProgrammer1, GPL-2.0-or-later) — kein Rateversuch, das Protokoll ist dort bereits gegen
/// echte Hardware verifiziert.</summary>
public static class WraithPrismProtocol
{
    public const int LogoLedId = 0x00;
    public const int FanLedId = 0x01;

    /// <summary>Physische LED-Reihenfolge des Rings laut Original — nicht fortlaufend 0x02..0x10,
    /// sondern in dieser (vom Hersteller so verdrahteten) Reihenfolge.</summary>
    public static readonly int[] RingLedIds = { 0x08, 0x07, 0x06, 0x05, 0x04, 0x03, 0x02, 0x10, 0x0F, 0x0E, 0x0D, 0x0C, 0x0B, 0x0A, 0x09 };

    private const int ReportLength = 65;

    /// <summary>Schaltet den Controller in den Direct-Modus (für <see cref="BuildDirectPacket"/>)
    /// bzw. zurück in den geräteinternen Effekt-Modus.</summary>
    public static byte[] BuildEnableCommand(bool direct)
    {
        var buf = new byte[ReportLength];
        buf[1] = 0x41; buf[2] = 0x80;
        if (direct) buf[2] = 0x03;
        return buf;
    }

    /// <summary>Muss laut Original nach <see cref="BuildEnableCommand"/> und nach jeder Mode-Umschaltung
    /// gesendet werden, damit die Einstellung tatsächlich übernommen wird.</summary>
    public static byte[] BuildApplyCommand()
    {
        var buf = new byte[ReportLength];
        buf[1] = 0x51; buf[2] = 0x28; buf[5] = 0xE0;
        return buf;
    }

    /// <summary>Setzt bis zu 17 LEDs in einem Paket (Logo+Fan = 2, Ring = 15 — passend getrennt in
    /// zwei Aufrufen, wie im Original, weil das Gerät offenbar nicht beide Gruppen gemischt mag).</summary>
    public static byte[] BuildDirectPacket(IReadOnlyList<int> ledIds, IReadOnlyList<RgbColor> colors)
    {
        if (ledIds.Count != colors.Count)
            throw new ArgumentException("ledIds und colors müssen gleich lang sein.");

        var buf = new byte[ReportLength];
        buf[1] = 0xC0; buf[2] = 0x01; buf[3] = (byte)ledIds.Count;

        for (int i = 0; i < ledIds.Count; i++)
        {
            int offset = i * 4;
            buf[offset + 5] = (byte)ledIds[i];
            buf[offset + 6] = colors[i].R;
            buf[offset + 7] = colors[i].G;
            buf[offset + 8] = colors[i].B;
        }
        return buf;
    }
}
