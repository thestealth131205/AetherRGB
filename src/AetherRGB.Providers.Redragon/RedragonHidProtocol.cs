// SPDX-License-Identifier: GPL-3.0-or-later
//
// Byte-Layout, Adressen und Befehls-Codes 1:1 aus dem offiziellen, quelloffenen OpenRGB-Treiber
// übernommen:
//   Controllers/RedragonController/RedragonMouseController.h / .cpp   (Adam Honse, 15 Mar 2020)
// (GPL-2.0-or-later, https://github.com/CalcProgrammer1/OpenRGB) — Übernahme zulässig, da AetherRGB
// seit dem Lizenzwechsel auf GPL-3.0-or-later steht (siehe CLAUDE.md/LICENSE).
//
// Ersetzt die vorige Implementierung dieses Providers, die ein unverifizierter Rateversuch war
// (Report-ID 0x08, frei erfundenes Byte-Layout) — dieser hier ist das tatsächlich gegen echte
// Hardware verifizierte Protokoll.
namespace AetherRGB.Providers.Redragon;

/// <summary>Baut die rohen HID-Feature-Reports für Redragon-RGB-Mäuse auf.
///
/// Jedes Kommando ist ein 16-Byte-Feature-Report mit Report-ID 0x02: Byte 1 ist der Befehlstyp
/// (0xF3 = "Write", 0xF1 = "Apply"), bei "Write" folgen eine 16-Bit-Adresse (little endian) und die
/// Datenlänge, die eigentlichen Nutzdaten beginnen erst ab Offset 8.</summary>
public static class RedragonHidProtocol
{
    public const byte ReportId = 0x02;
    public const int ReportSize = 16;

    private const byte CmdApply = 0xF1;
    private const byte CmdWrite = 0xF3;

    private const ushort AddressActiveProfile = 0x002C;
    private const ushort AddressColor = 0x0449;
    private const ushort AddressMode = 0x044C;

    public enum Mode : byte
    {
        Wave = 0x00,
        RandomBreathing = 0x01,
        Static = 0x02,
        Breathing = 0x04,
        Rainbow = 0x08,
        Flashing = 0x10
    }

    /// <summary>Schreibt <paramref name="data"/> an die gegebene geräteinterne Adresse — das
    /// Grundkommando, aus dem alle anderen (Farbe, Modus) zusammengesetzt sind.</summary>
    public static byte[] BuildWritePacket(ushort address, params byte[] data)
    {
        var report = new byte[ReportSize];
        report[0] = ReportId;
        report[1] = CmdWrite;
        report[2] = (byte)(address & 0xFF);
        report[3] = (byte)(address >> 8);
        report[4] = (byte)data.Length;
        Array.Copy(data, 0, report, 8, data.Length);
        return report;
    }

    /// <summary>Muss nach jedem <see cref="BuildWritePacket"/> gesendet werden, damit das Gerät die
    /// zuvor geschriebenen Werte tatsächlich übernimmt.</summary>
    public static byte[] BuildApplyPacket()
    {
        var report = new byte[ReportSize];
        report[0] = ReportId;
        report[1] = CmdApply;
        report[2] = 0x02;
        report[3] = 0x04;
        return report;
    }

    /// <summary>Wählt Profil 0 als aktives Profil — wird einmalig beim Verbindungsaufbau gesendet,
    /// genau wie im Original-Konstruktor.</summary>
    public static byte[] BuildSelectActiveProfilePacket() => BuildWritePacket(AddressActiveProfile, 0x00);

    public static byte[] BuildSetColorPacket(byte r, byte g, byte b) => BuildWritePacket(AddressColor, r, g, b);

    /// <summary>Modus ohne feste Farbe (z. B. Regenbogen) — Geschwindigkeit wird im Original immer mit
    /// 0 übergeben, "On"-Flag ist fest gesetzt.</summary>
    public static byte[] BuildSetModePacket(Mode mode, byte speed = 0) =>
        BuildWritePacket(AddressMode, 0x01, speed, (byte)mode);

    /// <summary>Modus inklusive Farbe (statisch, Atmen, Blinken, Welle) — bei <see cref="Mode.Breathing"/>
    /// mit zufälliger Farbe muss der Aufrufer stattdessen <see cref="Mode.RandomBreathing"/> übergeben,
    /// das entscheidet die Farblogik, nicht dieses Protokoll.</summary>
    public static byte[] BuildSetModeWithColorPacket(Mode mode, byte speed, byte r, byte g, byte b) =>
        BuildWritePacket(AddressColor, r, g, b, 0x01, speed, (byte)mode);
}
