namespace AetherRGB.Providers.AsRockPolychrome;

/// <summary>Zonen-Typen des Polychrome-USB-Controllers. Werte 1:1 aus dem offiziellen, quelloffenen
/// OpenRGB-Treiber übernommen (GPL-2.0-or-later), nicht geraten:
/// https://github.com/CalcProgrammer1/OpenRGB/tree/master/Controllers/ASRockPolychromeUSBController
/// (ASRockPolychromeUSBController.h, Stand 10.12.2026).</summary>
public enum PolychromeZoneType
{
    Rgb1 = 0x00,
    Rgb2 = 0x01,
    Argb1 = 0x02,
    Argb2 = 0x03,
    Pch = 0x04,
    IoCover = 0x05,
    Pcb = 0x06,
    Audio = 0x07
}

public enum PolychromeDeviceType { Fixed, Addressable }

/// <summary>Eine vom Controller gemeldete Zone — nach dem Einlesen der Konfigurationstabellen bekannt.</summary>
public sealed record PolychromeZoneInfo(PolychromeZoneType ZoneType, int LedCount, bool RgSwap, PolychromeDeviceType DeviceType)
{
    public string DisplayName => ZoneNames[(int)ZoneType];

    public static readonly string[] ZoneNames =
    {
        "RGB LED 1 Header",
        "RGB LED 2 Header",
        "Addressable Header 1",
        "Addressable Header 2",
        "PCH",
        "IO Cover",
        "PCB",
        "Addressable Header 3/Audio",
    };
}

/// <summary>Bekannte ASRock-Polychrome-USB-Geräte. Vendor-/Produkt-IDs 1:1 aus
/// ASRockPolychromeUSBControllerDetect.cpp übernommen.</summary>
public static class PolychromeDevices
{
    public const int AsRockVid = 0x26CE;

    /// <summary>Polychrome-USB-fähiges Mainboard (die übliche, häufigste Variante).</summary>
    public const int MotherboardPid = 0x01A2;

    /// <summary>ASRock-Deskmini-Zusatzgerät mit eigenem adressierbarem LED-Strip-Anschluss.</summary>
    public const int DeskminiAddressableStripPid = 0x01A6;

    public static readonly IReadOnlyList<int> KnownProductIds = new[] { MotherboardPid, DeskminiAddressableStripPid };

    /// <summary>Boards, deren LED-Firmware im Direct-Modus nur flackert: B550 Phantom Gaming 4 (an echter
    /// Hardware geprüft), B550M Pro4 (OpenRGB-Fehlerbericht 3641).</summary>
    private static readonly string[] StaticModeBoards = { "B550 Phantom Gaming 4", "B550M Pro4" };

    public static bool BoardNeedsStaticMode()
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        return key?.GetValue("BaseBoardProduct") is string board &&
               StaticModeBoards.Any(b => board.StartsWith(b, StringComparison.OrdinalIgnoreCase));
    }
}
