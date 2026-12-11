// SPDX-License-Identifier: GPL-3.0-or-later
//
// Byte-Layout, Zonen-Enum und Flag-Bits 1:1 aus dem offiziellen, quelloffenen OpenRGB-Treiber
// übernommen:
//   Controllers/MSIMotherboardController/MSIMotherboardCommon.h            (Adam Honse, 06 Mar 2021)
//   Controllers/MSIMotherboardController/MSIMotherboard112Controller/
//       MSIMotherboard112Controller.h / .cpp                                (thombo, 17 Dec 2022)
// (GPL-2.0-or-later, https://github.com/CalcProgrammer1/OpenRGB) — Übernahme zulässig, da AetherRGB
// seit dem Lizenzwechsel auf GPL-3.0-or-later steht (siehe CLAUDE.md/LICENSE).
//
// Dies ist NUR die 112-Byte-Paketvariante ("Gen 1", von OpenRGBs eigenem Detektor als Fallback
// für die kleinste unterstützte Feature-Report-Länge erkannt). Neuere MSI-Boards melden 162-,
// 185- oder 761-Byte-Pakete — diese Generationen sind hier (noch) NICHT portiert, siehe
// MsiMotherboard112Device.TryOpen für die bewusste Erkennungsgrenze.
namespace AetherRGB.Providers.MsiMotherboard;

/// <summary>Zonen, wie sie das 112-Byte-Feature-Paket kennt. Werte entsprechen 1:1 dem
/// <c>MSI_ZONE</c>-Enum aus MSIMotherboardCommon.h (nur die für 112 Byte relevanten Einträge).</summary>
public enum MsiZone112
{
    JRgb1 = 1,
    JRainbow1 = 8,
    JCorsair = 11,
    OnBoardLed0 = 13,
    OnBoardLed1 = 14,
    OnBoardLed2 = 15,
    OnBoardLed3 = 16,
    OnBoardLed4 = 17,
    OnBoardLed5 = 18,
    OnBoardLed6 = 19,
}

public enum MsiMode112 : byte
{
    Static = 1,
}

public static class MsiMotherboard112Protocol
{
    /// <summary>Report-ID des Feature-Reports — identisch für Lesen (hid_get_feature_report) und
    /// Schreiben (hid_send_feature_report), wie im Original (<c>FeaturePacket_112.report_id</c>).</summary>
    public const byte ReportId = 0x52;

    /// <summary>Gesamtlänge des Feature-Reports inkl. Report-ID-Byte, wie <c>sizeof(FeaturePacket_112)</c>.</summary>
    public const int PacketLength = 112;

    private const byte ColorFlagUseCustomColor = 1 << 7;
    private const byte SpeedBrightnessShift = 2;
    private const byte SpeedBrightnessMask = 0x1F << SpeedBrightnessShift;
    private const byte BrightnessLevel100 = 10;

    /// <summary>Byte-Offset des 10-Byte-<c>ZoneData</c>-Blocks einer Zone innerhalb des 112-Byte-Pakets.
    /// Reihenfolge und Offsets exakt wie <c>FeaturePacket_112</c> (report_id@0, dann je 10 Byte je Zone,
    /// save_data@111).</summary>
    public static int ZoneOffset(MsiZone112 zone) => zone switch
    {
        MsiZone112.JRgb1 => 1,
        MsiZone112.JRainbow1 => 11,
        MsiZone112.JCorsair => 21,
        MsiZone112.OnBoardLed0 => 41,
        MsiZone112.OnBoardLed1 => 51,
        MsiZone112.OnBoardLed2 => 61,
        MsiZone112.OnBoardLed3 => 71,
        MsiZone112.OnBoardLed4 => 81,
        MsiZone112.OnBoardLed5 => 91,
        MsiZone112.OnBoardLed6 => 101,
        _ => throw new ArgumentOutOfRangeException(nameof(zone))
    };

    /// <summary>Alle 7 "Onboard LED"-Teilzonen in Geräte-Reihenfolge (eine AetherRGB-Zone mit 7 LEDs,
    /// analog zu <c>GetMaxOnboardLeds()</c> = 7 im Original).</summary>
    public static readonly MsiZone112[] OnBoardLeds =
    {
        MsiZone112.OnBoardLed0, MsiZone112.OnBoardLed1, MsiZone112.OnBoardLed2,
        MsiZone112.OnBoardLed3, MsiZone112.OnBoardLed4, MsiZone112.OnBoardLed5,
        MsiZone112.OnBoardLed6
    };

    /// <summary>Setzt eine Zone im (bereits vom Gerät gelesenen) 112-Byte-Puffer auf eine statische
    /// Farbe — Nachbau von <c>SetMode(..., MSI_MODE_STATIC, ...)</c> + <c>SetZoneColor(...)</c> aus
    /// dem Original, zusammengefasst, weil AetherRGB nur den Direct-artigen Static-Fall braucht (die
    /// knapp 20 geräteinternen Animationsmodi rechnet die eigene Effekt-Engine selbst, pro Frame).
    /// Ändert NUR die Bytes dieser einen Zone — alle anderen 10-Byte-Blöcke im Puffer bleiben exakt
    /// so, wie sie zuletzt vom Gerät gelesen bzw. von einem vorherigen Aufruf gesetzt wurden (das ist
    /// die Read-Modify-Write-Hälfte "Modify"; "Read" passiert vorher in MsiMotherboard112Device).</summary>
    public static void SetZoneStaticColor(byte[] buffer, MsiZone112 zone, byte r, byte g, byte b)
    {
        int off = ZoneOffset(zone);
        buffer[off + 0] = (byte)MsiMode112.Static;         // effect
        buffer[off + 1] = r;                                // color.R
        buffer[off + 2] = g;                                // color.G
        buffer[off + 3] = b;                                // color.B
        buffer[off + 4] = (byte)(BrightnessLevel100 << SpeedBrightnessShift & SpeedBrightnessMask); // speedAndBrightnessFlags
        buffer[off + 5] = r;                                // color2.R (Static nutzt keinen Verlauf -> gleiche Farbe)
        buffer[off + 6] = g;                                // color2.G
        buffer[off + 7] = b;                                // color2.B
        // colorFlags: nur das "eigene Farbe"-Bit setzen. Das Onboard-Sync-Bit (MSI_COLOR_FLAG_
        // SYNC_SETTING_ONBOARD) setzt das Original nur für Animationsmodi (mode > DOUBLE_FLASHING) —
        // für den hier verwendeten Static-Modus bleibt es wie im Original aus.
        buffer[off + 8] = ColorFlagUseCustomColor;          // colorFlags
        buffer[off + 9] = 0x00;                             // padding
    }
}
