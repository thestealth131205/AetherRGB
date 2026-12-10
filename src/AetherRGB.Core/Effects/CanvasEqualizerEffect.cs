using AetherRGB.Core.Devices;

namespace AetherRGB.Core.Effects;

/// <summary>Zerlegt die Fläche in gleich breite, senkrechte Spalten (Standard: 4 LEDs breit, siehe
/// <see cref="UnitsPerLed"/>/<see cref="ColumnLeds"/>) und zeigt in jeder Spalte eine eigene, unabhängige
/// Balken-Animation. Gedacht für senkrecht stehende Strips (z. B. "wie RAM-Riegel" nebeneinander), die
/// zusammen wie ein kleines Display wirken. Es wird kein echtes Audio ausgewertet — die Animation ist rein
/// dekorativ, pro Spalte deterministisch aus der Zeit und dem Spaltenindex berechnet (reproduzierbar,
/// keine eigene Zustandshaltung nötig, weil <see cref="Sample"/> von mehreren Threads gleichzeitig für
/// unterschiedliche LEDs aufgerufen wird).</summary>
public sealed class CanvasEqualizerEffect : ICanvasEffect
{
    public enum Mode { Tetris, Bounce }

    private readonly Mode _mode;
    public CanvasEqualizerEffect(Mode mode) => _mode = mode;

    public string Name => _mode == Mode.Tetris ? "Visualizer – Tetris" : "Visualizer – Balken (springend)";

    /// <summary>Canvas-Einheiten pro LED entlang eines Strips — dieselbe Umrechnung, mit der die Effekte-Seite
    /// die Standardbreite neu platzierter Geräte vorschlägt (<c>EffectsView.DefaultSize</c>: 30 Einheiten/LED).</summary>
    private const double UnitsPerLed = 30.0;

    /// <summary>Zielbreite einer Spalte in LEDs — passend für einen schmalen, senkrecht montierten Strip.</summary>
    private const double ColumnLeds = 4.0;

    public RgbColor Sample(double x, double y, double canvasWidth, double canvasHeight, TimeSpan elapsed)
    {
        if (canvasWidth <= 0 || canvasHeight <= 0) return RgbColor.Black;

        // So viele Spalten, wie bei rund 4 LEDs Breite auf die Fläche passen, mindestens aber eine. Die
        // Spalten werden danach exakt auf die volle Breite gestreckt (kein Rest-Rand rechts).
        int columns = Math.Max(1, (int)Math.Round(canvasWidth / (UnitsPerLed * ColumnLeds)));
        double columnWidth = canvasWidth / columns;
        int column = Math.Clamp((int)(x / columnWidth), 0, columns - 1);

        double ny = Math.Clamp(y / canvasHeight, 0.0, 1.0); // 0 = oben, 1 = unten

        return _mode == Mode.Tetris ? SampleTetris(column, ny, elapsed) : SampleBounce(column, ny, elapsed);
    }

    // ===================== Tetris: Blöcke fallen, stapeln sich, Räumen, von vorn =====================

    private const int Levels = 8; // Stapelhöhe einer Spalte in Blöcken
    private const double HoldSeconds = 0.42; // Zeit je Block bis zum nächsten (inkl. kurzer Pause nach dem Landen)
    private const double FallSeconds = 0.26; // reine Fallzeit innerhalb eines Block-Slots
    private const double ClearSeconds = 0.5; // Dauer der Räum-Animation, wenn der Stapel voll ist
    private const double CycleSeconds = Levels * HoldSeconds + ClearSeconds;

    private static RgbColor SampleTetris(int column, double ny, TimeSpan elapsed)
    {
        // Eigene Phase je Spalte, damit nicht alle Spalten gleichzeitig füllen/räumen.
        double columnOffset = Hash01(column, 97) * CycleSeconds;
        double bigTime = elapsed.TotalSeconds + columnOffset;
        double cycleIndex = Math.Floor(bigTime / CycleSeconds);
        double t = bigTime - cycleIndex * CycleSeconds;

        // Reihenindex (0 = unterste, zuerst befüllte Reihe) für eine Y-Position innerhalb der Spalte.
        int RowAt(double normalizedY) => Math.Clamp((int)((1.0 - normalizedY) * Levels), 0, Levels - 1);

        // Kräftige, pro Spalte/Reihe/Durchlauf eigene Farbe — dieselbe weiche Regenbogen-Funktion wie
        // bei der Regenbogen-Welle, nur mit einem Hash statt der fortlaufenden Zeit als Farbton-Quelle.
        RgbColor RowColor(int row) => CanvasRainbowWaveEffect.SmoothHueToRgb(Hash01(column, row, (int)cycleIndex) * 360.0);

        if (t >= Levels * HoldSeconds)
        {
            // Räum-Phase: eine helle Linie läuft von unten nach oben und löscht die Spalte, bevor der
            // nächste Durchlauf von oben neu zu füllen beginnt.
            double clearFraction = Math.Clamp((t - Levels * HoldSeconds) / ClearSeconds, 0.0, 1.0);
            double wipeY = 1.0 - clearFraction; // startet unten (1), läuft nach oben (0)
            const double band = 0.05;
            if (Math.Abs(ny - wipeY) < band) return RgbColor.White;
            return ny > wipeY ? RgbColor.Black : RowColor(RowAt(ny));
        }

        int fallingLevel = Math.Min((int)(t / HoldSeconds), Levels - 1);
        double localT = t - fallingLevel * HoldSeconds;
        int row = RowAt(ny);

        if (row < fallingLevel) return RowColor(row); // schon gelandet
        if (row > fallingLevel) return RgbColor.Black; // noch leer

        // Der gerade fallende Block: startet oben (Y=0) und sinkt bis zu seiner Zielreihe.
        double progress = Math.Clamp(localT / FallSeconds, 0.0, 1.0);
        double eased = 1.0 - (1.0 - progress) * (1.0 - progress); // ease-out, kein Überschwingen
        double landedTop = (double)(Levels - 1 - row) / Levels; // obere Kante der Zielreihe
        double currentTop = landedTop * eased;
        double blockHeight = 1.0 / Levels;
        return ny >= currentTop && ny <= currentTop + blockHeight ? RowColor(row) : RgbColor.Black;
    }

    // ===================== Balken (springend): klassischer VU-Meter-Look =====================

    private const double BounceMinLevel = 0.12;
    private const double BounceMaxLevel = 0.92;

    private static RgbColor SampleBounce(int column, double ny, TimeSpan elapsed)
    {
        double t = elapsed.TotalSeconds;
        double phase = Hash01(column, 11) * 97.0;
        double freq1 = 0.28 + Hash01(column, 23) * 0.45;
        double freq2 = 0.6 + Hash01(column, 41) * 0.8;
        double raw = 0.5
            + 0.32 * Math.Sin((t + phase) * freq1 * 2 * Math.PI)
            + 0.18 * Math.Sin((t + phase) * freq2 * 2 * Math.PI + 1.7);
        double level = BounceMinLevel + Math.Clamp(raw, 0.0, 1.0) * (BounceMaxLevel - BounceMinLevel);

        double hue = Hash01(column, 7) * 300.0; // bleibt je Spalte fest
        var barColor = CanvasRainbowWaveEffect.SmoothHueToRgb(hue);

        double fillFromBottom = 1.0 - ny; // 0 = oben, 1 = unten
        if (fillFromBottom > level) return RgbColor.Black;

        const double capBand = 0.025; // heller Rand genau am aktuellen Füllstand
        return fillFromBottom > level - capBand ? RgbColor.Lerp(barColor, RgbColor.White, 0.6) : barColor;
    }

    /// <summary>Schneller, zustandsloser Integer-Hash (Squirrel-Noise-Stil) für reproduzierbares
    /// "Zufalls"-Verhalten je Spalte/Reihe/Durchlauf, ohne eigene Zustandshaltung zwischen den Aufrufen.</summary>
    private static double Hash01(int a, int b = 0, int c = 0)
    {
        unchecked
        {
            int h = a * 374761393 + b * 668265263 + c * unchecked((int)2246822519);
            h = (h ^ (h >> 13)) * 1274126177;
            h ^= h >> 16;
            return (h & 0x7FFFFFFF) / (double)int.MaxValue;
        }
    }
}
