using AetherRGB.Core.Devices;

namespace AetherRGB.Providers.MsiMonitor;

/// <summary>Baut die rohen HID-Feature-Reports für MSI-Gaming-Monitore (RGB-Beleuchtung). Nur der
/// Direct-Modus (Static, pro LED eigene Farbe) wird abgebildet — die geräteinternen Effekte
/// (Breathing, Rainbow, Marquee, ...) sind hier bewusst nicht nachgebaut, weil AetherRGBs
/// Effekt-Engine ohnehin pro LED selbst rechnet und direkt sendet.
///
/// Puffer-Layout, Befehls-Codes und die Versions-→Layout-Tabelle sind 1:1 aus dem offiziellen,
/// quelloffenen OpenRGB-Treiber übernommen (Controllers/MSIMonitorController, Andy Herbert /
/// Ken Sanislo, GPL-2.0-or-later). Laut dortigem Kommentar ist nur Version 34 (MPG 322URX QD-OLED)
/// tatsächlich an echter Hardware verifiziert — die übrigen Einträge sind vom Hersteller-Layout
/// abgeleitet (gleicher Puffer, nur LED-Zahl/Richtung unterschiedlich).</summary>
public static class MsiMonitorProtocol
{
    public const int LegacyPacketSize = 78;
    public const int Mode72PacketSize = 168;
    private const byte StaticModeValue72 = 1;
    private const byte StaticModeValueLegacy = 1;

    public enum FillDirection { LeftToRight, RightToLeft, UpToDown, Circle, CType }

    public sealed record MonitorLayout(byte Version, int LedCount, FillDirection Direction, bool DualBlock);

    /// <summary>Version → Layout (0x72-Puffer). Ein Treffer hier bedeutet "neueres Modell, 168-Byte-
    /// Puffer"; kein Treffer heißt "älteres Modell, legacy 0x71-Puffer mit fest 9 LEDs".</summary>
    public static readonly MonitorLayout[] Mode72Layouts =
    {
        new(34, 9, FillDirection.LeftToRight, false),   // MPG271QRXQD_OLED (MPG 322URX meldet diese Version) — verifiziert
        new(5, 12, FillDirection.RightToLeft, false),   // MAG272R
        new(8, 24, FillDirection.Circle, false),        // MAG301CR
        new(10, 9, FillDirection.LeftToRight, false),   // MAG273R
        new(12, 9, FillDirection.LeftToRight, false),   // MAG271VCR
        new(14, 14, FillDirection.LeftToRight, false),  // NXG253R
        new(17, 8, FillDirection.RightToLeft, false),   // MAG2x5R
        new(20, 12, FillDirection.LeftToRight, false),  // MAG301RF
        new(21, 18, FillDirection.LeftToRight, false),  // MPG341QR
        new(22, 24, FillDirection.LeftToRight, false),  // MPG321QRF
        new(24, 12, FillDirection.LeftToRight, false),  // MAG321QR
        new(25, 24, FillDirection.LeftToRight, false),  // MPG321UR
        new(28, 9, FillDirection.LeftToRight, false),   // MAG273CQR
        new(29, 24, FillDirection.RightToLeft, false),  // MAG401QR
        new(30, 21, FillDirection.RightToLeft, false),  // MAG325CQRF
        new(32, 7, FillDirection.LeftToRight, false),   // MAG274QRF
        new(33, 7, FillDirection.LeftToRight, false),   // MPG274URFQD
        new(36, 9, FillDirection.LeftToRight, false),   // MPG275CQRXF
        new(37, 22, FillDirection.LeftToRight, false),  // MPG345CQRD
        new(38, 20, FillDirection.LeftToRight, false),  // MAG325CQRFQDE2
        new(39, 8, FillDirection.RightToLeft, false),   // MPG321CURX_QD_OLED
        new(40, 12, FillDirection.LeftToRight, false),  // MAG322URDFE16
        new(41, 14, FillDirection.RightToLeft, false),  // MPG242RX60N
        new(42, 22, FillDirection.CType, false),        // MPG274URDFWE16
        new(43, 21, FillDirection.LeftToRight, false),  // MPG346CQRFX24
        new(44, 9, FillDirection.LeftToRight, false),   // MPG271QRQD_OLEDX50
        new(46, 9, FillDirection.LeftToRight, false),   // MPG341CQRQD_OLEDX36
    };

    public static MonitorLayout? FindMode72Layout(byte version) => Mode72Layouts.FirstOrDefault(l => l.Version == version);

    private const int ArrayBIndex = 95;
    private const int ArraySlots = 24;
    private const int StoreIndex = 167;

    /// <summary>Baut den 168-Byte-Direct-Modus-Report für das neuere Layout. <paramref name="reverseOrder"/>
    /// kommt aus der Fill-Richtung des Layouts (RightToLeft spiegelt die physische Reihenfolge, damit
    /// LED 0 auf allen Modellen links/am Start liegt).</summary>
    public static byte[] BuildMode72DirectReport(IReadOnlyList<RgbColor> colors, bool reverseOrder)
    {
        var ordered = reverseOrder ? colors.Reverse().ToList() : colors.ToList();
        var color1 = ordered.Count > 0 ? ordered[0] : RgbColor.Black;

        var data = new byte[Mode72PacketSize];
        data[0] = 0x72;

        foreach (var baseIndex in new[] { 1, 12 })
        {
            data[baseIndex + 0] = StaticModeValue72;
            data[baseIndex + 1] = color1.R;
            data[baseIndex + 2] = color1.G;
            data[baseIndex + 3] = color1.B;
            data[baseIndex + 4] = 0; // Geschwindigkeit, bei Static ohne Wirkung
            data[baseIndex + 5] = 100; // Helligkeit, volle Helligkeit für Direct
            // Byte 6-8 (Farbe 2) bleibt 0 — Static nutzt nur Farbe 1.
            data[baseIndex + 9] = 0x80; // "nutze eigene Palette" (user_palette)
        }

        for (int slot = 0; slot < ArraySlots && slot < ordered.Count; slot++)
        {
            int offset = ArrayBIndex + slot * 3;
            data[offset + 0] = ordered[slot].R;
            data[offset + 1] = ordered[slot].G;
            data[offset + 2] = ordered[slot].B;
        }

        data[StoreIndex] = 0x00; // nicht ins Flash schreiben (Streaming, kein Flackern/Verschleiß)
        return data;
    }

    /// <summary>Baut den 78-Byte-Direct-Modus-Report für das ältere Legacy-Layout (immer 9 LEDs,
    /// unabhängig vom tatsächlichen Modell — das macht schon der Originaltreiber so).</summary>
    public static byte[] BuildLegacyDirectReport(IReadOnlyList<RgbColor> colors)
    {
        var data = new byte[LegacyPacketSize];
        int offset = 0;
        data[offset++] = 0x71;
        data[offset++] = 0x01;
        offset += 3; // bleibt 0

        data[offset++] = 0x01;
        data[offset++] = 0x64;
        offset += 5; // bleibt 0

        data[offset++] = StaticModeValueLegacy;
        offset += 3; // bleibt 0
        data[offset++] = 0x01;
        data[offset++] = 0x64;
        offset += 5; // bleibt 0

        for (int i = 0; i < 9; i++)
        {
            data[offset++] = 0xFF;
            data[offset++] = 0x00;
            data[offset++] = 0x00;
        }

        foreach (var color in colors)
        {
            data[offset++] = color.R;
            data[offset++] = color.G;
            data[offset++] = color.B;
        }

        data[offset] = 0x00; // Direct-Modus: nicht ins Flash schreiben, sonst flackert es
        return data;
    }
}
