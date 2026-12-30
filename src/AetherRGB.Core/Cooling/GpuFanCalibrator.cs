using AetherRGB.Core.Config;

namespace AetherRGB.Core.Cooling;

public enum GpuCalibrationPhase { MinSignal, ThermalResponse, Done }

public sealed record GpuCalibrationProgress(GpuCalibrationPhase Phase, string Text, double FractionDone);

/// <summary>Ergebnis der GPU-Lüfter-Kalibrierung: fertige Kurve (Temperatur → Ansteuerung) plus die gemessene
/// Mindestansteuerung mit Drehzahlsignal. <see cref="FanCalibrationResult.RadiatorPumpFanIds"/>-artige Extras
/// sind hier nicht nötig — der Aufrufer (<c>CoolingService</c>) setzt <see cref="FanProfileConfig.TempSensorId"/>
/// selbst, weil nur er die tatsächliche Sensor-Id aus dem <c>SensorHub</c> kennt.</summary>
public sealed record GpuFanCalibrationResult(string FanId, List<FanCurvePointConfig> Curve, int? MeasuredMinPercent, bool HasRpmSignal);

/// <summary>Einfachere, eigenständige Kalibrierung für einen einzelnen GPU-Lüfter: anders als
/// <see cref="FanCalibrator"/> (Gehäuse-/Radiator-Lüfter, Board-/Gehäusetemperatur, lange Beobachtungsfenster)
/// reagiert die GPU-Temperatur sehr schnell auf die eigene Lüfterdrehzahl — ein kurzes Beobachtungsfenster ohne
/// Warten auf einen Temperaturanstieg reicht, es gibt (anders als bei Case-Lüftern) auch keine Lastabhängigkeit
/// zu beachten. Nutzt <see cref="FanCalibrator.BuildCurveFromMeasurements"/> für die Kurvenbildung, um die
/// Monotonie-/Extrapolationslogik nicht zu duplizieren.</summary>
public sealed class GpuFanCalibrator
{
    private static readonly int[] RampSteps = { 0, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100 };

    private readonly IFanControlSource _source;
    private readonly Func<double> _readGpuTemp;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    /// <summary>Wartezeit nach jeder Ansteuerungsstufe in Phase 1, bis sich die Drehzahl eingeschwungen hat.</summary>
    public TimeSpan StepSettleTime { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Beobachtungsfenster je Teststufe, bevor die GPU-Temperatur gelesen wird — bewusst viel kürzer
    /// als <see cref="FanCalibrator.BoostObservationWindow"/>, weil die GPU-Temperatur sehr viel schneller
    /// reagiert als eine Board-/Gehäusetemperatur.</summary>
    public TimeSpan ObservationWindow { get; set; } = TimeSpan.FromSeconds(20);

    public GpuFanCalibrator(IFanControlSource source, Func<double> readGpuTemp,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _source = source;
        _readGpuTemp = readGpuTemp;
        _delay = delay ?? ((d, ct) => Task.Delay(d, ct));
    }

    public async Task<GpuFanCalibrationResult> RunAsync(string fanId, IProgress<GpuCalibrationProgress>? progress, CancellationToken ct)
    {
        // Phase 1: Minimalsignal wie bei FanCalibrator, aber nur für diesen einen Lüfter.
        int? minPercent = null;
        bool hasSignal = false;
        for (int i = 0; i < RampSteps.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            int step = RampSteps[i];
            _source.SetPercent(fanId, step);
            progress?.Report(new GpuCalibrationProgress(GpuCalibrationPhase.MinSignal,
                $"Teste Ansteuerung {step} % …", (double)i / RampSteps.Length * 0.3));
            await _delay(StepSettleTime, ct);

            var reading = _source.Detect().FirstOrDefault(f => f.Id == fanId);
            if (reading?.Rpm is { } rpm && rpm > 0)
            {
                minPercent = step;
                hasSignal = true;
                break;
            }
        }

        // Phase 2: GPU-Temperatur bei minPercent/50/75/100 % messen — ohne auf einen Temperaturanstieg zu warten.
        int floor = minPercent ?? 30;
        int[] testSteps = { floor, 50, 75, 100 };
        var measurements = new List<(int Percent, double TempC)>();
        for (int i = 0; i < testSteps.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            int pct = testSteps[i];
            _source.SetPercent(fanId, pct);
            progress?.Report(new GpuCalibrationProgress(GpuCalibrationPhase.ThermalResponse,
                $"Messe GPU-Temperatur bei {pct} % …", 0.3 + 0.6 * (i + 1) / testSteps.Length));
            await _delay(ObservationWindow, ct);
            double temp = SafeRead(_readGpuTemp);
            measurements.Add((pct, temp));
        }

        var curve = FanCalibrator.BuildCurveFromMeasurements(measurements);

        progress?.Report(new GpuCalibrationProgress(GpuCalibrationPhase.Done, "GPU-Lüfter-Kalibrierung fertig.", 1.0));
        return new GpuFanCalibrationResult(fanId, curve, minPercent, hasSignal);
    }

    private static double SafeRead(Func<double> read)
    {
        try { return read(); } catch { return double.NaN; }
    }
}
