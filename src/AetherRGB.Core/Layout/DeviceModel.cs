namespace AetherRGB.Core.Layout;

/// <summary>Fertige 3D-Gerätevorlagen für den LED-Editor (<see cref="LedShapeKind.Model"/>): der Nutzer wählt das
/// passende Gerät und setzt die LEDs direkt auf dessen Oberfläche. Werte nur anhängen, nie umsortieren — sie
/// stehen als Text in <c>shapes.json</c>.</summary>
public enum DeviceModelKind
{
    /// <summary>Gehäuselüfter mit LED-Ring auf dem Rahmen.</summary>
    Fan,
    /// <summary>LED-Streifen/-Band.</summary>
    Strip,
    /// <summary>RAM-Riegel mit Lichtleiste oben.</summary>
    Ram,
    /// <summary>AIO-Pumpenkopf (rund) mit LED-Ring auf dem Deckel.</summary>
    Pump,
    /// <summary>Flache Platte (z. B. Panel, Mainboard-Abdeckung, Gehäusefront).</summary>
    Panel
}

public static class DeviceModelCatalog
{
    public static readonly IReadOnlyList<DeviceModelKind> All = Enum.GetValues<DeviceModelKind>();

    public static string DisplayName(DeviceModelKind model) => model switch
    {
        DeviceModelKind.Fan => "Lüfter",
        DeviceModelKind.Strip => "LED-Streifen",
        DeviceModelKind.Ram => "RAM-Riegel",
        DeviceModelKind.Pump => "AIO-Pumpe",
        _ => "Panel / Platte"
    };

    /// <summary>Seitenverhältnis (Breite/Höhe) der Vorlage — so sitzen die gesetzten LEDs auf der Effekt-Fläche
    /// an derselben Stelle wie auf dem Modell im Editor.</summary>
    public static double AspectRatio(DeviceModelKind model) => model switch
    {
        DeviceModelKind.Strip => 8.0,
        DeviceModelKind.Ram => 3.4,
        DeviceModelKind.Panel => 1.6,
        _ => 1.0
    };

    /// <summary>Verteilt <paramref name="count"/> LEDs gleichmäßig auf der typischen Leuchtfläche der Vorlage
    /// (Lüfter-/Pumpenring im Uhrzeigersinn ab 12 Uhr, Streifen und RAM-Lichtleiste von links nach rechts, Panel
    /// am Rand entlang ab oben links). Ergebnis in <see cref="LedShape.ModelGrid"/>-Koordinaten, LED-Reihenfolge.</summary>
    public static List<LedPoint> SuggestPoints(DeviceModelKind model, int count)
    {
        count = Math.Clamp(count, 1, 2000);
        var result = new List<LedPoint>(count);
        for (int i = 0; i < count; i++)
        {
            var (u, v) = model switch
            {
                DeviceModelKind.Fan => OnRing(i, count, 0.47),
                DeviceModelKind.Pump => OnRing(i, count, 0.41),
                DeviceModelKind.Strip => ((i + 0.5) / count, 0.5),
                DeviceModelKind.Ram => (0.04 + 0.92 * (i + 0.5) / count, 0.1),
                _ => OnRectangle(i, count, 0.06)
            };
            result.Add(LedShape.ToModelPoint(u, v));
        }
        return result;
    }

    private static (double U, double V) OnRing(int i, int count, double radius)
    {
        double angle = -Math.PI / 2 + 2 * Math.PI * i / count;
        return (0.5 + radius * Math.Cos(angle), 0.5 + radius * Math.Sin(angle));
    }

    private static (double U, double V) OnRectangle(int i, int count, double inset)
    {
        double t = 4.0 * i / count, f = t - (int)t, lo = inset, hi = 1 - inset, span = hi - lo;
        return (int)t switch
        {
            0 => (lo + f * span, lo),
            1 => (hi, lo + f * span),
            2 => (hi - f * span, hi),
            _ => (lo, hi - f * span)
        };
    }
}
