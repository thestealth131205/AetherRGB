using AetherRGB.Core.Config;
using AetherRGB.Core.Diagnostics;
using AetherRGB.Core.Sensors;

namespace AetherRGB.Core.Cooling;

/// <summary>Regelt alle erkannten Lüfter anhand ihrer Kurve/Temperatur nach — eigener Thread, läuft nur,
/// solange <see cref="CoolingConfig.Enabled"/> an ist. Ändert die Ansteuerung sanft (höchstens 4 %/Takt) und
/// nicht öfter als nötig, damit der Controller nicht mit Befehlen überschüttet wird.</summary>
public sealed class CoolingController : IDisposable
{
    private const int MaxStepPercent = 4;
    private const int MinResendDiff = 2;

    /// <summary>Ab dieser GPU-Last (anhaltend <see cref="GpuBoostSustainedMs"/>) legen kurvenbasierte Lüfter
    /// zusätzlich <see cref="GpuBoostPercent"/> drauf — eine kurze Lastspitze reicht nicht, erst eine echte
    /// Dauerlast (z. B. Gaming-Session) soll die Kurve nach oben verschieben.</summary>
    private const double GpuBoostLoadThreshold = 65.0;
    private const int GpuBoostSustainedMs = 120_000;
    private const int GpuBoostPercent = 5;

    private readonly IFanControlSource _source;
    private readonly SensorHub _hub;
    private readonly Func<CoolingConfig> _config;
    private readonly Dictionary<string, double> _currentPercent = new();
    private readonly AutoResetEvent _wake = new(false);
    private Thread? _thread;
    private volatile bool _stop;
    private volatile int _suspendCount;
    private DateTime? _gpuHighLoadSinceUtc;
    private bool _gpuBoostLogged;

    public event Action<LogLevel, string>? Log;
    /// <summary>Nach jedem Takt (für die Oberfläche) — aktuelle Lüfter mit Drehzahl/Ansteuerung.</summary>
    public event Action? Updated;

    public IReadOnlyList<FanInfo> LastFans { get; private set; } = Array.Empty<FanInfo>();

    public CoolingController(IFanControlSource source, SensorHub hub, Func<CoolingConfig> config)
    {
        _source = source;
        _hub = hub;
        _config = config;
    }

    public void Start()
    {
        if (_thread is not null) return;
        _hub.Demand();
        _thread = new Thread(Run) { IsBackground = true, Name = "AetherRGB Kühlung", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public void Nudge() => _wake.Set();

    /// <summary>Hält die automatische Nachregelung an — während ein Dialog/die Kalibrierung Lüfter manuell
    /// auf einen bestimmten Wert setzt, darf der Hintergrund-Thread diesen Wert nicht gleich wieder in Richtung
    /// Kurve zurückschieben. Zählt Verschachtelungen (mehrere Aufrufer gleichzeitig), erst beim letzten
    /// <see cref="Resume"/> läuft die Regelung wieder an. <see cref="_currentPercent"/> wird beim Fortsetzen
    /// verworfen, damit der nächste Takt vom tatsächlich zuletzt gesetzten Wert aus sanft nachregelt, statt
    /// vom veralteten Stand vor der Unterbrechung.</summary>
    public void Suspend() => Interlocked.Increment(ref _suspendCount);

    public void Resume()
    {
        if (Interlocked.Decrement(ref _suspendCount) <= 0)
        {
            Interlocked.Exchange(ref _suspendCount, 0);
            lock (_currentPercent) _currentPercent.Clear();
            Nudge();
        }
    }

    private void Run()
    {
        while (!_stop)
        {
            var cfg = _config();
            if (!cfg.Enabled || _suspendCount > 0)
            {
                _wake.WaitOne(1000);
                continue;
            }
            _hub.Demand();
            try { Tick(cfg); }
            catch (Exception ex) { Log?.Invoke(LogLevel.Warning, "Kühlung: Takt fehlgeschlagen — " + ExceptionText.Describe(ex)); }
            _wake.WaitOne(Math.Clamp(cfg.IntervalMs, 250, 10_000));
        }
    }

    private void Tick(CoolingConfig cfg)
    {
        IReadOnlyList<FanInfo> fans;
        try { fans = _source.Detect(); }
        catch (Exception ex)
        {
            Log?.Invoke(LogLevel.Warning, "Kühlung: Lüfter konnten nicht abgefragt werden — " + ExceptionText.Describe(ex));
            return;
        }
        LastFans = fans;

        bool gpuBoost = IsGpuBoostActive();
        bool waterDecoupled = cfg.CpuCoolingType == CpuCoolingType.Water && cfg.RadiatorDecoupled;

        foreach (var fan in fans)
        {
            if (!fan.Controllable) continue;
            var profile = cfg.Fans.FirstOrDefault(f => f.FanId == fan.Id);
            if (profile is null) continue; // noch nie im Fenster gesehen -> unverändert lassen

            bool decoupled = waterDecoupled && profile.Mode != CoolingFanMode.Manual &&
                              (profile.Role == FanRole.Radiator || profile.Role == FanRole.Pump);

            int target;
            if (profile.Mode == CoolingFanMode.Manual)
                target = profile.ManualPercent;
            else if (decoupled)
                target = FanCurve.Evaluate(profile.PowerCurve, ReadCpuPower());
            else
                target = FanCurve.Evaluate(profile.Curve, ReadTemp(profile));

            // Der Leistungsbezug reagiert schon bevor die Wärme das Gehäuse/Wasser erreicht — ein zusätzlicher
            // Boost anhand der (nachlaufenden) GPU-Temperatur/-Last würde diesen Vorteil wieder zunichtemachen.
            if (gpuBoost && profile.Mode != CoolingFanMode.Manual && !decoupled)
                target = Math.Clamp(target + GpuBoostPercent, 0, 100);

            if (!_currentPercent.TryGetValue(fan.Id, out var current))
                current = fan.Percent ?? target;

            double diff = target - current;
            double step = Math.Clamp(diff, -MaxStepPercent, MaxStepPercent);
            double next = current + step;

            if (Math.Abs(next - current) >= MinResendDiff || Math.Abs(next - target) < 0.5)
            {
                try { _source.SetPercent(fan.Id, (int)Math.Round(next)); }
                catch (Exception ex) { Log?.Invoke(LogLevel.Warning, $"Kühlung: {fan.Name} konnte nicht gesetzt werden — " + ExceptionText.Describe(ex)); }
            }
            _currentPercent[fan.Id] = next;
        }
        Updated?.Invoke();
    }

    /// <summary>true, wenn die GPU-Last seit mindestens <see cref="GpuBoostSustainedMs"/> ununterbrochen über
    /// <see cref="GpuBoostLoadThreshold"/> liegt (keine Kern-/Engine-Last wie VRAM, nur die eigentliche GPU-Last).
    /// Ohne erkannte GPU-Last-Sensor bleibt der Boost aus.</summary>
    private bool IsGpuBoostActive()
    {
        var gpu = _hub.Snapshot.Values.FirstOrDefault(v =>
            v.IsNumeric && v.Group == SensorGroups.Gpu &&
            v.Id.EndsWith("/load", StringComparison.OrdinalIgnoreCase) &&
            !v.Id.Contains("vram", StringComparison.OrdinalIgnoreCase));

        if (gpu is null || gpu.Value!.Value < GpuBoostLoadThreshold)
        {
            _gpuHighLoadSinceUtc = null;
            if (_gpuBoostLogged) { Log?.Invoke(LogLevel.Info, "Kühlung: GPU-Last-Boost beendet."); _gpuBoostLogged = false; }
            return false;
        }

        _gpuHighLoadSinceUtc ??= DateTime.UtcNow;
        bool active = (DateTime.UtcNow - _gpuHighLoadSinceUtc.Value).TotalMilliseconds >= GpuBoostSustainedMs;
        if (active && !_gpuBoostLogged)
        {
            Log?.Invoke(LogLevel.Info, $"Kühlung: GPU-Last seit über 2 Min. über {GpuBoostLoadThreshold:0} % — Kurve um +{GpuBoostPercent} % angehoben.");
            _gpuBoostLogged = true;
        }
        return active;
    }

    /// <summary>Temperatur für die Kurve: die eingestellte Sensor-ID, sonst die erste gefundene CPU-Temperatur,
    /// sonst 50 °C (sicherer Mittelwert statt 0 — sonst würde die Kurve dauerhaft auf Minimum bleiben).</summary>
    private double ReadTemp(FanProfileConfig profile)
    {
        if (!string.IsNullOrEmpty(profile.TempSensorId) && _hub.Get(profile.TempSensorId) is { IsNumeric: true } r)
            return r.Value!.Value;
        var cpu = _hub.Snapshot.Values.FirstOrDefault(v =>
            v.IsNumeric && v.Group == SensorGroups.Temperature &&
            (v.Id.Contains("cpu", StringComparison.OrdinalIgnoreCase) || v.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase)));
        if (cpu is not null) return cpu.Value!.Value;
        var any = _hub.Snapshot.Values.FirstOrDefault(v => v.IsNumeric && v.Group == SensorGroups.Temperature);
        return any?.Value ?? 50;
    }

    private bool _cpuPowerMissingLogged;

    /// <summary>CPU-Leistungsaufnahme in Watt für die entkoppelte Radiator-/Pumpenkurve — die erste gefundene
    /// Leistungsmessung, deren Name auf die CPU/das Package hindeutet. Ohne passenden Sensor (z. B. CPU ohne
    /// RAPL-Unterstützung, oder LibreHardwareMonitor ohne Adminrechte) 0 W, damit die Kurve auf ihr Minimum
    /// fällt statt grundlos hochzudrehen — das wird einmalig geloggt, nicht bei jedem Takt.</summary>
    private double ReadCpuPower()
    {
        var power = _hub.Snapshot.Values.FirstOrDefault(v =>
            v.IsNumeric && v.Group == SensorGroups.Power &&
            (v.Id.Contains("cpu", StringComparison.OrdinalIgnoreCase) || v.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase)
             || v.Name.Contains("Package", StringComparison.OrdinalIgnoreCase)));
        if (power is not null) { _cpuPowerMissingLogged = false; return power.Value!.Value; }

        if (!_cpuPowerMissingLogged)
        {
            Log?.Invoke(LogLevel.Warning, "Kühlung: Kein CPU-Leistungssensor gefunden — Radiator/Pumpe (entkoppelt) bleiben auf Minimum, bis einer verfügbar ist.");
            _cpuPowerMissingLogged = true;
        }
        return 0;
    }

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        _thread?.Join(2000);
    }
}
