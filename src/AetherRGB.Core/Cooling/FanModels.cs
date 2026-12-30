namespace AetherRGB.Core.Cooling;

/// <summary>Ein erkannter Lüfter (PWM-Kanal am Mainboard/der Grafikkarte). <see cref="Id"/> ist stabil über
/// Neustarts und wird in <see cref="Config.FanProfileConfig"/> gespeichert.</summary>
public sealed record FanInfo(string Id, string Name, bool Controllable, double? Rpm, int? Percent);

/// <summary>Physische Rolle eines Lüfters, vom Nutzer im Zuordnungs-Dialog vergeben (oder automatisch für den
/// CPU-Lüfter erkannt). Steuert Reihenfolge und Gewichtung bei der Smart-Kalibrierung, siehe
/// <see cref="FanCalibrator"/>.</summary>
public enum FanRole
{
    /// <summary>Rolle noch nicht zugewiesen bzw. "Übrige".</summary>
    Unknown,
    /// <summary>Führt Frischluft ins Gehäuse.</summary>
    Intake,
    /// <summary>Befördert warme Luft aus dem Gehäuse.</summary>
    Exhaust,
    /// <summary>Lüfter an einem Radiator (AIO/Custom-Loop).</summary>
    Radiator,
    /// <summary>Automatisch erkannter CPU-Lüfter — bleibt während der Kalibrierung immer auf einem sicheren Minimum.</summary>
    Cpu,
    /// <summary>Pumpe einer Wasserkühlung (AIO/Custom-Loop). Bleibt während der Kalibrierung auf einem festen
    /// Mindestwert, siehe <see cref="FanCalibrator"/>. Am Ende angehängt, damit die JSON-Serialisierung
    /// (namensbasiert über <c>JsonStringEnumConverter</c>) bestehender Konfigurationen nicht verschoben wird.</summary>
    Pump,
    /// <summary>Kein Lüfter angeschlossen bzw. Header bewusst ungenutzt — wird in der gesamten Kalibrierung
    /// komplett übersprungen (nicht getestet, nicht angesteuert).</summary>
    Unused
}

/// <summary>Zugriff auf die Lüfter-PWM-Kanäle der Hardware. Implementiert in <c>AetherRGB.App</c> (braucht
/// Windows/Adminrechte, siehe <c>LibreHardwareMonitorFanSource</c>) — Core bleibt plattformneutral.</summary>
public interface IFanControlSource : IDisposable
{
    /// <summary>Kurzname, z. B. "LibreHardwareMonitor".</summary>
    string Name { get; }

    /// <summary>Zustand für Einstellungen und Fenster, z. B. "verbunden, 3 Lüfter" oder "keine Adminrechte".</summary>
    string Status { get; }

    bool IsAvailable { get; }

    /// <summary>Aktuelle Lüfterliste mit Live-Drehzahl/-Ansteuerung neu einlesen.</summary>
    IReadOnlyList<FanInfo> Detect();

    /// <summary>Ansteuerung in Prozent (0–100) setzen (Software-Modus).</summary>
    void SetPercent(string fanId, int percent);

    /// <summary>Steuerung an die Firmware zurückgeben (automatisch, wie vor AetherRGB).</summary>
    void ReleaseControl(string fanId);
}
