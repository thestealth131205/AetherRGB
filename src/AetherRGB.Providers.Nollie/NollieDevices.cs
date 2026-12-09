namespace AetherRGB.Providers.Nollie;

/// <summary>Sendeprotokoll des jeweiligen Nollie-Modells. "FastSend" (65-Byte-Pakete, bis zu 21
/// LEDs pro Paket, am Ende ein separater "Anzeigen"-Befehl) für 1/8/28-Kanal-Modelle, "HighSpeed"
/// (ein einziges 1025-Byte-Paket pro Kanal, keine Show-Befehl nötig) für die 16/32-Kanal-Modelle.</summary>
public enum NollieProtocolFamily { HighSpeed, FastSend }

/// <summary>Beschreibt ein bekanntes Nollie-Modell (Marktname u. a. "Nollie", "Nobbie", "Prism8" —
/// baugleiche Hardware unter verschiedenen Handelsmarken). Alle Werte sind 1:1 aus dem offiziellen,
/// quelloffenen OpenRGB-Treiber übernommen (GPL-2.0-or-later), nicht geraten:
/// https://github.com/CalcProgrammer1/OpenRGB/tree/master/Controllers/NollieController
/// (NollieDevices.h/.cpp, Stand 20.03.2026). Dadurch entfällt hier die sonst übliche
/// Trial-and-Error-Diagnose wie bei der Redragon-Maus — das Protokoll ist bereits von einem
/// etablierten, quelloffenen Projekt gegen echte Hardware verifiziert.</summary>
public sealed record NollieDeviceSpec(
    string DisplayName,
    int Vid,
    int Pid,
    int Channels,
    int DefaultLedsPerChannel,
    NollieProtocolFamily Family,
    int PacketGroup,
    bool SwapGreenRed,
    IReadOnlyList<int>? ChannelIndex = null,
    int? RequiredInterfaceNumber = null);

public static class NollieDevices
{
    /// <summary>Kanalnummern für die MOS-Schaltung (nur beim reinen Nollie-32-Kanal-Gerät relevant)
    /// und für die beiden besonderen "Flag"-Pakete beim HighSpeed-Protokoll.</summary>
    public const int Flag1Channel = 15;
    public const int Flag2Channel = 31;

    // Kanal-Neuverdrahtung für 32/16-Kanal-Geräte — physische USB-Kanalnummer je Zonenindex.
    // 1:1 aus NollieDevices.cpp übernommen (ch32/ch16/n16).
    private static readonly int[] Ch32 = { 5, 4, 3, 2, 1, 0, 15, 14, 26, 27, 28, 29, 30, 31, 8, 9, 19, 18, 17, 16, 7, 6, 25, 24, 23, 22, 21, 20, 13, 12, 11, 10 };
    private static readonly int[] Ch16 = { 19, 18, 17, 16, 24, 25, 26, 27, 20, 21, 22, 23, 31, 30, 29, 28, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15 };
    private static readonly int[] N16 = { 3, 2, 1, 0, 8, 9, 10, 11, 4, 5, 6, 7, 15, 14, 13, 12 };

    // Vendor-/Produkt-IDs aus NollieDevices.h.
    private const int NollieRgbOs2Vid = 0x16D5;
    private const int Nollie8PlusVid = 0x3A59;
    private const int Nollie32Vid = 0x3061;
    private const int Nollie16Vid = 0x3061;
    private const int Nollie8Vid = 0x16D2;
    private const int Nollie1Vid = 0x16D2;
    private const int Nollie28Vid = 0x16D2;

    private const int Nollie32Pid = 0x4714;
    private const int Nollie16Pid = 0x4716;
    private const int Nollie8Pid = 0x1F01;
    private const int Nollie1Pid = 0x1F11;
    private const int Nollie28_12Pid = 0x1616;
    private const int Nollie28_L1Pid = 0x1617;
    private const int Nollie28_L2Pid = 0x1618;
    private const int Nollie1_OS2_1Pid = 0x2A01;
    private const int Nollie8_OS2_1Pid = 0x2A08;
    private const int Prism8_OS2_1Pid = 0x2C08;
    private const int Nollie16_OS2_1Pid = 0x2A16;
    private const int Nollie32_OS2_1Pid = 0x2A32;
    private const int Nollie8PlusPid = 0x92A8;

    /// <summary>Alle bekannten Nollie-Varianten, in Suchreihenfolge. Die konkrete Hardware aus dem
    /// Screenshot ("Nollie 8" / 8 Kanäle, 126 LEDs/Kanal, OpenRGB- und SignalRGB-kompatibel) ist
    /// hier als "Nollie 8CH" (Standardfirmware) und ihre OS2-Varianten enthalten — welche davon
    /// zutrifft, hängt von der Firmware-Version des konkreten Geräts ab, die automatische Suche
    /// probiert alle durch.</summary>
    public static readonly IReadOnlyList<NollieDeviceSpec> All = new[]
    {
        new NollieDeviceSpec("Nollie 32CH", Nollie32Vid, Nollie32Pid, 32, 256, NollieProtocolFamily.HighSpeed, 0, true, Ch32),
        new NollieDeviceSpec("Nollie 16CH", Nollie16Vid, Nollie16Pid, 16, 256, NollieProtocolFamily.HighSpeed, 0, true, Ch16),
        new NollieDeviceSpec("Nollie 8CH", Nollie8Vid, Nollie8Pid, 8, 126, NollieProtocolFamily.FastSend, 6, true),
        new NollieDeviceSpec("Nollie 1CH", Nollie1Vid, Nollie1Pid, 1, 630, NollieProtocolFamily.FastSend, 30, true),
        new NollieDeviceSpec("Nollie 28 (12)", Nollie28Vid, Nollie28_12Pid, 1, 42, NollieProtocolFamily.FastSend, 2, false),
        new NollieDeviceSpec("Nollie 28 L1", Nollie28Vid, Nollie28_L1Pid, 8, 525, NollieProtocolFamily.FastSend, 25, false),
        new NollieDeviceSpec("Nollie 28 L2", Nollie28Vid, Nollie28_L2Pid, 8, 525, NollieProtocolFamily.FastSend, 25, false),
        new NollieDeviceSpec("Nollie 32CH (OS2)", NollieRgbOs2Vid, Nollie32Pid, 32, 256, NollieProtocolFamily.HighSpeed, 0, true, Ch32),
        new NollieDeviceSpec("Nollie 16CH (OS2)", NollieRgbOs2Vid, Nollie16Pid, 16, 256, NollieProtocolFamily.HighSpeed, 0, true, N16),
        new NollieDeviceSpec("Nollie 8CH (OS2)", NollieRgbOs2Vid, Nollie8Pid, 8, 126, NollieProtocolFamily.FastSend, 6, true),
        new NollieDeviceSpec("Nollie 1CH (OS2)", NollieRgbOs2Vid, Nollie1Pid, 1, 630, NollieProtocolFamily.FastSend, 30, true),
        new NollieDeviceSpec("Nollie 32CH (OS2.1)", NollieRgbOs2Vid, Nollie32_OS2_1Pid, 32, 256, NollieProtocolFamily.HighSpeed, 0, true, Ch32, RequiredInterfaceNumber: 0),
        new NollieDeviceSpec("Nollie 16CH (OS2.1)", NollieRgbOs2Vid, Nollie16_OS2_1Pid, 16, 256, NollieProtocolFamily.HighSpeed, 0, true, N16, RequiredInterfaceNumber: 0),
        new NollieDeviceSpec("Nollie 8CH (OS2.1)", NollieRgbOs2Vid, Nollie8_OS2_1Pid, 8, 126, NollieProtocolFamily.FastSend, 6, true, RequiredInterfaceNumber: 2),
        new NollieDeviceSpec("Prism8 8CH (OS2.1)", NollieRgbOs2Vid, Prism8_OS2_1Pid, 8, 126, NollieProtocolFamily.FastSend, 6, true, RequiredInterfaceNumber: 2),
        new NollieDeviceSpec("Nollie 1CH (OS2.1)", NollieRgbOs2Vid, Nollie1_OS2_1Pid, 1, 630, NollieProtocolFamily.FastSend, 30, true, RequiredInterfaceNumber: 2),
        new NollieDeviceSpec("Nollie 8 Plus", Nollie8PlusVid, Nollie8PlusPid, 8, 126, NollieProtocolFamily.FastSend, 6, true, RequiredInterfaceNumber: 2),
    };
}
