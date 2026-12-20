// SPDX-License-Identifier: GPL-3.0-or-later
//
// MSI Mystic Light, 185-Byte-Generation, Per-LED-Direktmodus.
// Paketstruktur (FeaturePacket_185: Report 0x52, ZoneData/RainbowZoneData/CorsairZoneData-Layout,
// save_data an Offset 184; FeaturePacket_PerLED_185: Report 0x53, Kopf 0x25 + Kanal + Unterkanal,
// danach RGB-Tripel; Kanal 0x06 = Onboard(+Sync), 0x04/0x00 = JRAINBOW1, 0x04/0x01 = JRAINBOW2),
// Firmware-Abfrage (Output-Report 0x01 0xB0) und Mindest-Firmware 6 für PID 0x7C56 aus OpenRGB:
//   Controllers/MSIMotherboardController/MSIMotherboardCommon.h
//   Controllers/MSIMotherboardController/MSIMotherboard185Controller/MSIMotherboard185Controller.cpp
//   (T-bond 03 Apr 2020, Adam Honse alias CalcProgrammer1 06 Mar 2021 u. a., GPL-2.0-or-later,
//    https://gitlab.com/CalcProgrammer1/OpenRGB, Stand 2026-12-20)
//
// ABWEICHUNG, am Zielrechner (MPG B550 GAMING PLUS, PID 0x7C56, APROM 0.6) am 2026-12-20 ermittelt:
// Die Einschaltnachricht aus OpenRGB (enable_per_led_msg, Sync-Variante) wird von dieser Firmware nicht
// umgesetzt — der PCH blieb auf dem gespeicherten Effekt. Funktioniert haben (PCH blau/magenta, vom
// Nutzer bestätigt) die beiden unten gebauten Einschaltnachrichten: JRAINBOW-Zonen mit der tatsächlichen
// LED-Anzahl statt fester 40 und Onboard-Sync-Flags 0x9F (ein Paket) bzw. 0xB1 (getrennte Pakete je
// Header). Die Werte sind Hardware-Messergebnisse, kein übernommener Fremdcode.
// Voraussetzung: Die Board-Beleuchtung muss eingeschaltet sein (BIOS „EZ LED Control“ bzw. Mystic
// Light in MSI Center nicht deaktiviert) — sonst bleibt jeder Direktmodus dunkel.
namespace AetherRGB.Providers.MsiMotherboard;

public static class MsiMotherboard185Protocol
{
    public const byte SettingsReportId = 0x52;
    public const byte PerLedReportId = 0x53;
    public const int SettingsLength = 185;     // sizeof(FeaturePacket_185)
    public const int PerLedCapacity = 240;     // NUMOF_PER_LED_MODE_LEDS
    public const int ReportLength = 725;       // Feature-Report-Länge laut HID-Deskriptor (0x52 und 0x53)

    public const int JRainbow1Max = 200;       // JRAINBOW1_MAX_LED_COUNT
    public const int JRainbow2Max = 240;       // JRAINBOW2_MAX_LED_COUNT

    // Offsets in FeaturePacket_185
    public const int OffJRainbow1 = 31, OffJRainbow2 = 42, OffOnboard = 74, OffSave = 184;
    private const int RainbowLedCountByte = 10;

    /// <summary>Einstellung lesen: LED-Anzahl, die im Board für einen JRAINBOW-Header hinterlegt ist
    /// (RainbowZoneData.cycle_or_led_num).</summary>
    public static int StoredLedCount(byte[] settings, int zoneOffset) => settings[zoneOffset + RainbowLedCountByte];

    /// <summary>Passen Onboard + JRGB + beide JRAINBOW in ein einziges 0x53-Paket?</summary>
    public static bool FitsSinglePacket(int onboard, int jrgb, int jr1, int jr2) =>
        onboard + jrgb + Math.Max(jr1, 1) + Math.Max(jr2, 1) <= PerLedCapacity - 5;

    /// <summary>Einschaltnachricht (Report 0x52, auf <see cref="ReportLength"/> aufgefüllt).</summary>
    public static byte[] BuildEnable(bool singlePacket, int jr1, int jr2)
    {
        var p = new byte[ReportLength];
        p[0] = SettingsReportId;
        int o = 1;
        void Zone(byte effect, byte sb, byte flags) { p[o] = effect; p[o + 4] = sb; p[o + 8] = flags; o += 10; }
        void Rainbow(byte effect, byte sb, byte flags, int count) { p[o] = effect; p[o + 4] = sb; p[o + 8] = flags; p[o + 10] = (byte)Math.Max(count, 1); o += 11; }

        byte off = singlePacket ? (byte)0x01 : (byte)0x00;
        Zone(off, 0x08, 0x80);                                   // JRGB1
        Zone(off, 0x2A, 0x80);                                   // JPIPE1
        Zone(off, 0x2A, 0x80);                                   // JPIPE2
        if (singlePacket)
        {
            Rainbow(0x00, 0x28, 0x80, jr1);                      // JRAINBOW1
            Rainbow(0x00, 0x28, 0x80, jr2);                      // JRAINBOW2
            Rainbow(0x01, 0x28, 0x82, 1);                        // JRAINBOW3/JCORSAIR
        }
        else
        {
            Rainbow(0x25, 0x29, 0x80, jr1);
            Rainbow(0x25, 0x29, 0x80, jr2);
            Rainbow(0x25, 0x29, 0x82, 1);
        }
        Zone(0x01, 0x28, 0x80);                                  // JCORSAIR_OUTERLL120
        Zone(0x25, 0xA9, singlePacket ? (byte)0x9F : (byte)0xB1); // ON_BOARD_LED (Direktmodus 0x25)
        for (int i = 0; i < 9; i++) Zone(0x01, 0x28, 0x80);      // ON_BOARD_LED_1..9
        Zone(0x01, 0x2A, 0x80);                                  // JRGB2
        p[OffSave] = 0;                                          // nie ins Flash speichern
        return p;
    }

    /// <summary>Ein 0x53-Paket: Kopf 0x25, Kanal, Unterkanal, danach RGB.</summary>
    public static byte[] BuildPerLed(byte channel, byte subChannel, ReadOnlySpan<byte> rgb)
    {
        var p = new byte[ReportLength];
        p[0] = PerLedReportId; p[1] = 0x25; p[2] = channel; p[3] = subChannel; p[4] = 0x00;
        rgb[..Math.Min(rgb.Length, PerLedCapacity * 3)].CopyTo(p.AsSpan(5));
        return p;
    }
}
