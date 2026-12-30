using AetherRGB.Core.Config;

namespace AetherRGB.Core.Cooling;

public enum CalibrationPhase { MinSignal, ThermalResponse, RadiatorPump, Done }

public sealed record CalibrationProgress(CalibrationPhase Phase, string Text, double FractionDone);

/// <summary>Ergebnis eines einzelnen Kalibrierungsschritts: wie stark sich die Board-/Gehäusetemperatur
/// änderte, als genau dieser Lüfter (zusätzlich zu den bereits getesteten) auf 90 % hochgefahren wurde.
/// <see cref="CoolingEffectC"/> größer 0 bedeutet messbare Kühlwirkung, 0 oder negativ bedeutet, dass der
/// Lüfter an seiner aktuellen Position keinen nachweisbaren Beitrag leistet.</summary>
public sealed record FanCalibrationStepResult(string FanId, double CoolingEffectC, double TempBefore, double TempAfter);

/// <summary>Gesamtergebnis eines Kalibrierungslaufs: das „Office“-Profilset (moderate Grundkurve, siehe
/// <see cref="FanCalibrator"/>) sowie die rohen Messwerte je Lüfter, aus denen <see cref="FanCalibrator.ToGaming"/>
/// und <see cref="FanCalibrator.ToSilent"/> die beiden anderen Profile ableiten.</summary>
/// <param name="RadiatorPumpFanIds">Lüfter-Ids, deren Kurve in <see cref="Office"/> aus Phase 3 (Radiator-/
/// Pumpenkurve bei Wasserkühlung, siehe <see cref="FanCalibrator"/>) stammt und von der CPU-Temperatur statt
/// vom Gehäuseprofil abhängt — <see cref="FanCalibrator.ToGaming"/>/<see cref="FanCalibrator.ToSilent"/> reichen
/// sie unverändert durch, statt sie wie die übrigen Lüfter neu abzuleiten.</param>
public sealed record FanCalibrationResult(List<FanProfileConfig> Office, List<FanCalibrationStepResult> Steps,
    IReadOnlyList<string>? RadiatorPumpFanIds = null);

/// <summary>Smart-Kalibrierung: misst zunächst für jeden steuerbaren Lüfter die niedrigste Ansteuerung mit
/// Drehzahlsignal (Phase 1), danach wird jeder Nicht-CPU-Lüfter einzeln und kumulativ dazugeschaltet, um seinen
/// tatsächlichen Kühleffekt auf die Board-/Gehäusetemperatur zu messen (Phase 2). Aus diesen Effektwerten
/// entstehen drei Profile: „Gaming“ (aggressiv, <see cref="CoolingFanMode.SmartGaming"/>), „Office“ (moderat,
/// <see cref="CoolingFanMode.SmartEfficient"/>) und „Silent“ (nur die wirksamsten Lüfter laufen hörbar hoch,
/// <see cref="CoolingFanMode.SmartQuiet"/>).
///
/// Sicherheitsregel: Ein eindeutig erkannter CPU-Lüfter (<see cref="FanRole.Cpu"/>, siehe
/// <c>FanRoleAssignmentWindow</c>) bleibt während der gesamten Kalibrierung auf einem sicheren Minimum und wird
/// nie einzeln getestet oder abgeschaltet. Ohne erkannten CPU-Lüfter darf aus Sicherheitsgründen KEIN Lüfter
/// unter 30 % fallen, auch nicht im „ausgeschalteten“ Zustand — siehe <see cref="SafeOffPercent"/>.</summary>
public sealed class FanCalibrator
{
    /// <summary>Ansteuerungsstufen beim Hochfahren, um das Minimum mit Drehzahlsignal zu finden.</summary>
    private static readonly int[] RampSteps = { 0, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100 };

    private readonly IFanControlSource _source;
    private readonly Func<double> _readCpuTemp;
    private readonly Func<double> _readBoardTemp;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    /// <summary>Wartezeit nach jeder Ansteuerungsstufe in Phase 1, bis sich die Drehzahl eingeschwungen hat.</summary>
    public TimeSpan StepSettleTime { get; set; } = TimeSpan.FromSeconds(2);
    /// <summary>Mindestanstieg der Temperatur gegenüber der Baseline, bevor der Boost-Test für den nächsten
    /// Lüfter beginnt.</summary>
    public double MinTempRiseC { get; set; } = 0.7;
    /// <summary>Sicherheits-Timeout fürs Warten auf <see cref="MinTempRiseC"/> — wird er erreicht, läuft die
    /// Kalibrierung mit der bis dahin gemessenen Differenz weiter, statt hart abzubrechen.</summary>
    public TimeSpan MaxWaitForRise { get; set; } = TimeSpan.FromMinutes(5);
    /// <summary>Beobachtungsfenster, nachdem ein Lüfter auf 90 % hochgefahren wurde, bevor die Temperatur
    /// danach gemessen wird.</summary>
    public TimeSpan BoostObservationWindow { get; set; } = TimeSpan.FromSeconds(45);
    /// <summary>Sichere Obergrenze für CPU-Temperatur — oberhalb davon soll jede Kurve auf 100 % stehen.</summary>
    public double CpuSafeCeilingC { get; set; } = 80;
    public double BoardSafeCeilingC { get; set; } = 60;

    public FanCalibrator(IFanControlSource source, Func<double> readCpuTemp, Func<double> readBoardTemp,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _source = source;
        _readCpuTemp = readCpuTemp;
        _readBoardTemp = readBoardTemp;
        _delay = delay ?? ((d, ct) => Task.Delay(d, ct));
    }

    /// <summary>Untergrenze für einen abgeschalteten/noch nicht getesteten Lüfter: 0 %, wenn ein CPU-Lüfter
    /// sicher erkannt wurde (der hält dann die Mindestkühlung aufrecht) — sonst 30 %, da niemand die Kühlung
    /// übernimmt, falls die Erkennung falsch läge.</summary>
    public static int SafeOffPercent(bool hasCpuFan) => hasCpuFan ? 0 : 30;

    public Task<FanCalibrationResult> RunAsync(IReadOnlyList<FanProfileConfig> existing,
        IProgress<CalibrationProgress>? progress, CancellationToken ct) =>
        RunAsync(existing, CpuCoolingType.Air, null, progress, ct);

    /// <param name="coolingType">Luft- oder Wasserkühlung, siehe <c>FanRoleAssignmentWindow</c>. Bei
    /// Wasserkühlung werden Radiator-Lüfter und die Pumpe während der Case-Lüfter-Tests (Phase 2) fest
    /// gehalten statt einzeln getestet — siehe Klassenkommentar.</param>
    /// <param name="pumpFanId">Lüfterkanal der Pumpe (nur bei <see cref="CpuCoolingType.Water"/> relevant).</param>
    public async Task<FanCalibrationResult> RunAsync(IReadOnlyList<FanProfileConfig> existing,
        CpuCoolingType coolingType, string? pumpFanId,
        IProgress<CalibrationProgress>? progress, CancellationToken ct)
    {
        bool isWater = coolingType == CpuCoolingType.Water;
        var fans = _source.Detect().Where(f => f.Controllable).ToList();
        var roleOf = fans.ToDictionary(f => f.Id, f => existing.FirstOrDefault(p => p.FanId == f.Id)?.Role ?? FanRole.Unknown);

        // Nicht belegte Header komplett ausschließen — sie sollen weder beim Minimalsignal-Test mitlaufen
        // noch je angesteuert werden.
        fans = fans.Where(f => roleOf[f.Id] != FanRole.Unused).ToList();

        var minPercent = new Dictionary<string, int?>();
        var hasSignal = new Dictionary<string, bool>();
        foreach (var fan in fans) { minPercent[fan.Id] = null; hasSignal[fan.Id] = false; }

        // Phase 1: alle Lüfter gemeinsam hochfahren, pro Stufe schauen, welche schon ein Signal liefern.
        for (int i = 0; i < RampSteps.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            int step = RampSteps[i];
            foreach (var fan in fans)
                if (minPercent[fan.Id] is null)
                    _source.SetPercent(fan.Id, step);
            progress?.Report(new CalibrationProgress(CalibrationPhase.MinSignal,
                $"Teste Ansteuerung {step} % ({fans.Count(f => minPercent[f.Id] is null)} Lüfter noch ohne Signal) …",
                (double)i / RampSteps.Length * 0.3));
            await _delay(StepSettleTime, ct);

            var readings = _source.Detect().ToDictionary(f => f.Id);
            foreach (var fan in fans)
            {
                if (minPercent[fan.Id] is not null) continue;
                if (readings.TryGetValue(fan.Id, out var r) && r.Rpm is { } rpm && rpm > 0)
                {
                    minPercent[fan.Id] = step;
                    hasSignal[fan.Id] = true;
                }
            }
            if (minPercent.Values.All(v => v is not null)) break;
        }
        // Lüfter, die bis 100 % kein Signal zeigten, bleiben in minPercent/hasSignal auf null/false.

        var cpuFan = fans.FirstOrDefault(f => roleOf[f.Id] == FanRole.Cpu);
        bool hasCpuFan = cpuFan is not null;
        int safeOff = SafeOffPercent(hasCpuFan);

        // Sicherheits-Grundzustand: CPU-Lüfter (falls erkannt) auf sein gemessenes Minimum, mind. 35 % — alle
        // anderen Lüfter zunächst auf die sichere "Aus"-Stufe (0 % mit CPU-Lüfter, sonst 30 %).
        if (cpuFan is not null)
            _source.SetPercent(cpuFan.Id, Math.Max(35, minPercent[cpuFan.Id] ?? 35));
        var activeLevel = new Dictionary<string, int>(); // bereits getestete Nicht-CPU-Lüfter -> aktuelles Niveau
        foreach (var fan in fans)
        {
            if (fan.Id == cpuFan?.Id) continue;
            _source.SetPercent(fan.Id, safeOff);
        }

        // Bei Wasserkühlung übernehmen die Radiator-Lüfter (plus ggf. ein eigener CPU-Header einer AIO) die
        // CPU-Kühlung und werden zusammen mit der Pumpe während der ganzen Case-Lüfter-Testreihe auf einem
        // festen Wert gehalten statt einzeln hochgefahren — siehe BuildFixedWaterLevels().
        var waterFixed = isWater ? BuildFixedWaterLevels(fans, roleOf, pumpFanId, minPercent) : null;

        // Testreihenfolge: Radiator -> Exhaust -> Intake -> Unknown, je aufsteigend nach MeasuredMinPercent.
        // Bei Wasserkühlung fliegen Radiator-Lüfter und die Pumpe aus der Testreihe heraus (siehe oben).
        var testOrder = fans
            .Where(f => f.Id != cpuFan?.Id)
            .Where(f => waterFixed is null || !waterFixed.ContainsKey(f.Id))
            .OrderBy(f => RolePriority(roleOf[f.Id]))
            .ThenBy(f => minPercent[f.Id] ?? int.MaxValue)
            .ToList();

        if (waterFixed is not null)
            foreach (var (fanId, level) in waterFixed)
                _source.SetPercent(fanId, level);

        var steps = new List<FanCalibrationStepResult>();
        for (int i = 0; i < testOrder.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var fan = testOrder[i];
            string roleText = RoleText(roleOf[fan.Id]);

            progress?.Report(new CalibrationProgress(CalibrationPhase.ThermalResponse,
                $"Teste zusätzlich: {roleText} {fan.Name} — warte auf +{MinTempRiseC:0.0} °C Anstieg …",
                0.3 + 0.6 * i / Math.Max(1, testOrder.Count)));

            double baseline = SafeRead(_readBoardTemp);
            var waited = TimeSpan.Zero;
            var pollStep = TimeSpan.FromSeconds(5);
            double tempBeforeBoost = baseline;
            while (waited < MaxWaitForRise)
            {
                ct.ThrowIfCancellationRequested();
                var slice = pollStep < MaxWaitForRise - waited ? pollStep : MaxWaitForRise - waited;
                await _delay(slice, ct);
                waited += slice;
                tempBeforeBoost = SafeRead(_readBoardTemp);
                if (!double.IsNaN(tempBeforeBoost) && !double.IsNaN(baseline) && tempBeforeBoost - baseline >= MinTempRiseC)
                    break;
            }
            if (waited >= MaxWaitForRise)
                progress?.Report(new CalibrationProgress(CalibrationPhase.ThermalResponse,
                    $"Sicherheits-Timeout erreicht — mache mit bisherigem Anstieg ({tempBeforeBoost - baseline:0.0} °C) weiter.",
                    0.3 + 0.6 * i / Math.Max(1, testOrder.Count)));

            _source.SetPercent(fan.Id, 90);
            foreach (var (activeId, level) in activeLevel)
                _source.SetPercent(activeId, level); // bereits getestete Lüfter bleiben wie zuvor eingestellt
            if (waterFixed is not null)
                foreach (var (fanId, level) in waterFixed)
                    _source.SetPercent(fanId, level); // Radiator/Pumpe dürfen währenddessen nicht abdriften

            progress?.Report(new CalibrationProgress(CalibrationPhase.ThermalResponse,
                $"Messe Kühleffekt von {fan.Name} bei 90 % …",
                0.3 + 0.6 * (i + 0.5) / Math.Max(1, testOrder.Count)));
            await _delay(BoostObservationWindow, ct);
            double tempAfterBoost = SafeRead(_readBoardTemp);
            double coolingEffect = tempBeforeBoost - tempAfterBoost;
            steps.Add(new FanCalibrationStepResult(fan.Id, coolingEffect, tempBeforeBoost, tempAfterBoost));

            int moderate = Math.Max(50, minPercent[fan.Id] ?? 50);
            _source.SetPercent(fan.Id, moderate);
            activeLevel[fan.Id] = moderate;
        }

        var result = BuildOfficeProfiles(fans, existing, minPercent, hasSignal, CpuSafeCeilingC - 5);

        // Phase 3 (nur Wasserkühlung): Radiator- und Pumpenkurve anhand der CPU-Temperatur messen, statt die
        // generische Office-Kurve aus BuildOfficeProfiles für sie zu übernehmen.
        var radiatorPumpFanIds = new List<string>();
        if (isWater)
        {
            var radiatorFans = fans.Where(f => roleOf[f.Id] == FanRole.Radiator).ToList();
            if (radiatorFans.Count == 0)
            {
                progress?.Report(new CalibrationProgress(CalibrationPhase.RadiatorPump,
                    "Keine Radiator-Lüfter zugeordnet, überspringe Radiator-/Pumpenkurve.", 0.92));
            }
            else
            {
                // Schritt 1: Case-Lüfter aus der Testreihe auf 10 % halten.
                foreach (var fan in testOrder)
                    _source.SetPercent(fan.Id, 10);

                int pumpFixedLevel = pumpFanId is not null ? Math.Max(30, minPercent.GetValueOrDefault(pumpFanId) ?? 30) : 30;
                if (pumpFanId is not null) _source.SetPercent(pumpFanId, pumpFixedLevel);

                // Schritt 2: Radiatorkurve — Pumpe bleibt dabei auf ihrem Minimum.
                int[] radiatorSteps = { 10, 30, 60, 100 };
                var radiatorMeasurements = new List<(int Percent, double TempC)>();
                for (int i = 0; i < radiatorSteps.Length; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    int pct = radiatorSteps[i];
                    foreach (var fan in radiatorFans) _source.SetPercent(fan.Id, pct);
                    if (pumpFanId is not null) _source.SetPercent(pumpFanId, pumpFixedLevel);
                    progress?.Report(new CalibrationProgress(CalibrationPhase.RadiatorPump,
                        $"Messe Radiatorkurve bei {pct} % …", 0.9 + 0.04 * (i + 1) / radiatorSteps.Length));
                    await _delay(BoostObservationWindow, ct);
                    radiatorMeasurements.Add((pct, SafeRead(_readCpuTemp)));
                }

                // Schritt 3: Pumpenkurve — Radiator bleibt dabei auf einem repräsentativen festen Wert.
                var pumpMeasurements = new List<(int Percent, double TempC)>();
                if (pumpFanId is not null)
                {
                    foreach (var fan in radiatorFans) _source.SetPercent(fan.Id, 60);
                    int[] pumpSteps = { 30, 60, 100 };
                    for (int i = 0; i < pumpSteps.Length; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        int pct = pumpSteps[i];
                        _source.SetPercent(pumpFanId, pct);
                        progress?.Report(new CalibrationProgress(CalibrationPhase.RadiatorPump,
                            $"Messe Pumpenkurve bei {pct} % …", 0.94 + 0.04 * (i + 1) / pumpSteps.Length));
                        await _delay(BoostObservationWindow, ct);
                        pumpMeasurements.Add((pct, SafeRead(_readCpuTemp)));
                    }
                }

                var radiatorCurve = BuildCurveFromMeasurements(radiatorMeasurements);
                foreach (var fan in radiatorFans)
                {
                    var profile = result.FirstOrDefault(p => p.FanId == fan.Id);
                    if (profile is null) continue;
                    profile.Mode = CoolingFanMode.Curve;
                    profile.Curve = radiatorCurve;
                    profile.Calibrated = true;
                    profile.LastCalibrationUtc = DateTime.UtcNow;
                    radiatorPumpFanIds.Add(fan.Id);
                }
                if (pumpFanId is not null && pumpMeasurements.Count > 0)
                {
                    var pumpCurve = BuildCurveFromMeasurements(pumpMeasurements);
                    var profile = result.FirstOrDefault(p => p.FanId == pumpFanId);
                    if (profile is not null)
                    {
                        profile.Mode = CoolingFanMode.Curve;
                        profile.Curve = pumpCurve;
                        profile.Calibrated = true;
                        profile.LastCalibrationUtc = DateTime.UtcNow;
                        radiatorPumpFanIds.Add(pumpFanId);
                    }
                }
            }
        }

        // Lüfter wieder auf ihre Kurve bei der aktuellen Temperatur bringen (statt auf dem Test-Niveau stehenzulassen).
        foreach (var fan in fans)
        {
            var profile = result.FirstOrDefault(p => p.FanId == fan.Id);
            if (profile is null) continue;
            int pct = FanCurve.Evaluate(profile.Curve, SafeRead(_readCpuTemp));
            try { _source.SetPercent(fan.Id, pct); } catch { /* im nächsten regulären Takt erneut versucht */ }
        }

        progress?.Report(new CalibrationProgress(CalibrationPhase.Done,
            $"Kalibrierung fertig — Mindestansteuerung: {string.Join(", ", result.Select(r => r.DisplayName + " " + (r.MeasuredMinPercent?.ToString() + " %" ?? "kein Signal")))}.", 1.0));
        return new FanCalibrationResult(result, steps, radiatorPumpFanIds);
    }

    /// <summary>Baut aus gemessenen (Ansteuerung, CPU-Temperatur)-Paaren eine nach Temperatur aufsteigend
    /// sortierte, streng nicht-fallende Kurve (Aufgabe 3, Schritt 4): niedrigere gemessene Temperatur = die
    /// Ansteuerung, die zu dieser Temperatur geführt hat. Ergänzt Extrapolationspunkte bei 0 °C (niedrigste
    /// gemessene Ansteuerung) und 100 °C (höchste).</summary>
    /// <summary>Intern statt privat, damit <see cref="GpuFanCalibrator"/> (eigene, einfachere Kalibrierung für
    /// den GPU-Lüfter, siehe dort) dieselbe Kurvenlogik wiederverwendet, statt sie zu duplizieren.</summary>
    internal static List<FanCurvePointConfig> BuildCurveFromMeasurements(List<(int Percent, double TempC)> measurements)
    {
        if (measurements.Count == 0) return FanCurve.Default();
        var sorted = measurements.OrderBy(m => m.TempC).ToList();
        var points = new List<FanCurvePointConfig>();
        int lastPercent = int.MinValue;
        foreach (var m in sorted)
        {
            int pct = Math.Max(lastPercent, m.Percent); // Kurve darf mit steigender Temperatur nie sinken.
            points.Add(new FanCurvePointConfig { TempC = m.TempC, Percent = pct });
            lastPercent = pct;
        }
        points.Insert(0, new FanCurvePointConfig { TempC = 0, Percent = points[0].Percent });
        points.Add(new FanCurvePointConfig { TempC = 100, Percent = points[^1].Percent });
        return points;
    }

    /// <summary>Feste Ansteuerung für Radiator-Lüfter (10 %) und Pumpe (mindestens 30 %, oder ihr gemessenes
    /// Minimum, falls höher) während der Case-Lüfter-Testreihe bei Wasserkühlung — siehe Klassenkommentar/CLAUDE.md
    /// Aufgabe 2. Leeres Ergebnis, falls weder ein Radiator-Lüfter noch eine Pumpe zugeordnet wurde.</summary>
    private static Dictionary<string, int> BuildFixedWaterLevels(List<FanInfo> fans, Dictionary<string, FanRole> roleOf,
        string? pumpFanId, Dictionary<string, int?> minPercent)
    {
        var fixedLevels = new Dictionary<string, int>();
        foreach (var fan in fans)
            if (roleOf[fan.Id] == FanRole.Radiator)
                fixedLevels[fan.Id] = 10;
        if (pumpFanId is not null && fans.Any(f => f.Id == pumpFanId))
            fixedLevels[pumpFanId] = Math.Max(30, minPercent.GetValueOrDefault(pumpFanId) ?? 30);
        return fixedLevels;
    }

    private static int RolePriority(FanRole role) => role switch
    {
        FanRole.Radiator => 0,
        FanRole.Exhaust => 1,
        FanRole.Intake => 2,
        _ => 3,
    };

    private static string RoleText(FanRole role) => role switch
    {
        FanRole.Radiator => "Radiator-Lüfter",
        FanRole.Exhaust => "Ausblasender Lüfter",
        FanRole.Intake => "Einblasender Lüfter",
        _ => "Lüfter",
    };

    private static List<FanProfileConfig> BuildOfficeProfiles(List<FanInfo> fans, IReadOnlyList<FanProfileConfig> existing,
        Dictionary<string, int?> minPercent, Dictionary<string, bool> hasSignal, double officeCeilingC)
    {
        var result = new List<FanProfileConfig>();
        foreach (var fan in fans)
        {
            var profile = existing.FirstOrDefault(f => f.FanId == fan.Id) ?? new FanProfileConfig { FanId = fan.Id, DisplayName = fan.Name };
            profile.DisplayName = fan.Name;
            profile.Calibrated = true;
            profile.LastCalibrationUtc = DateTime.UtcNow;
            profile.HasRpmSignal = hasSignal[fan.Id];
            profile.MeasuredMinPercent = minPercent[fan.Id];

            if (!hasSignal[fan.Id])
            {
                // kein Drehzahlsignal -> kann nicht kalibriert werden, bleibt beim Grundprofil.
                profile.Mode = CoolingFanMode.Curve;
                if (profile.Curve.Count == 0) profile.Curve = FanCurve.Default();
            }
            else
            {
                int floor = Math.Max(10, minPercent[fan.Id]!.Value);
                profile.Mode = CoolingFanMode.SmartEfficient;
                profile.Curve = FanCurve.GenerateEfficient(floor, officeCeilingC);
            }
            result.Add(profile);
        }
        return result;
    }

    /// <summary>Flache Kurve ohne Anstieg — für Lüfter ohne nachgewiesenen Kühleffekt, die nahe ihrem Minimum
    /// bleiben sollen (Silent-Profil) statt unnötig hochzudrehen.</summary>
    private static List<FanCurvePointConfig> FlatAtFloor(int floor) => new()
    {
        new FanCurvePointConfig { TempC = 0, Percent = floor },
        new FanCurvePointConfig { TempC = 100, Percent = floor },
    };

    /// <summary>Leitet aus dem Office-Profilset und den Kühleffekt-Messwerten das „Gaming“-Profil ab: alle
    /// Lüfter mit messbarem Kühleffekt (<c>CoolingEffectC &gt; 0</c>) fahren früher/aggressiver hoch
    /// (<see cref="FanCurve.GenerateGaming"/>), Radiator-Lüfter zusätzlich gewichtet. Lüfter ohne nachgewiesenen
    /// Effekt und der CPU-Lüfter bleiben auf ihrer gewohnten Kurve.</summary>
    public static List<FanProfileConfig> ToGaming(FanCalibrationResult calibration, IReadOnlyList<FanProfileConfig> existingWithRoles,
        double cpuSafeCeilingC)
    {
        var effectByFan = calibration.Steps.ToDictionary(s => s.FanId, s => s.CoolingEffectC);
        var gaming = new List<FanProfileConfig>();
        foreach (var p in calibration.Office)
        {
            // Radiator/Pumpe aus Phase 3 (Wasserkühlung): CPU-temperaturbasierte Kurve unverändert durchreichen,
            // statt sie wie Gehäuselüfter neu nach Gaming/Office abzuleiten — sie hängen nicht vom Gehäuseprofil ab.
            if (calibration.RadiatorPumpFanIds?.Contains(p.FanId) == true)
            {
                var passthrough = ClonePlain(p);
                passthrough.Mode = p.Mode;
                passthrough.Curve = p.Curve;
                gaming.Add(passthrough);
                continue;
            }
            var role = existingWithRoles.FirstOrDefault(f => f.FanId == p.FanId)?.Role ?? FanRole.Unknown;
            bool isCpu = role == FanRole.Cpu;
            int floor = Math.Max(10, p.MeasuredMinPercent ?? 50);
            var copy = ClonePlain(p);
            if (!p.HasRpmSignal)
            {
                copy.Mode = CoolingFanMode.Curve;
                copy.Curve = FanCurve.Default();
            }
            else if (isCpu || (effectByFan.TryGetValue(p.FanId, out var effect) && effect > 0))
            {
                copy.Mode = CoolingFanMode.SmartGaming;
                copy.Curve = FanCurve.GenerateGaming(floor, cpuSafeCeilingC, radiatorBoost: role == FanRole.Radiator);
            }
            else
            {
                // kein nachgewiesener Kühleffekt -> keine unnötige Lautstärke, bleibt auf der Office-Kurve.
                copy.Mode = CoolingFanMode.SmartEfficient;
                copy.Curve = FanCurve.GenerateEfficient(floor, cpuSafeCeilingC);
            }
            gaming.Add(copy);
        }
        return gaming;
    }

    /// <summary>Leitet aus dem Office-Profilset und den Kühleffekt-Messwerten das „Silent“-Profil ab: nur die
    /// ein bis zwei Lüfter mit dem größten gemessenen Effekt (plus der CPU-Lüfter) werden überhaupt nennenswert
    /// hochgefahren, alle anderen bleiben nahe ihrem Minimum.</summary>
    public static List<FanProfileConfig> ToSilent(FanCalibrationResult calibration, IReadOnlyList<FanProfileConfig> existingWithRoles,
        double cpuSafeCeilingC)
    {
        var topFanIds = calibration.Steps
            .Where(s => s.CoolingEffectC > 0)
            .OrderByDescending(s => s.CoolingEffectC)
            .Take(2)
            .Select(s => s.FanId)
            .ToHashSet();

        var silent = new List<FanProfileConfig>();
        foreach (var p in calibration.Office)
        {
            if (calibration.RadiatorPumpFanIds?.Contains(p.FanId) == true)
            {
                var passthrough = ClonePlain(p);
                passthrough.Mode = p.Mode;
                passthrough.Curve = p.Curve;
                silent.Add(passthrough);
                continue;
            }
            var role = existingWithRoles.FirstOrDefault(f => f.FanId == p.FanId)?.Role ?? FanRole.Unknown;
            bool isCpu = role == FanRole.Cpu;
            int floor = Math.Max(10, p.MeasuredMinPercent ?? 50);
            var copy = ClonePlain(p);
            if (!p.HasRpmSignal)
            {
                copy.Mode = CoolingFanMode.Curve;
                copy.Curve = FanCurve.Default();
            }
            else if (isCpu || topFanIds.Contains(p.FanId))
            {
                copy.Mode = CoolingFanMode.SmartQuiet;
                copy.Curve = FanCurve.GenerateQuiet(floor, cpuSafeCeilingC);
            }
            else
            {
                copy.Mode = CoolingFanMode.SmartQuiet;
                copy.Curve = FlatAtFloor(floor);
            }
            silent.Add(copy);
        }
        return silent;
    }

    private static FanProfileConfig ClonePlain(FanProfileConfig p) => new()
    {
        FanId = p.FanId,
        DisplayName = p.DisplayName,
        Role = p.Role,
        MeasuredMinPercent = p.MeasuredMinPercent,
        HasRpmSignal = p.HasRpmSignal,
        Calibrated = p.Calibrated,
        LastCalibrationUtc = p.LastCalibrationUtc,
    };

    private static double SafeRead(Func<double> read)
    {
        try { return read(); } catch { return double.NaN; }
    }
}
