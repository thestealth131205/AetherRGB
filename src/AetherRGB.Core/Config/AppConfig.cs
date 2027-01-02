using System.Text.Json;
using System.Text.Json.Serialization;

namespace AetherRGB.Core.Config;

/// <summary>OpenRGB-SDK-Server als Fallback für noch nicht nativ portierte Geräte — standardmäßig aus,
/// AetherRGB läuft eigenständig. Wird von „Geräte suchen“ nicht automatisch eingeschaltet.</summary>
public sealed class OpenRgbConfig
{
    public bool Enabled { get; set; }
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 6742;
}

public sealed class WledInstanceConfig
{
    public required string Name { get; set; }
    public required string Host { get; set; }
}

/// <summary>Standardmäßig an; ohne Token wird trotzdem kein Provider aufgebaut.</summary>
public sealed class HomeAssistantConfig
{
    public bool Enabled { get; set; } = true;
    public string BaseUrl { get; set; } = "http://homeassistant.local:8123";
    public string LongLivedToken { get; set; } = "";

    /// <summary>Höchstens ein Befehl pro HA-Licht alle so viele Sekunden (Mittelwert der Effektfarben
    /// dazwischen). Mindestens 3 — mehr vertragen viele Lampen/Funknetze nicht.</summary>
    public double MinUpdateIntervalSeconds { get; set; } = 3;

    /// <summary>HA-<c>transition</c> = Intervall mitsenden, damit Lampen weich überblenden.</summary>
    public bool UseTransition { get; set; } = true;
}

/// <summary>Spiele mit Razer-Chroma-Unterstützung: Empfang über die Bridge-DLL (UDP 127.0.0.1:34535) und
/// den nachgebauten Chroma-REST-Server (localhost:54235). Beides nur lokal.</summary>
public sealed class RazerChromaConfig
{
    public bool Enabled { get; set; } = true;
}

public enum ScreenCaptureMethod
{
    /// <summary>Desktop Duplication, bei Fehlern GDI.</summary>
    Auto,
    /// <summary>Nur Desktop Duplication (DXGI) — wie OBS „Bildschirmaufnahme“.</summary>
    DesktopDuplication,
    /// <summary>Nur GDI (BitBlt) — langsamer, aber auch dort, wo DXGI nicht geht. Zeigt bei exklusivem Vollbild oft Schwarz.</summary>
    Gdi,
}

/// <summary>Bildschirm-Sync: liest nur das fertige Bild eines Monitors über die Windows-Bildschirmaufnahme.</summary>
public sealed class ScreenSyncConfig
{
    /// <summary>Gerätename des Monitors (z. B. <c>\\.\DISPLAY1</c>), leer = automatisch der Monitor mit dem Fenster im Vordergrund.</summary>
    public string Monitor { get; set; } = "";

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ScreenCaptureMethod Method { get; set; } = ScreenCaptureMethod.Auto;

    /// <summary>Höchstens so viele Bilder pro Sekunde aufnehmen und auswerten. 15 reicht für Leben, Sturm und Schaden
    /// und kostet etwa halb so viel CPU wie 30.</summary>
    public int MaxFps { get; set; } = 15;

    /// <summary>Sättigung der gemessenen Mischfarben in Prozent (100 = wie auf dem Bildschirm). Gemittelte Farben sind
    /// blass, auf LEDs wirken sie mit mehr Sättigung wie das Bild.</summary>
    public int SaturationPercent { get; set; } = 160;

    public const int MinSaturationPercent = 100, MaxSaturationPercent = 300;

    /// <summary>Profil, wenn kein Spiel mit eigenem Profil im Vordergrund läuft.</summary>
    public string DefaultProfileId { get; set; } = "fortnite";
}

/// <summary>Sensor-Panel auf einem Zweitdisplay (z. B. 5"-USB-Display mit 1024 × 600), Werte aus Windows, NVIDIA und AIDA64.</summary>
public sealed class SensorPanelConfig
{
    /// <summary>Panel als randloses Vollbild auf dem Zweitdisplay zeigen. Standardmäßig an.</summary>
    public bool DisplayEnabled { get; set; } = true;

    /// <summary>Gerätename des Monitors (z. B. <c>\\.\DISPLAY3</c>), leer = automatisch: ein Monitor, der nicht der
    /// Hauptmonitor ist, bevorzugt mit genau der Panel-Auflösung.</summary>
    public string Monitor { get; set; } = "";

    /// <summary>Stabile Kennung (Monitor-Interface-Pfad) zu <see cref="Monitor"/> — damit der gewählte Monitor auch
    /// wiedergefunden wird, wenn Windows ihm nach einer Neuinitialisierung eine andere DISPLAY-Nummer gibt.</summary>
    public string MonitorId { get; set; } = "";

    public string PanelId { get; set; } = "uebersicht";

    /// <summary>Werte aus dem gemeinsamen Speicher von AIDA64 lesen (dort muss „Gemeinsamen Speicher aktivieren“ an sein).</summary>
    public bool UseAida64 { get; set; } = true;

    /// <summary>NVIDIA-Grafikkarten über nvml.dll aus dem Treiber abfragen.</summary>
    public bool UseNvidia { get; set; } = true;

    /// <summary>Abfrage-Intervall der Sensoren in Millisekunden.</summary>
    public int IntervalMs { get; set; } = 1000;

    /// <summary>Bilder pro Sekunde auf dem Display (Animationen); das 5"-Display schafft laut Hersteller 25.</summary>
    public int Fps { get; set; } = 25;

    /// <summary>Panel-Fenster immer im Vordergrund halten.</summary>
    public bool Topmost { get; set; } = true;
}

public sealed class LocalApiConfig
{
    public bool Enabled { get; set; } = true;
    public int Port { get; set; } = 34533;
}

/// <summary>Über welchen Weg AetherRGB ein MSI-Mainboard (Mystic Light) steuert.</summary>
public enum MsiBackend
{
    /// <summary>Noch nicht entschieden — bei erkanntem MSI-Board fragt die App beim Start nach.</summary>
    Ask,
    /// <summary>Offizielles MSI Mystic Light SDK: klinkt sich in den laufenden MSI-Center-Dienst
    /// (LEDKeeper2) ein, saubere Koexistenz mit MSI Center, aber begrenzte Bildrate.</summary>
    MysticLightSdk,
    /// <summary>Eigene Variante: direkt per USB/HID, ohne MSI Center (experimentell, siehe
    /// AetherRGB.Providers.MsiMysticLight).</summary>
    DirectHid,
    /// <summary>MSI-Board nicht direkt steuern (z. B. weil es schon über OpenRGB läuft).</summary>
    Off
}

public sealed class MsiMysticLightConfig
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    /// <summary>Standard <see cref="MsiBackend.Off"/>: MSI-Mainboards laufen direkt über
    /// <see cref="MsiMotherboardConfig"/>, das SDK bleibt nur als Option.</summary>
    public MsiBackend Backend { get; set; } = MsiBackend.Off;

    /// <summary>Optionaler Pfad zur MysticLight_SDK(_x64).dll. Leer = im Programmordner und in
    /// %APPDATA%\AetherRGB suchen. Die DLL wird nicht mitgeliefert (MSI-Lizenz).</summary>
    public string SdkDllPath { get; set; } = "";

    /// <summary>Nur für <see cref="MsiBackend.MysticLightSdk"/>: höchstens so viele Farb-Updates pro
    /// Sekunde an MSI schicken. Jeder SetLedColor-Aufruf wird zu einem USB-Schreibvorgang am
    /// Board-Controller; zu viele davon bringen ihn zum Absturz (USB trennt und verbindet neu). Bei
    /// Problemen regelt der Provider selbst unter diesen Wert herunter. Standard 10 (seit 0.3.6, vorher 15):
    /// am B550 mit 3 Anschlüssen à ~31 ms die natürliche Grenze, dort flüssig und stabil.</summary>
    public int SdkMaxUpdatesPerSecond { get; set; } = 10;

    /// <summary>Nur für <see cref="MsiBackend.MysticLightSdk"/>: ARGB-Anschlüsse (JRAINBOW, PCH) LED für LED
    /// über "Direct Lighting Control" steuern. Aus = jeder Anschluss zeigt eine Mischfarbe.</summary>
    public bool SdkPerLed { get; set; } = true;

    /// <summary>Nur für <see cref="MsiBackend.MysticLightSdk"/> mit <see cref="SdkPerLed"/>: nur die laut
    /// LED-Anordnung belegten LEDs senden, der Rest des Headers wird einmal schwarz gesetzt.</summary>
    public bool SdkSendOnlyUsedLeds { get; set; } = true;

    /// <summary>Nur für <see cref="MsiBackend.DirectHid"/>: LED-Anzahl der Sammelzone.</summary>
    public int LedCountOverride { get; set; } = 1;

    /// <summary>Erlaubt die Windows-Aufgabenplanung, AetherRGB beim Anmelden mit Administratorrechten
    /// und OHNE UAC-Abfrage zu starten (nötig, damit das Mystic Light SDK im Autostart funktioniert).
    /// Null = noch nicht gefragt — die App fragt dann einmal nach, bevor sie die Aufgabe anlegt.
    /// False = abgelehnt, kein erneutes Nachfragen; Autostart läuft dann ohne Adminrechte (UAC bei jeder
    /// Anmeldung). Absichtlich kein automatisches "ja", weil ein elevierter Task ohne UAC-Abfrage genau
    /// das Muster ist, nach dem Antiviren-Heuristik (und wachsame Nutzer) suchen.</summary>
    public bool? ElevatedAutostartConsent { get; set; }

    /// <summary>Alter Schalter aus Version ≤ 0.3.0 — wird beim Laden in <see cref="Backend"/>
    /// übernommen und danach nicht mehr geschrieben.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Enabled { get; set; }
}

/// <summary>Wie ein Lüfter angesteuert wird. <see cref="SmartEfficient"/>/<see cref="SmartQuiet"/> sind das
/// Ergebnis der Smart-Kalibrierung — technisch auch eine Kurve (<see cref="FanProfileConfig.Curve"/>), der
/// Modus merkt sich nur, welches Profil zuletzt angelegt wurde.</summary>
/// <summary>Redragon-Maus (z. B. M914) per eigenem, reverse-engineertem USB/HID-Protokoll — bewusst ohne
/// OpenRGB als Zwischenschicht, weil die M914 dort nicht bestätigt unterstützt ist. Siehe
/// <see cref="AetherRGB.Providers.Redragon.RedragonHidProtocol"/> für den Status (unverifiziert).</summary>
public sealed class RedragonConfig
{
    public bool Enabled { get; set; }

    /// <summary>0 = Standard-Vendor-ID 0x04D9 (Redragon, laut OpenRGB-Treiber) verwenden.</summary>
    public int VendorIdOverride { get; set; }

    /// <summary>0 = alle bekannten Redragon-Produkt-IDs durchprobieren statt einer festen. Hilfreich,
    /// falls mehrere Redragon-Geräte angeschlossen sind, ein (noch) nicht gelistetes Modell angesprochen
    /// werden soll, oder die Auto-Erkennung das falsche Interface trifft — der Wert steht nach einem
    /// erfolgreichen Verbinden im Log.</summary>
    public int ProductIdOverride { get; set; }

    /// <summary>LED-Anzahl der gemeldeten Sammelzone (die M914 hat nach öffentlich sichtbaren Fotos ein
    /// Logo und einen Scrollrad-Ring, ohne verifizierte Einzelansteuerung also eine Zone).</summary>
    public int LedCountOverride { get; set; } = 1;
}

/// <summary>Nollie-ARGB-Hub (auch als "Nobbie"/"Prism8" verkauft, 1/8/16/28/32-Kanal-Varianten) per
/// eigenem USB/HID-Protokoll, ohne OpenRGB. Anders als bei <see cref="RedragonConfig"/> ist das
/// Protokoll hier kein Rateversuch, sondern 1:1 aus dem quelloffenen, verifizierten OpenRGB-Treiber
/// übernommen (siehe <see cref="AetherRGB.Providers.Nollie.NollieDevices"/>) — ganz ohne manuelle
/// Vendor-/Produkt-ID-Eingabe. Wie alle Geräteklassen standardmäßig aus, „Geräte suchen“ schaltet sie ein,
/// sobald ein Hub gefunden wird.</summary>
public sealed class NollieConfig
{
    public bool Enabled { get; set; }

    /// <summary>0 = die vom erkannten Modell gemeldete Standard-LED-Zahl je Kanal verwenden (z. B. 126
    /// beim Nollie 8CH, passend zur Herstellerangabe "126 LED/Port").</summary>
    public int LedsPerChannelOverride { get; set; }

    /// <summary>Wiedergabe-/Ansteuerungsrate zum Hub, analog zum FPS-Regler in der Nollie-Originalsoftware.
    /// Standard 30 FPS (lief dort flüssig), bis maximal 80 FPS begrenzbar.</summary>
    public int TargetFps { get; set; } = 30;
}

/// <summary>Arctic-4-Kanal-RGB-Controller (CH341-USB-Seriell-Adapter), ohne OpenRGB. Protokoll ist
/// 1:1 aus dem quelloffenen, verifizierten OpenRGB-Treiber übernommen (siehe
/// <see cref="AetherRGB.Providers.Arctic.ArcticProtocol"/>). Standardmäßig aus, „Geräte suchen“
/// schaltet ihn ein, sobald ein passendes Gerät gefunden wird.</summary>
public sealed class ArcticConfig
{
    public bool Enabled { get; set; }
}

/// <summary>AMD Wraith Prism (Cooler-Master-Kühler), ohne OpenRGB. Protokoll ist 1:1 aus dem
/// quelloffenen, verifizierten OpenRGB-Treiber übernommen (siehe
/// <see cref="AetherRGB.Providers.AmdWraithPrism.WraithPrismProtocol"/>). Standardmäßig aus, „Geräte suchen“
/// schaltet ihn ein, sobald ein passendes Gerät gefunden wird.</summary>
public sealed class AmdWraithPrismConfig
{
    public bool Enabled { get; set; }
}

/// <summary>MSI-Gaming-Monitor (Rückseiten-RGB), ohne OpenRGB. Protokoll inkl. Versions-→Layout-
/// Tabelle 1:1 aus dem quelloffenen OpenRGB-Treiber übernommen (siehe
/// <see cref="AetherRGB.Providers.MsiMonitor.MsiMonitorProtocol"/>) — standardmäßig aus wie alle
/// Geräteklassen („Geräte suchen“ schaltet ihn bei Fund ein), laut Originaltreiber nur Layout-Version 34 (MPG 322URX) tatsächlich hardwareverifiziert ist.</summary>
public sealed class MsiMonitorConfig
{
    public bool Enabled { get; set; }
}

/// <summary>Tastaturbeleuchtung von ThinkPads über den Lenovo-Treiber IBMPmDrv. Standardmäßig aus,
/// „Geräte suchen“ schaltet sie bei Fund ein.</summary>
public sealed class ThinkPadBacklightConfig
{
    public bool Enabled { get; set; }
}

/// <summary>Ältere ASUS-Peripherie ohne Mystic-Light/Aura-Sync (Strix-Claw-Maus, Sagaris-GK1100-,
/// Cerberus-Mech-Tastatur), ohne OpenRGB. Protokolle 1:1 aus dem quelloffenen OpenRGB-Treiber
/// übernommen (siehe <see cref="AetherRGB.Providers.AsusLegacyUsb.AsusLegacyUsbDeviceProvider"/>).
/// Standardmäßig aus, „Geräte suchen“ schaltet ihn bei Fund ein.</summary>
public sealed class AsusLegacyUsbConfig
{
    public bool Enabled { get; set; }
}

/// <summary>ASUS Aura Core (Tastatur oder GA15DH-Notebook-LED-Leiste), ohne OpenRGB. Protokoll 1:1
/// aus dem quelloffenen, verifizierten OpenRGB-Treiber übernommen (siehe
/// <see cref="AetherRGB.Providers.AsusAuraCore.AuraCoreProtocol"/>). Standardmäßig aus, „Geräte suchen“
/// schaltet ihn ein, sobald ein passendes Gerät gefunden wird.</summary>
public sealed class AsusAuraCoreConfig
{
    public bool Enabled { get; set; }
}

/// <summary>ASUS-Aura-Mainboard-ARGB-Header bzw. eigenständige Addressable-/Terminal-USB-Controller,
/// ohne OpenRGB — der "echte" ASUS-Aura-Mainboard-Fall aus CLAUDE.md. Protokoll 1:1 aus dem
/// quelloffenen, verifizierten OpenRGB-Treiber übernommen (siehe
/// <see cref="AetherRGB.Providers.AsusAuraUsb.AuraUsbProtocol"/>) — standardmäßig aus, „Geräte suchen“
/// schaltet ihn bei Fund ein.</summary>
public sealed class AsusAuraUsbConfig
{
    public bool Enabled { get; set; }

    /// <summary>LEDs pro Addressable-RGB-Header — das Gerät meldet diese Zahl nicht selbst, nur der
    /// Nutzer weiß, wie viele LEDs am Strip angeschlossen sind.</summary>
    public int AddressableLedCountOverride { get; set; } = 30;
}

/// <summary>ASRock-Polychrome-USB-Mainboard per eigenem USB/HID-Protokoll, ohne OpenRGB. Wie beim
/// Nollie-Hub ist das Protokoll kein Rateversuch, sondern 1:1 aus dem quelloffenen, verifizierten
/// OpenRGB-Treiber übernommen. Standardmäßig aus, „Geräte suchen“ schaltet ihn bei Fund ein.</summary>
public sealed class AsRockPolychromeConfig
{
    public bool Enabled { get; set; }

    /// <summary>Fester Modus statt Direct-Modus. null = je nach Mainboard.</summary>
    public bool? StaticMode { get; set; }
}

/// <summary>MSI-Mystic-Light-Mainboard, 112-Byte-Feature-Report-Generation, ohne OpenRGB. Protokoll
/// 1:1 aus dem quelloffenen OpenRGB-Treiber übernommen (siehe
/// <see cref="AetherRGB.Providers.MsiMotherboard.MsiMotherboard112Protocol"/>) — standardmäßig aus,
/// „Geräte suchen“ schaltet ihn bei Fund ein. Tritt neben, nicht statt,
/// den älteren Rateversuch in <see cref="MsiMysticLightConfig"/>.</summary>
public sealed class MsiMotherboardConfig
{
    public bool Enabled { get; set; }

    /// <summary>LED-Anzahl an JRAINBOW1/JRAINBOW2 (185-Byte-Boards wie das B550 Gaming Plus).
    /// 0 = den im Board gespeicherten Wert verwenden.</summary>
    public int JRainbow1Leds { get; set; }
    public int JRainbow2Leds { get; set; }

    /// <summary>Höchstens so viele Farbbilder pro Sekunde an das Board (185-Byte-Generation).</summary>
    public int MaxFps { get; set; } = 30;
}

/// <summary>ASRock-Mainboard-SMBus-Controller (Polychrome v2, Chipsatz-SMBus-Adresse 0x6A), ohne
/// OpenRGB. Protokoll 1:1 aus dem quelloffenen OpenRGB-Treiber übernommen (siehe
/// <see cref="AetherRGB.Providers.AsRockSmbus.AsRockPolychromeV2SmBusProtocol"/>) — ANDERS als die
/// übrigen verifizierten Protokolle hier standardmäßig DEAKTIVIERT (Opt-in), weil SMBus auch von
/// Sensoren/EEPROMs auf dem Mainboard genutzt wird und ein fehlerhafter Zugriff im ungünstigsten Fall
/// das Board beschädigen kann. Braucht zusätzlich den separat zu installierenden PawnIO-Treiber
/// (GPL, signierter Windows-Kernel-Treiber von namazso, https://github.com/namazso/PawnIO) — AetherRGB
/// bringt ihn NICHT mit und installiert ihn nicht automatisch.</summary>
public sealed class AsRockSmbusConfig
{
    public bool Enabled { get; set; } = false;

    /// <summary>Pfad zur vom Nutzer manuell ausgewählten, chipsatz-spezifischen PawnIO-Modul-Datei
    /// (z. B. <c>SmbusI801.bin</c> für Intel- oder <c>SmbusPIIX4.bin</c> für AMD-Mainboard-SMBus-
    /// Controller, aus den offiziellen PawnIO-Modulen/OpenRGB-Assets). AetherRGB lädt diese Datei
    /// bewusst NICHT automatisch aus dem Internet nach — der Nutzer muss sie selbst von pawnio.eu/
    /// GitHub beziehen und hier per Datei-Picker auswählen (siehe MainWindow-Einstellungen).</summary>
    public string ModulePath { get; set; } = "";
}

/// <summary>RGB-Arbeitsspeicher mit ENE-Controller (z. B. G.Skill Trident Z RGB/Neo) direkt am AMD-
/// Chipsatz-SMBus, ohne OpenRGB/PawnIO/Hersteller-Software (Port-Treiber kommt aus der ohnehin
/// mitgelieferten LibreHardwareMonitorLib). Protokoll aus OpenRGB portiert und am MSI B550 Gaming Plus
/// gegen echte Hardware geprüft. Als einzige Geräteklasse schon beim ersten Start an (auf Wunsch des
/// Nutzers); der Zugriff bleibt auf AMD-SMBus (PIIX4) beschränkt und verändert keine SPD-Daten.</summary>
public sealed class EneDramConfig
{
    public bool Enabled { get; set; } = true;

    /// <summary>Riegel, die sich eine SMBus-Adresse teilen (MSI Center legt z. B. alle auf 0x70), auf
    /// eigene Adressen verteilen, damit jeder einzeln steuerbar ist. Flüchtig bis zum Kaltstart.</summary>
    public bool SplitSharedAddresses { get; set; } = true;

    public int MaxFps { get; set; } = 30;
}

/// <summary>FanBus-Lüfter-/LED-Hub (serielle TTL-Schnittstelle, 38400 Baud), ohne OpenRGB. Protokoll
/// 1:1 aus dem quelloffenen, verifizierten OpenRGB-Treiber übernommen (siehe
/// <see cref="AetherRGB.Providers.FanBus.FanBusProtocol"/>). Der COM-Port muss manuell angegeben
/// werden — anders als USB-HID meldet sich ein TTL-Serial-Gerät nicht über eine Vendor-/Produkt-ID,
/// Windows vergibt nur einen COM-Port, den der Nutzer im Geräte-Manager nachsehen muss.</summary>
public sealed class FanBusConfig
{
    public bool Enabled { get; set; }
    public string ComPort { get; set; } = "";
}

/// <summary>Zuoya-X51-Tastatur (Bereich „Tastaturen“): ein-/ausschalten und Bildrate für Live-Effekte.
/// Profile und Makros liegen separat in %APPDATA%\AetherRGB\zuoyax51.json.</summary>
public sealed class ZuoyaX51Config
{
    public bool Enabled { get; set; }
    public int MaxFps { get; set; } = 20;
}

/// <summary>PREYON-Long-Claw-Tastatur: Alternative zur Zuoya X51 — je nach erkannter Hardware wird bei
/// der Gerätesuche automatisch die eine oder die andere aktiviert (siehe DetectableProviders in
/// MainWindow.xaml.cs). Protokoll noch nicht verifiziert, siehe
/// <see cref="AetherRGB.Providers.PreyonLongClaw.PreyonLongClawProtocol"/> — <see cref="VendorIdOverride"/>/
/// <see cref="ProductIdOverride"/> dienen vorerst nur der Diagnose (HID-Interfaces loggen), bis die echte
/// Hardware-ID und das Byte-Layout feststehen.</summary>
public sealed class PreyonLongClawConfig
{
    public bool Enabled { get; set; }
    public int VendorIdOverride { get; set; }
    public int ProductIdOverride { get; set; }
    public int MaxFps { get; set; } = 20;
}

public enum CoolingFanMode
{
    /// <summary>Feste Ansteuerung (<see cref="FanProfileConfig.ManualPercent"/>), unabhängig von der Temperatur.</summary>
    Manual,
    /// <summary>Eigene Kurve (<see cref="FanProfileConfig.Curve"/>).</summary>
    Curve,
    /// <summary>Durch die Smart-Kalibrierung erzeugt, auf niedrige Temperatur optimiert (dreht früher hoch).</summary>
    SmartEfficient,
    /// <summary>Durch die Smart-Kalibrierung erzeugt, auf Lautstärke optimiert (bleibt länger auf dem Minimum).</summary>
    SmartQuiet,
    /// <summary>Durch die Smart-Kalibrierung erzeugt, auf Gaming optimiert (niedrigere Decke, Radiator-Lüfter
    /// fahren früher hoch als reine Gehäuselüfter).</summary>
    SmartGaming
}

public sealed class FanCurvePointConfig
{
    public double TempC { get; set; }
    public int Percent { get; set; }
}

/// <summary>Einstellungen für einen erkannten Lüfter (<see cref="Cooling.FanInfo.Id"/>).</summary>
public sealed class FanProfileConfig
{
    public required string FanId { get; set; }
    public string DisplayName { get; set; } = "";

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public CoolingFanMode Mode { get; set; } = CoolingFanMode.Curve;

    /// <summary>Physische Rolle (Ausblasend/Einblasend/Radiator/CPU), vom Nutzer im Zuordnungs-Dialog vor der
    /// Smart-Kalibrierung vergeben. Bestimmt die Testreihenfolge in <see cref="Cooling.FanCalibrator"/>.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public Cooling.FanRole Role { get; set; } = Cooling.FanRole.Unknown;

    public int ManualPercent { get; set; } = 60;

    /// <summary>Kurve für <see cref="CoolingFanMode.Curve"/> und die Smart-Profile — Standard entspricht
    /// dem Grundprofil für Lüfter ohne Drehzahlsignal: bis 40 °C 50 %, linear bis 70 °C auf 100 %.</summary>
    public List<FanCurvePointConfig> Curve { get; set; } = new()
    {
        new FanCurvePointConfig { TempC = 0, Percent = 50 },
        new FanCurvePointConfig { TempC = 40, Percent = 50 },
        new FanCurvePointConfig { TempC = 70, Percent = 100 },
        new FanCurvePointConfig { TempC = 100, Percent = 100 },
    };

    /// <summary>Sensor-ID aus dem <c>SensorHub</c> (z. B. <c>lhm/temp/cpu</c>, <c>aida/TCPU</c>), die die Kurve
    /// steuert. Leer = automatisch die erste gefundene CPU-Temperatur.</summary>
    public string TempSensorId { get; set; } = "";

    /// <summary>Nur für Radiator-/Pumpen-Lüfter bei entkoppelter Wasserkühlungsregelung
    /// (<see cref="CoolingConfig.RadiatorDecoupled"/>): Stützpunkte CPU-Leistungsaufnahme in Watt → Prozent,
    /// ausgewertet über <see cref="Cooling.FanCurve.Evaluate"/> genau wie die temperaturbasierte <see cref="Curve"/>
    /// — der Feldname <c>TempC</c> im Stützpunkt ist dabei als Watt zu lesen.</summary>
    public List<FanCurvePointConfig> PowerCurve { get; set; } = Cooling.FanCurve.DefaultPower();

    /// <summary>Niedrigste Ansteuerung in %, bei der der Lüfter laut Kalibrierung ein Drehzahlsignal liefert.
    /// <c>null</c> = nicht kalibriert.</summary>
    public int? MeasuredMinPercent { get; set; }

    /// <summary>false = der Lüfter hat beim Kalibrieren bis 100 % kein Drehzahlsignal geliefert (z. B. ein
    /// reiner Pumpen-/Lichtausgang ohne Tacho). Bleibt dann auf dem Grundprofil, keine Smart-Kalibrierung.</summary>
    public bool HasRpmSignal { get; set; } = true;

    public bool Calibrated { get; set; }
    public DateTime? LastCalibrationUtc { get; set; }
}

/// <summary>Art der CPU-Kühlung — vom Nutzer im Zuordnungs-Dialog vor der Smart-Kalibrierung angegeben
/// (<c>FanRoleAssignmentWindow</c>). Steuert, ob Radiator-Lüfter/Pumpe während der Kalibrierung fest gehalten
/// und danach über eine eigene, CPU-temperaturbasierte Kurve geregelt werden (siehe <see cref="Cooling.FanCalibrator"/>).</summary>
public enum CpuCoolingType
{
    Air,
    Water
}

/// <summary>Automatische Lüftersteuerung über erkannte PWM-Kanäle (LibreHardwareMonitor, braucht Adminrechte).</summary>
public sealed class CoolingConfig
{
    public bool Enabled { get; set; }

    /// <summary>Wie oft Temperatur geprüft und ggf. nachgeregelt wird.</summary>
    public int IntervalMs { get; set; } = 1000;

    public List<FanProfileConfig> Fans { get; set; } = new();

    /// <summary>Luft- oder Wasserkühlung für die CPU — Standard Luftkühlung.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public CpuCoolingType CpuCoolingType { get; set; } = CpuCoolingType.Air;

    /// <summary>Welcher erkannte Lüfterkanal (<see cref="Cooling.FanInfo.Id"/>) die Pumpe einer Wasserkühlung
    /// ist. <c>null</c> = keine/unbekannt (nur relevant bei <see cref="CpuCoolingType.Water"/>).</summary>
    public string? PumpFanId { get; set; }

    /// <summary>Nur bei <see cref="CpuCoolingType.Water"/>: Radiator-Lüfter und Pumpe folgen nicht der
    /// Temperaturkurve wie die übrigen Gehäuselüfter, sondern einer eigenen, auf die CPU-Leistungsaufnahme
    /// bezogenen Kurve (<see cref="FanProfileConfig.PowerCurve"/>) — reagiert schneller, weil die Leistung
    /// schon ansteigt, bevor sich die Wärme überhaupt im Wasser/Gehäuse bemerkbar macht.</summary>
    public bool RadiatorDecoupled { get; set; }
}

public sealed class AppConfig
{
    public OpenRgbConfig OpenRgb { get; set; } = new();
    public List<WledInstanceConfig> WledInstances { get; set; } = new();

    /// <summary>WLED-Effektbilder per UDP-Echtzeit (DRGB/DNRGB) statt per JSON-API senden.</summary>
    public bool WledUseUdpRealtime { get; set; } = true;
    public HomeAssistantConfig HomeAssistant { get; set; } = new();
    public LocalApiConfig LocalApi { get; set; } = new();
    public RazerChromaConfig RazerChroma { get; set; } = new();
    public MsiMysticLightConfig MsiMysticLight { get; set; } = new();
    public RedragonConfig Redragon { get; set; } = new();
    public NollieConfig Nollie { get; set; } = new();
    public ArcticConfig Arctic { get; set; } = new();
    public AmdWraithPrismConfig AmdWraithPrism { get; set; } = new();
    public MsiMonitorConfig MsiMonitor { get; set; } = new();
    public ThinkPadBacklightConfig ThinkPadBacklight { get; set; } = new();
    public AsusLegacyUsbConfig AsusLegacyUsb { get; set; } = new();
    public AsusAuraCoreConfig AsusAuraCore { get; set; } = new();
    public AsusAuraUsbConfig AsusAuraUsb { get; set; } = new();
    public MsiMotherboardConfig MsiMotherboard { get; set; } = new();
    public AsRockPolychromeConfig AsRockPolychrome { get; set; } = new();
    public AsRockSmbusConfig AsRockSmbus { get; set; } = new();
    public FanBusConfig FanBus { get; set; } = new();
    public EneDramConfig EneDram { get; set; } = new();
    public ZuoyaX51Config ZuoyaX51 { get; set; } = new();
    public PreyonLongClawConfig PreyonLongClaw { get; set; } = new();
    public ScreenSyncConfig ScreenSync { get; set; } = new();
    public SensorPanelConfig SensorPanel { get; set; } = new();
    public CoolingConfig Cooling { get; set; } = new();
    public bool CheckForUpdatesOnStartup { get; set; } = true;

    /// <summary>Beim Anmelden an Windows minimiert (im Tray) starten. Standard an — fehlt in Dateien bis
    /// 0.3.6, dann gilt ebenfalls an.</summary>
    public bool StartWithWindows { get; set; } = true;

    /// <summary>Stand der Konfigurationsdatei für einmalige Umstellungen beim Laden. Fehlt in Dateien bis
    /// 0.3.5 (= 0); neue Konfigurationen und gespeicherte Dateien tragen <see cref="CurrentConfigVersion"/>.</summary>
    public int ConfigVersion { get; set; }
    public const int CurrentConfigVersion = 3;

    /// <summary>Nur zur Laufzeit: Provider-IDs, die beim Umstellen auf Version 3 abgeschaltet wurden, weil
    /// sie bis dahin nur durch den alten Standard „an“ waren. Die App prüft beim nächsten Start einmal, ob
    /// dazu wirklich Geräte da sind, und schaltet nur diese wieder ein.</summary>
    [JsonIgnore]
    public List<string> RecheckProviderIds { get; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AetherRGB", "config.json");

    public static AppConfig LoadOrCreateDefault(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                var loaded = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                if (loaded is not null)
                {
                    if (loaded.MsiMysticLight.Enabled == true && loaded.MsiMysticLight.Backend == MsiBackend.Ask)
                        loaded.MsiMysticLight.Backend = MsiBackend.DirectHid;
                    loaded.MsiMysticLight.Enabled = null;
                    // 0.3.6: MSI-Standard von 15 auf 10 Updates/s. Nur den alten Standardwert umstellen,
                    // einen bewusst anders gewählten Wert behalten.
                    if (loaded.ConfigVersion < 1 && loaded.MsiMysticLight.SdkMaxUpdatesPerSecond == 15)
                        loaded.MsiMysticLight.SdkMaxUpdatesPerSecond = 10;
                    // 0.3.12: Bildschirm-Sync-Standard von 30 auf 15 Bilder/s (CPU sparen). Nur den alten Standardwert umstellen.
                    if (loaded.ConfigVersion < 2 && loaded.ScreenSync.MaxFps == 30)
                        loaded.ScreenSync.MaxFps = 15;
                    loaded.ScreenSync.SaturationPercent = Math.Clamp(loaded.ScreenSync.SaturationPercent,
                        ScreenSyncConfig.MinSaturationPercent, ScreenSyncConfig.MaxSaturationPercent);
                    // 0.3.42: Geräteklassen sind nicht mehr pauschal an, sondern nur, wenn „Geräte suchen“ etwas
                    // gefunden hat. Bisher eingeschaltete vorerst aus — der nächste Start prüft sie einmal.
                    if (loaded.ConfigVersion < 3)
                        loaded.MigrateToDetectedProviders();
                    loaded.ConfigVersion = CurrentConfigVersion;
                    return loaded;
                }
            }
        }
        catch
        {
            // Defekte/unlesbare Konfiguration -> auf Default zurückfallen, nicht die App zum Absturz bringen.
            // Die "Reparieren"-Funktion (RepairService) überschreibt die Datei danach mit einer gültigen Version.
        }
        return new AppConfig { ConfigVersion = CurrentConfigVersion };
    }

    private void MigrateToDetectedProviders()
    {
        if (MsiMysticLight.Backend == MsiBackend.Ask) MsiMysticLight.Backend = MsiBackend.Off;
        void Recheck(string providerId, bool enabled, Action disable)
        {
            if (!enabled) return;
            disable();
            RecheckProviderIds.Add(providerId);
        }
        Recheck("openrgb", OpenRgb.Enabled, () => OpenRgb.Enabled = false);
        Recheck("nollie", Nollie.Enabled, () => Nollie.Enabled = false);
        Recheck("asrock-polychrome", AsRockPolychrome.Enabled, () => AsRockPolychrome.Enabled = false);
        Recheck("arctic", Arctic.Enabled, () => Arctic.Enabled = false);
        Recheck("amdwraithprism", AmdWraithPrism.Enabled, () => AmdWraithPrism.Enabled = false);
        Recheck("msimonitor", MsiMonitor.Enabled, () => MsiMonitor.Enabled = false);
        Recheck("asuslegacyusb", AsusLegacyUsb.Enabled, () => AsusLegacyUsb.Enabled = false);
        Recheck("asusauracore", AsusAuraCore.Enabled, () => AsusAuraCore.Enabled = false);
        Recheck("asusauraUsb", AsusAuraUsb.Enabled, () => AsusAuraUsb.Enabled = false);
        Recheck("msimotherboard", MsiMotherboard.Enabled, () => MsiMotherboard.Enabled = false);
    }

    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }
}
