using AetherRGB.App.Cooling;
using AetherRGB.Core.Config;
using AetherRGB.Core.Cooling;
using AetherRGB.Core.Diagnostics;
using AetherRGB.Core.Sensors;

namespace AetherRGB.App;

/// <summary>Verbindet die Lüftererkennung (LibreHardwareMonitor), die Temperaturregelung
/// (<see cref="CoolingController"/>) und das Kühlung-Fenster. Spiegelt den Aufbau von
/// <c>SensorPanelService</c>.</summary>
public sealed class CoolingService : IDisposable
{
    private readonly Func<CoolingConfig> _config;
    private readonly SensorHub _hub = SensorHub.Shared;
    private LibreHardwareMonitorFanSource? _source;
    private CoolingController? _controller;
    private CoolingWindow? _window;

    public event Action<string, LogLevel>? LogMessage;

    public CoolingService(Func<CoolingConfig> config)
    {
        _config = config;
    }

    /// <summary>Baut die eigentliche Verbindung zu LibreHardwareMonitor auf und schreibt die Start-
    /// Diagnose ins Log — bewusst getrennt vom Konstruktor. Säße das hier im Konstruktor, würde
    /// <see cref="LogMessage"/> schon feuern, bevor der Aufrufer (<c>MainWindow.InitializeCooling</c>)
    /// Zeit hatte, sich darauf anzumelden — genau das ist bisher passiert, deshalb fehlten die "0 Lüfter
    /// erkannt"-Diagnosezeilen (und sogar "mit LibreHardwareMonitor verbunden") immer im Log, egal was
    /// tatsächlich gefunden wurde. <c>Initialize()</c> muss also erst NACH dem Abonnieren von
    /// <see cref="LogMessage"/> aufgerufen werden.</summary>
    public void Initialize()
    {
        try
        {
            _source = new LibreHardwareMonitorFanSource();
            _hub.AddSource(_source);
            _controller = new CoolingController(_source, _hub, _config);
            _controller.Log += (level, msg) => Log(msg, level);
            _controller.Start();
            Log(_source.IsAvailable
                ? "Kühlung: mit LibreHardwareMonitor verbunden."
                : "Kühlung: " + _source.Status, _source.IsAvailable ? LogLevel.Debug : LogLevel.Warning);

            // Bei 0 erkannten Lüftern trotz erfolgreicher Verbindung (z. B. ASRock-Mainboards, deren
            // genaues Modell LibreHardwareMonitor nicht in seiner Zuordnungstabelle hat) steht sonst nur
            // "0 Lüfter" im Log, ohne jeden Hinweis, woran es liegt. Diese Zeile zeigt, welche Hardware
            // LibreHardwareMonitor überhaupt sieht und wie viele Sensoren je Typ jede Teil-Hardware meldet —
            // damit lässt sich unterscheiden, ob der Super-I/O-Chip gar nicht erkannt wurde oder erkannt
            // wurde, aber laut Konfiguration keine ansteuerbaren Kanäle hat.
            if (_source.IsAvailable && _source.Detect().Count == 0)
                Log("Kühlung: 0 Lüfter erkannt. Gefundene Hardware: " + _source.DescribeHardware(), LogLevel.Warning);
        }
        catch (Exception ex)
        {
            Log("Kühlung konnte nicht gestartet werden: " + ExceptionText.Describe(ex), LogLevel.Error);
        }
    }

    public bool IsAvailable => _source?.IsAvailable ?? false;
    public string Status => _source?.Status ?? "nicht verfügbar";

    /// <summary>Für den Lüfter-Dialog: Lüfter neu einlesen.</summary>
    public IReadOnlyList<FanInfo> Detect() => _source?.Detect() ?? Array.Empty<FanInfo>();

    public void SetPercent(string fanId, int percent) => _source?.SetPercent(fanId, percent);

    /// <summary>Hält die automatische Kurven-Nachregelung an, solange ein Aufrufer (Kalibrierung, Identifizieren-
    /// Dialog) Lüfter selbst auf feste Werte setzt — sonst schiebt der Hintergrund-Thread (<see cref="CoolingController"/>)
    /// jeden manuell gesetzten Wert binnen des nächsten Takts wieder in Richtung Kurve zurück, bevor er überhaupt
    /// sichtbar/hörbar wird. Rückgabewert freigeben (<c>Dispose()</c> bzw. <c>using</c>), sobald die manuelle
    /// Steuerung beendet ist, damit die normale Regelung wieder übernimmt.</summary>
    public IDisposable SuspendRegulation()
    {
        _controller?.Suspend();
        return new Unsuspender(_controller);
    }

    private sealed class Unsuspender(CoolingController? controller) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            controller?.Resume();
        }
    }

    public async Task<FanCalibrationResult> CalibrateAsync(IProgress<CalibrationProgress>? progress, CancellationToken ct)
    {
        if (_source is null) throw new InvalidOperationException("Kühlung ist nicht verbunden.");
        using var _ = SuspendRegulation();
        var cfg = _config();
        var calibrator = new FanCalibrator(_source, ReadCpuTemp, ReadBoardTemp);
        return await calibrator.RunAsync(cfg.Fans, cfg.CpuCoolingType, cfg.PumpFanId, progress, ct);
    }

    /// <summary>Eigenständige, einfachere Kalibrierung für einen einzelnen GPU-Lüfter (siehe
    /// <see cref="GpuFanCalibrator"/>) — anders als <see cref="CalibrateAsync"/> keine Rollenzuordnung, keine
    /// Board-Temperatur, sondern direkt gegen die GPU-Temperatur. Liefert das fertige Profil inkl.
    /// <see cref="FanProfileConfig.TempSensorId"/>, gesetzt auf die tatsächlich verwendete Sensor-Id aus dem
    /// <c>SensorHub</c> — nur dieser Aufrufer kennt sie, <see cref="GpuFanCalibrator"/> selbst bleibt
    /// Hub-unabhängig (bekommt nur eine Lese-Funktion).</summary>
    public async Task<FanProfileConfig> CalibrateGpuFanAsync(string fanId, IProgress<GpuCalibrationProgress>? progress, CancellationToken ct)
    {
        if (_source is null) throw new InvalidOperationException("Kühlung ist nicht verbunden.");
        using var _ = SuspendRegulation();

        var gpuSensor = _hub.Snapshot.Values.FirstOrDefault(v =>
            v.IsNumeric && v.Group == SensorGroups.Temperature && v.Name.Contains("GPU", StringComparison.OrdinalIgnoreCase));
        if (gpuSensor is null)
            throw new InvalidOperationException("Keine GPU-Temperatur gefunden — GPU-Lüfterkurve kann nicht erstellt werden.");
        string sensorId = gpuSensor.Id;
        double ReadGpuTemp() => (_hub.Get(sensorId) is { IsNumeric: true } r) ? r.Value!.Value : gpuSensor.Value!.Value;

        var calibrator = new GpuFanCalibrator(_source, ReadGpuTemp);
        var result = await calibrator.RunAsync(fanId, progress, ct);

        var profile = new FanProfileConfig
        {
            FanId = fanId,
            Mode = CoolingFanMode.Curve,
            Curve = result.Curve,
            TempSensorId = sensorId,
            Calibrated = true,
            LastCalibrationUtc = DateTime.UtcNow,
            MeasuredMinPercent = result.MeasuredMinPercent,
            HasRpmSignal = result.HasRpmSignal,
        };

        // Lüfter wieder auf seine Kurve bei der aktuellen GPU-Temperatur bringen (statt auf dem Test-Niveau).
        try { _source.SetPercent(fanId, FanCurve.Evaluate(profile.Curve, ReadGpuTemp())); }
        catch { /* im nächsten regulären Takt erneut versucht */ }

        return profile;
    }

    private double ReadCpuTemp()
    {
        var r = _hub.Snapshot.Values.FirstOrDefault(v =>
            v.IsNumeric && v.Group == SensorGroups.Temperature && v.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase));
        return r?.Value ?? throw new InvalidOperationException("Keine CPU-Temperatur gefunden.");
    }

    /// <summary>Temperatur, an der die Kalibrierung den Effekt der Lüfter misst — bewusst NICHT die CPU-Temperatur
    /// als Rückfalllösung, weil der CPU-Lüfter während der gesamten Kalibrierung weiterläuft und CPU-Last sich
    /// kaum durch Gehäuse-/Radiatorlüfter beeinflussen lässt. Reihenfolge: eigener Board-/Gehäusesensor, sonst
    /// Chipsatz/VRM (die auch von Gehäuseluftstrom abhängen), sonst GPU (reagiert ebenfalls auf Gehäuseluftstrom,
    /// hat aber keinen eigenen, von der Kalibrierung mitgeregelten Lüfter), erst zuletzt die CPU-Temperatur.</summary>
    private double ReadBoardTemp()
    {
        var all = _hub.Snapshot.Values.Where(v => v.IsNumeric && v.Group == SensorGroups.Temperature).ToList();
        var board = all.FirstOrDefault(v =>
            v.Name.Contains("Mainboard", StringComparison.OrdinalIgnoreCase) ||
            v.Name.Contains("Motherboard", StringComparison.OrdinalIgnoreCase) ||
            v.Name.Contains("System", StringComparison.OrdinalIgnoreCase));
        if (board is not null) return board.Value!.Value;

        var chipset = all.FirstOrDefault(v =>
            v.Name.Contains("Chipset", StringComparison.OrdinalIgnoreCase) ||
            v.Name.Contains("PCH", StringComparison.OrdinalIgnoreCase) ||
            v.Name.Contains("VRM", StringComparison.OrdinalIgnoreCase));
        if (chipset is not null) return chipset.Value!.Value;

        var gpu = all.FirstOrDefault(v => v.Group == SensorGroups.Temperature && v.Name.Contains("GPU", StringComparison.OrdinalIgnoreCase));
        if (gpu is not null) return gpu.Value!.Value;

        return ReadCpuTemp();
    }

    /// <summary>Name des Sensors, den <see cref="ReadBoardTemp"/> aktuell tatsächlich verwenden würde — fürs
    /// Log vor dem Kalibrierungsstart, damit sichtbar ist, falls mangels Board-/Chipsatz-/GPU-Sensor auf die
    /// unzuverlässige CPU-Temperatur zurückgefallen werden muss.</summary>
    public string DescribeBoardTempSource()
    {
        var all = _hub.Snapshot.Values.Where(v => v.IsNumeric && v.Group == SensorGroups.Temperature).ToList();
        var board = all.FirstOrDefault(v =>
            v.Name.Contains("Mainboard", StringComparison.OrdinalIgnoreCase) ||
            v.Name.Contains("Motherboard", StringComparison.OrdinalIgnoreCase) ||
            v.Name.Contains("System", StringComparison.OrdinalIgnoreCase));
        if (board is not null) return board.Name;
        var chipset = all.FirstOrDefault(v =>
            v.Name.Contains("Chipset", StringComparison.OrdinalIgnoreCase) ||
            v.Name.Contains("PCH", StringComparison.OrdinalIgnoreCase) ||
            v.Name.Contains("VRM", StringComparison.OrdinalIgnoreCase));
        if (chipset is not null) return chipset.Name;
        var gpu = all.FirstOrDefault(v => v.Name.Contains("GPU", StringComparison.OrdinalIgnoreCase));
        if (gpu is not null) return gpu.Name;
        return "CPU-Temperatur (kein Board-/Chipsatz-/GPU-Sensor gefunden — Ergebnis ist weniger zuverlässig)";
    }

    /// <summary>Nach dem Speichern der Einstellungen: Regler sofort neu takten lassen.</summary>
    public void Apply() => _controller?.Nudge();

    public void OpenWindow(System.Windows.Window? owner)
    {
        if (_window is not null)
        {
            if (_window.WindowState == System.Windows.WindowState.Minimized) _window.WindowState = System.Windows.WindowState.Normal;
            _window.Activate();
            return;
        }
        _window = new CoolingWindow(this, _config()) { Owner = owner };
        _window.LogMessage += Log;
        _window.SaveConfig += () => SaveConfig?.Invoke();
        _window.Closed += (_, _) => _window = null;
        _window.Show();
    }

    public Action? SaveConfig { get; set; }

    private void Log(string message, LogLevel level = LogLevel.Info) => LogMessage?.Invoke(message, level);

    public void Dispose()
    {
        _window?.Close();
        _controller?.Dispose();
        if (_source is not null) _hub.RemoveSource(_source);
    }
}
