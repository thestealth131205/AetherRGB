// SPDX-License-Identifier: GPL-3.0-or-later
//
// Register-Layout, Zonen-/Modus-Enums und Befehlsablauf 1:1 aus dem offiziellen, quelloffenen
// OpenRGB-Treiber übernommen:
//   Controllers/ASRockSMBusController/ASRockSMBusControllerDetect.cpp                (Adam Honse, 14 Dec 2019)
//   Controllers/ASRockSMBusController/ASRockPolychromeV2SMBusController/
//       ASRockPolychromeV2SMBusController.h / .cpp                                   (Adam Honse, 13/14 Dec 2019)
//   Controllers/ASRockSMBusController/ASRockPolychromeV2SMBusController/
//       RGBController_ASRockPolychromeV2SMBus.h / .cpp                                (Adam Honse, 15 Dec 2019)
// (GPL-2.0-or-later, https://github.com/CalcProgrammer1/OpenRGB) — Übernahme zulässig, da AetherRGB
// seit dem Lizenzwechsel auf GPL-3.0-or-later steht (siehe CLAUDE.md/LICENSE).
//
// WICHTIG — SMBus/Chipsatz-Zugriff, UNGETESTET, EXPERIMENTELL:
// Dieses Protokoll spricht den Mainboard-Chipsatz direkt über SMBus an (dieselbe Busadresse 0x6A,
// über die unter anderem auch RAM-SPD-EEPROMs und diverse Hardware-Sensoren abgefragt werden).
// Ein fehlerhafter Zugriff kann im ungünstigsten Fall andere SMBus-Teilnehmer stören oder das Board
// in einen schlechten Zustand bringen. AetherRGB hat dafür KEINE eigene Testhardware — dieser
// Provider bleibt deshalb standardmäßig deaktiviert (siehe AsRockSmbusConfig.Enabled = false) und
// MUSS vom Nutzer aktiv eingeschaltet werden. Jede sichtbare UI-Stelle dafür muss als
// "ungetestet / experimentell / Risiko für Hardware-Schäden" gekennzeichnet sein.
//
// Diese Klasse enthält NUR den reinen Protokoll-/Befehlsteil (Register-Konstanten, Byte-Layout,
// Ablauflogik) — keine SMBus-Transportimplementierung. Der tatsächliche Zugriff auf den Chipsatz
// läuft über <see cref="ISmBusTransport"/>, das im Original durch i2c_smbus_interface
// (Linux i2c-dev bzw. unter Windows den PawnIO-Kernel-Treiber) implementiert wird — siehe
// PawnIoSmBusTransport.cs für den aktuellen (bewusst nicht funktionsfähigen) Stand dieser
// Integration.
namespace AetherRGB.Providers.AsRockSmbus;

/// <summary>SMBus-Register des ASRock-Polychrome-v2-Controllers, 1:1 aus
/// <c>ASRockPolychromeV2SMBusController.h</c> (enum ohne Namen, <c>POLYCHROME_V2_REG_*</c>).</summary>
public enum PolychromeV2Register : byte
{
    FirmwareVersion = 0x00,
    Mode            = 0x30,
    LedSelect       = 0x31,
    LedCount        = 0x32,
    LedConfig       = 0x33,
    Color           = 0x34,
    ArgbGrb         = 0x35,
}

/// <summary>Zonen-Indizes, 1:1 aus <c>POLYCHROME_V2_ZONE_*</c>. Reihenfolge entspricht der
/// Byte-Reihenfolge, die <c>LedConfig</c> (6 Byte) zurückliefert.</summary>
public enum PolychromeV2Zone : byte
{
    Zone1 = 0x00,              // RGB LED 1 Header
    Zone2 = 0x01,              // RGB LED 2 Header
    Zone3 = 0x02,              // Audio/PCH-Zone
    Zone4 = 0x03,              // Audio/PCH-Zone
    Zone5 = 0x04,              // IO-Cover-Zone
    Addressable = 0x05,        // Addressable-Header (nur 1 "Proxy"-LED ansteuerbar, kein Pro-LED-ARGB)
}

/// <summary>Modi, 1:1 aus <c>POLYCHROME_V2_MODE_*</c>. AetherRGB nutzt effektiv nur
/// <see cref="Static"/> (Direct-artiger Modus für die eigene Effekt-Engine) — die übrigen sind
/// geräteinterne Animationen, hier nur der Vollständigkeit halber übernommen.</summary>
public enum PolychromeV2Mode : byte
{
    Off            = 0x10,
    Static         = 0x11,
    Breathing      = 0x12,
    Strobe         = 0x13,
    SpectrumCycle  = 0x14,
    Random         = 0x15,
    Wave           = 0x17,
    Spring         = 0x18,
    Stack          = 0x19,
    Cram           = 0x1A,
    Scan           = 0x1B,
    Neon           = 0x1C,
    Water          = 0x1D,
    Rainbow        = 0x1E,
}

/// <summary>Geräte-"Typ"-Byte, wie es <c>ASRockSMBusControllerDetect.cpp</c> aus dem höheren Byte
/// der Firmware-Version ableitet (Major-Version = Typ). Nur <see cref="PolychromeV2"/> ist hier
/// portiert — ASR-RGB (v1-Firmware) und Polychrome v1 sind bewusst nicht enthalten.</summary>
public enum AsRockBoardType : byte
{
    Unknown       = 0x00,
    AsrLed        = 0x01,
    PolychromeV1  = 0x02,
    PolychromeV2  = 0x03,
}

public static class AsRockPolychromeV2SmBusProtocol
{
    /// <summary>Feste SMBus-Adresse, an der sich ASRock-Boards (ASR-RGB und beide Polychrome-
    /// Generationen) melden — <c>SMBUS_ADDRESS</c> im Original.</summary>
    public const byte SmBusAddress = 0x6A;

    public const int ZoneCount = 6;

    /// <summary>Maximale Anzahl ARGB-LEDs am Addressable-Header laut Original
    /// (<c>POLYCHROME_V2_ZONE_ADDRESSABLE_MAX</c>) — wird hier nicht weiter genutzt, weil pro-LED-
    /// ARGB-Ansteuerung laut Originalkommentar ohnehin nicht möglich ist ("Per ARGB LED support is
    /// not possible with these devices").</summary>
    public const int AddressableMax = 0x64;

    /// <summary>Fester LED-Select-Wert für den Addressable-Header, 1:1 aus
    /// <c>RGBController_ASRockPolychromeV2SMBus::SetupZones</c> (<c>new_led-&gt;value = 0x19</c>).</summary>
    public const byte AddressableLedSelectValue = 0x19;

    private static readonly string[] ZoneNames =
    {
        "RGB LED 1 Header", "RGB LED 2 Header", "Audio", "PCH", "IO Cover", "Addressable Header"
    };

    public static string ZoneName(PolychromeV2Zone zone) => ZoneNames[(int)zone];

    /// <summary>Entspricht <c>TestForPolychromeSMBusController</c> — reine Existenzprüfung per
    /// SMBus-Quick-Write. Antwortet überhaupt ein Gerät an <see cref="SmBusAddress"/>?</summary>
    public static bool ProbeDevicePresent(ISmBusTransport bus)
        => bus.WriteQuick(SmBusAddress);

    /// <summary>Entspricht <c>GetFirmwareVersion</c> im Detector: liest 2 Byte aus Register
    /// <see cref="PolychromeV2Register.FirmwareVersion"/>; das höhere Byte ist der Board-Typ
    /// (<see cref="AsRockBoardType"/>), das niedrigere die Minor-Version.</summary>
    public static bool TryReadFirmwareVersion(ISmBusTransport bus, out ushort rawVersion, out AsRockBoardType boardType)
    {
        var buf = new byte[32];
        int n = bus.ReadBlockData(SmBusAddress, (byte)PolychromeV2Register.FirmwareVersion, buf);
        if (n != 2)
        {
            rawVersion = 0;
            boardType = AsRockBoardType.Unknown;
            return false;
        }

        // Original: asrock_version_u16.msb = asrock_version[0]; .lsb = asrock_version[1];
        byte major = buf[0];
        byte minor = buf[1];
        rawVersion = (ushort)((major << 8) | minor);
        boardType = (AsRockBoardType)major;
        return true;
    }

    public static string FormatFirmwareVersion(ushort rawVersion)
        => $"{rawVersion >> 8}.{rawVersion & 0xFF}";

    /// <summary>Entspricht <c>ASRockPolychromeV2SMBusController::ReadLEDConfiguration</c>: liest den
    /// 6-Byte-<c>LedConfig</c>-Block (ein Byte LED-Anzahl je Zone). Schlägt die Lese-Antwort fehl
    /// (nicht genau 6 Byte), liefert das Original wie hier überall-0 zurück statt einen Fehler zu
    /// werfen — ein nicht antwortendes/unbekanntes Gerät zeigt sich dann einfach als "keine Zonen".</summary>
    public static byte[] ReadZoneLedCounts(ISmBusTransport bus)
    {
        var counts = new byte[ZoneCount];
        var buf = new byte[32];
        if (bus.ReadBlockData(SmBusAddress, (byte)PolychromeV2Register.LedConfig, buf) == ZoneCount)
        {
            Array.Copy(buf, counts, ZoneCount);
        }
        return counts;
    }

    /// <summary>Entspricht <c>ASRockPolychromeV2SMBusController::SetMode</c>: schreibt den Modus,
    /// setzt die LED-Anzahl-Auswahl auf 0 ("eine einzelne LED") und schreibt — außer bei
    /// <see cref="PolychromeV2Mode.Off"/>/<see cref="PolychromeV2Mode.Static"/> — zusätzlich die
    /// Geschwindigkeit in das zum Modus gehörende Register (im Original ist das Modus-Byte
    /// zugleich die Registeradresse für "Speed"). Zwischen den SMBus-Transaktionen liegt im
    /// Original je 1 ms Pause — hier per <see cref="Thread.Sleep"/> übernommen, weil Polychrome-
    /// Controller laut Originalkommentar sonst Schreibzugriffe verwerfen können.</summary>
    public static void SetMode(ISmBusTransport bus, PolychromeV2Mode mode, byte speed)
    {
        bus.WriteBlockData(SmBusAddress, (byte)PolychromeV2Register.Mode, new[] { (byte)mode });
        Thread.Sleep(1);

        bus.WriteBlockData(SmBusAddress, (byte)PolychromeV2Register.LedCount, Array.Empty<byte>());
        Thread.Sleep(1);

        switch (mode)
        {
            case PolychromeV2Mode.Off:
            case PolychromeV2Mode.Static:
                break;
            default:
                bus.WriteBlockData(SmBusAddress, (byte)mode, new[] { speed });
                Thread.Sleep(1);
                break;
        }
    }

    /// <summary>Entspricht <c>ASRockPolychromeV2SMBusController::SetColorsAndSpeed</c>: wählt eine
    /// LED aus und schreibt deren Farbe (+ zuletzt gesetzte Geschwindigkeit) in das feste
    /// Color-Register. Für <see cref="PolychromeV2Mode.Off"/>/<see cref="PolychromeV2Mode.Rainbow"/>/
    /// <see cref="PolychromeV2Mode.SpectrumCycle"/> überspringt das Original diese Schreibzugriffe
    /// komplett (geräteinterne Animationsmodi brauchen keine Farbe je LED) — hier identisch
    /// nachgebildet.</summary>
    public static void SetColorsAndSpeed(ISmBusTransport bus, PolychromeV2Mode activeMode, byte led, byte red, byte green, byte blue, byte speed)
    {
        switch (activeMode)
        {
            case PolychromeV2Mode.Off:
            case PolychromeV2Mode.Rainbow:
            case PolychromeV2Mode.SpectrumCycle:
                return;
        }

        bus.WriteBlockData(SmBusAddress, (byte)PolychromeV2Register.LedSelect, new[] { led });
        Thread.Sleep(1);

        bus.WriteBlockData(SmBusAddress, (byte)PolychromeV2Register.Color, new[] { red, green, blue, speed });
        Thread.Sleep(1);
    }
}
