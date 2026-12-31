using AetherRGB.App;
using AetherRGB.Core.Cooling;
using AetherRGB.Core.Diagnostics;
using AetherRGB.Core.Sensors;
using LibreHardwareMonitor.Hardware;

namespace AetherRGB.App.Cooling;

/// <summary>Erkennt und steuert Lüfter über die Super-I/O-Chips des Mainboards (und AIO-/Lüfter-Controller)
/// mit <c>LibreHardwareMonitorLib</c> — dieselbe, geprüfte Bibliothek, die auch FanControl und
/// OpenHardwareMonitor benutzen. Braucht Adminrechte (lädt den WinRing0-Treiber). Liefert außerdem
/// CPU-/Mainboard-Temperaturen als <see cref="ISensorSource"/> für den <c>SensorHub</c> — damit funktioniert
/// die Temperaturkurve auch ohne AIDA64.</summary>
public sealed class LibreHardwareMonitorFanSource : IFanControlSource, ISensorSource
{
    private const string IdPrefix = "lhm/";

    private readonly object _lock = new();
    // IsGpuEnabled = true, damit auch GPU-Hardware (inkl. etwaiger SensorType.Control-Kanal für den
    // Grafikkartenlüfter) überhaupt erkannt wird — Detect()/Poll() unten iterieren bereits generisch über
    // AllHardware() und brauchen dafür keine Änderung. Viele, vor allem NVIDIA-GPUs, lassen Software-
    // Lüftersteuerung treiberseitig gar nicht zu — in dem Fall liefert Detect() für die GPU einfach keinen
    // Control-Sensor, Temperatur-/Fan-Sensoren (RPM) funktionieren trotzdem meist weiter. Das ist kein Fehler.
    private readonly Computer _computer = new()
    {
        IsMotherboardEnabled = true,
        IsControllerEnabled = true,
        IsCpuEnabled = true,
        IsGpuEnabled = true,
    };
    private readonly UpdateVisitor _visitor = new();
    private readonly HashSet<string> _touchedFanIds = new();
    private bool _opened;
    private string _status = "noch nicht verbunden";

    public string Name => "LibreHardwareMonitor";
    public string Status { get { lock (_lock) return _status; } }
    public bool IsAvailable { get { lock (_lock) return _opened; } }

    public LibreHardwareMonitorFanSource()
    {
        lock (_lock)
        {
            try
            {
                _computer.Open();
                _opened = true;
                _status = "verbunden";
            }
            catch (Exception ex)
            {
                _status = "nicht verbunden — " + ExceptionText.Describe(ex) +
                           (ChromaBridgeInstaller.IsElevated() ? "" : " (keine Administratorrechte)");
            }
        }
    }

    /// <summary>Für die Fehlersuche, wenn keine (oder zu wenige) Lüfter gefunden werden: welche Hardware
    /// LibreHardwareMonitor überhaupt sieht, und wie viele Sensoren welchen Typs jede Teil-Hardware meldet.
    /// So lässt sich unterscheiden, ob der Super-I/O-Chip des Mainboards gar nicht erkannt wurde (0 Hardware-
    /// Einträge) oder erkannt wurde, aber laut seiner Konfiguration keine ansteuerbaren Kanäle hat
    /// (<c>Control</c>-Anzahl 0 trotz vorhandener <c>Fan</c>-Sensoren — bei unbekannten Mainboard-Modellen
    /// nutzt LibreHardwareMonitor sonst einen Fallback, der generische "Fan #n"-Ansteuerungen anlegt, siehe
    /// <c>SuperIOHardware.GetNuvotonConfigurationD</c>).</summary>
    public string DescribeHardware()
    {
        lock (_lock)
        {
            if (!_opened) return "nicht verbunden — " + _status;
            try { _computer.Accept(_visitor); }
            catch (Exception ex) { return "Abfrage fehlgeschlagen — " + ExceptionText.Describe(ex); }

            var lines = new List<string>();
            var top = _computer.Hardware.ToList();
            if (top.Count == 0) lines.Add("Keine Hardware gefunden (Motherboard-/Controller-/CPU-Erkennung lieferte nichts).");
            foreach (var hw in AllHardware(top))
            {
                int Count(SensorType t) => hw.Sensors.Count(s => s.SensorType == t);
                lines.Add($"{hw.HardwareType} '{hw.Name}': " +
                          $"Temp={Count(SensorType.Temperature)}, Fan={Count(SensorType.Fan)}, " +
                          $"Control={Count(SensorType.Control)}, Spannung={Count(SensorType.Voltage)}");
            }
            return string.Join(" | ", lines);
        }
    }

    // ===================== IFanControlSource =====================

    public IReadOnlyList<FanInfo> Detect()
    {
        lock (_lock)
        {
            if (!_opened) return Array.Empty<FanInfo>();
            try { _computer.Accept(_visitor); }
            catch (Exception ex)
            {
                _status = "Abfrage fehlgeschlagen — " + ExceptionText.Describe(ex);
                return Array.Empty<FanInfo>();
            }

            var result = new List<FanInfo>();
            foreach (var hw in AllHardware(_computer.Hardware))
            {
                foreach (var sensor in hw.Sensors)
                {
                    if (sensor.SensorType != SensorType.Control || sensor.Control is null) continue;
                    var rpmSensor = hw.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Fan && s.Index == sensor.Index);
                    string id = IdPrefix + sensor.Identifier;
                    string name = rpmSensor?.Name ?? sensor.Name ?? $"Lüfter {sensor.Index + 1}";
                    if (!string.Equals(hw.Name, name, StringComparison.OrdinalIgnoreCase)) name = $"{hw.Name} — {name}";
                    result.Add(new FanInfo(id, name, true, rpmSensor?.Value, (int?)sensor.Value));
                }
            }
            _status = $"verbunden, {result.Count} Lüfter";
            return result;
        }
    }

    public void SetPercent(string fanId, int percent)
    {
        lock (_lock)
        {
            if (FindControl(fanId) is not { } control) return;
            float clamped = Math.Clamp(percent, control.MinSoftwareValue, control.MaxSoftwareValue);
            control.SetSoftware(clamped);
            _touchedFanIds.Add(fanId);
        }
    }

    public void ReleaseControl(string fanId)
    {
        lock (_lock)
        {
            FindControl(fanId)?.SetDefault();
            _touchedFanIds.Remove(fanId);
        }
    }

    private IControl? FindControl(string fanId)
    {
        if (!_opened) return null;
        foreach (var hw in AllHardware(_computer.Hardware))
            foreach (var sensor in hw.Sensors)
                if (sensor.SensorType == SensorType.Control && sensor.Control is { } c && IdPrefix + sensor.Identifier == fanId)
                    return c;
        return null;
    }

    // ===================== ISensorSource (CPU-/Mainboard-Temperaturen für den SensorHub) =====================

    public IReadOnlyList<SensorReading> Poll()
    {
        lock (_lock)
        {
            if (!_opened) return Array.Empty<SensorReading>();
            _computer.Accept(_visitor);
            var result = new List<SensorReading>();
            var rpmValues = new List<double>();
            var pctValues = new List<double>();
            foreach (var hw in AllHardware(_computer.Hardware))
            {
                foreach (var sensor in hw.Sensors)
                {
                    if (sensor.SensorType == SensorType.Temperature && sensor.Value is { } vTemp && float.IsFinite(vTemp))
                    {
                        string id = IdPrefix + "temp/" + sensor.Identifier;
                        string name = hw.HardwareType == HardwareType.Cpu ? $"CPU — {sensor.Name}" : $"{hw.Name} — {sensor.Name}";
                        result.Add(new SensorReading(id, name, SensorGroups.Temperature, "°C", vTemp));
                    }
                    else if (sensor.SensorType == SensorType.Fan && sensor.Value is { } vFan && float.IsFinite(vFan))
                    {
                        // Drehzahl (RPM) — unabhängig davon, ob der Kanal auch per SensorType.Control steuerbar ist,
                        // damit auch reine Tacho-Kanäle (z. B. ein per BIOS geregelter Lüfter) im Sensor-Panel auftauchen.
                        string name = hw.Name == sensor.Name ? sensor.Name : $"{hw.Name} — {sensor.Name}";
                        result.Add(new SensorReading(IdPrefix + "fan/" + sensor.Identifier, name, SensorGroups.Fan, "RPM", vFan));
                        if (vFan > 0) rpmValues.Add(vFan);
                    }
                    else if (sensor.SensorType == SensorType.Power && sensor.Value is { } vPwr && float.IsFinite(vPwr))
                    {
                        // CPU-Paketleistung — Grundlage für die entkoppelte Radiator-/Pumpenkurve
                        // (CoolingConfig.RadiatorDecoupled), die auf die Leistungsaufnahme statt auf die
                        // (nachlaufende) Temperatur reagiert.
                        string name = hw.Name == sensor.Name ? sensor.Name : $"{hw.Name} — {sensor.Name}";
                        result.Add(new SensorReading(IdPrefix + "power/" + sensor.Identifier, name, SensorGroups.Power, "W", vPwr));
                    }
                    else if (sensor.SensorType == SensorType.Control && sensor.Value is { } vCtrl && float.IsFinite(vCtrl))
                    {
                        // Ansteuerung in % — der Control-Sensor-Wert ist bereits in Prozent (siehe Detect()).
                        string name = hw.Name == sensor.Name ? sensor.Name : $"{hw.Name} — {sensor.Name}";
                        result.Add(new SensorReading(IdPrefix + "fanpct/" + sensor.Identifier, name + " (%)", SensorGroups.Fan, "%", vCtrl));
                        // Für den Durchschnitt nur Kanäle zählen, deren zugehöriger Tacho (gleicher Index) gerade
                        // tatsächlich dreht — ansonsten würde ein angesteuerter, aber (noch) stehender Lüfter den
                        // Ansteuerungs-Durchschnitt verfälschen, obwohl "Ø Drehzahl" ihn konsequent ausschließt.
                        var rpmSensor = hw.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Fan && s.Index == sensor.Index);
                        if (rpmSensor?.Value is { } pairedRpm && pairedRpm > 0)
                            pctValues.Add(vCtrl);
                    }
                }
            }
            if (rpmValues.Count > 0)
                result.Add(new SensorReading(IdPrefix + "fan/avg", "Lüfter Ø Drehzahl", SensorGroups.Fan, "RPM", rpmValues.Average()));
            if (pctValues.Count > 0)
                result.Add(new SensorReading(IdPrefix + "fanpct/avg", "Lüfter Ø Ansteuerung", SensorGroups.Fan, "%", pctValues.Average()));
            return result;
        }
    }

    private static IEnumerable<IHardware> AllHardware(IEnumerable<IHardware> top)
    {
        foreach (var hw in top)
        {
            yield return hw;
            foreach (var sub in AllHardware(hw.SubHardware)) yield return sub;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (!_opened) return;
            foreach (var fanId in _touchedFanIds)
                try { FindControl(fanId)?.SetDefault(); } catch { /* beim Beenden egal */ }
            try { _computer.Close(); } catch { /* beim Beenden egal */ }
            _opened = false;
        }
    }

    private sealed class UpdateVisitor : IVisitor
    {
        public void VisitComputer(IComputer computer) => computer.Traverse(this);
        public void VisitHardware(IHardware hardware) { hardware.Update(); hardware.Traverse(this); }
        public void VisitSensor(ISensor sensor) { }
        public void VisitParameter(IParameter parameter) { }
    }
}
