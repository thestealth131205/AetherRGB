using System.Windows.Media;
using System.Windows.Media.Media3D;
using AetherRGB.Core.Layout;

namespace AetherRGB.App;

/// <summary>Die fertigen 3D-Gerätemodelle (<see cref="DeviceModelKind"/>) — gemeinsam genutzt vom LED-Editor (LEDs
/// auf das Modell setzen) und von der 3D-Ansicht der Effekt-Fläche. Koordinaten: Ursprung in der Gerätemitte auf
/// der Rückseite, x nach rechts (Breite <c>w</c>), y nach oben (Höhe <c>h</c>), z nach vorne; Normposition (u, v)
/// der LEDs hat v = 0 oben, also y = (0.5 − v)·h.</summary>
internal static class DeviceModels3D
{
    public static readonly Material BodyMaterial = CreateBodyMaterial(Color.FromRgb(0x30, 0x32, 0x3C));
    public static readonly Material FrameMaterial = CreateBodyMaterial(Color.FromRgb(0x24, 0x26, 0x2E));
    public static readonly Material BladeMaterial = CreateBodyMaterial(Color.FromRgb(0x3A, 0x3D, 0x48));
    public static readonly Material DiffuserMaterial = CreateBodyMaterial(Color.FromRgb(0x6A, 0x6C, 0x78));
    public static readonly Material ContactMaterial = CreateBodyMaterial(Color.FromRgb(0x9A, 0x80, 0x3A));
    public static readonly Material OfflineLedMaterial = CreateBodyMaterial(Color.FromRgb(0x45, 0x45, 0x4C));

    private const double FanDepth = 0.25, PumpDepth = 0.3;

    /// <summary>Gehäuse des Modells (ohne LEDs) für ein Gerät von <paramref name="w"/> × <paramref name="h"/>.</summary>
    public static Model3DGroup BuildBody(DeviceModelKind model, double w, double h)
    {
        double s = Math.Min(w, h);
        var group = new Model3DGroup();
        var body = new MeshBuilder();
        var frame = new MeshBuilder();
        var blades = new MeshBuilder();
        var diffuser = new MeshBuilder();
        var contacts = new MeshBuilder();

        switch (model)
        {
            case DeviceModelKind.Fan:
            {
                // Im Einheitsquadrat gebaut und auf das Geräterechteck gestreckt (Ellipse wie in 2D).
                const double depth = FanDepth;
                var unit = Matrix3D.Identity;
                unit.Scale(new Vector3D(w, h, s));
                frame.Transform = body.Transform = blades.Transform = unit;

                const double bar = 0.06;
                frame.Box(0, 0.5 - bar / 2, depth / 2, 1, bar, depth);   // oben
                frame.Box(0, -0.5 + bar / 2, depth / 2, 1, bar, depth);  // unten
                frame.Box(-0.5 + bar / 2, 0, depth / 2, bar, 1 - 2 * bar, depth); // links
                frame.Box(0.5 - bar / 2, 0, depth / 2, bar, 1 - 2 * bar, depth);  // rechts
                for (int c = 0; c < 4; c++) // Eckstücke zwischen Rahmen und rundem Schacht
                {
                    double cx = c % 2 == 0 ? -0.42 : 0.42, cy = c < 2 ? 0.42 : -0.42;
                    frame.Box(cx, cy, depth / 2, 0.12, 0.12, depth);
                }
                frame.Tube(0.44, 0.5, 0, depth, 48);                    // runder Schacht
                body.Tube(0, 0.16, 0.02, depth - 0.03, 32);             // Nabe
                for (int i = 0; i < 4; i++)                             // Streben hinten
                {
                    var m = Matrix3D.Identity;
                    m.Scale(new Vector3D(0.3, 0.03, 0.02));
                    m.Translate(new Vector3D(0.3, 0, 0.012));
                    m.Rotate(new Quaternion(new Vector3D(0, 0, 1), 45 + 90 * i));
                    frame.Box(m);
                }
                const int bladeCount = 7;
                for (int i = 0; i < bladeCount; i++)
                {
                    var m = Matrix3D.Identity;
                    m.Scale(new Vector3D(0.27, 0.15, 0.012));
                    m.Rotate(new Quaternion(new Vector3D(1, 0, 0), 35));  // Anstellwinkel
                    m.Rotate(new Quaternion(new Vector3D(0, 0, 1), 12));  // leicht gesichelt
                    m.Translate(new Vector3D(0.3, 0, depth * 0.5));
                    m.Rotate(new Quaternion(new Vector3D(0, 0, 1), 360.0 * i / bladeCount));
                    blades.Box(m);
                }
                break;
            }
            case DeviceModelKind.Pump:
            {
                const double depth = PumpDepth;
                var unit = Matrix3D.Identity;
                unit.Scale(new Vector3D(w, h, s));
                frame.Transform = body.Transform = diffuser.Transform = unit;

                frame.Box(0, 0, 0.03, 0.9, 0.9, 0.06);                  // Montageplatte
                body.Tube(0, 0.48, 0.06, depth, 48);                    // Gehäuse
                diffuser.Tube(0.36, 0.46, depth, depth + 0.03, 48);     // Leuchtring
                frame.Tube(0, 0.34, depth, depth + 0.01, 40);           // Deckel/Logo-Fläche
                break;
            }
            case DeviceModelKind.Ram:
            {
                // Von unten: Kontakte, Platine, Kühlkörper, Lichtleiste (oberste 20 %).
                double d = 0.1 * s;
                contacts.Box(0, -0.46 * h, 0.01 * s, w * 0.96, 0.08 * h, 0.02 * s);
                frame.Box(0, -0.06 * h, 0.015 * s, w, 0.72 * h, 0.03 * s);
                body.Box(0, -0.06 * h, d / 2, w * 0.98, 0.7 * h, d);
                for (int i = 1; i < 8; i++) // Rillen im Kühlkörper
                    frame.Box((i / 8.0 - 0.5) * w * 0.9, -0.06 * h, d + 0.004 * s, 0.01 * w, 0.6 * h, 0.008 * s);
                diffuser.Box(0, 0.4 * h, 0.06 * s, w * 0.98, 0.2 * h, 0.12 * s);
                break;
            }
            case DeviceModelKind.Strip:
            {
                // Trägerband mit Silikonmantel; LEDs sitzen auf der Vorderseite.
                double d = Math.Max(0.12 * s, 0.004);
                frame.Box(0, 0, d * 0.25, w, h, d * 0.5);
                body.Box(0, 0, d * 0.75, w, h * 0.8, d * 0.5);
                break;
            }
            default:
            {
                double d = 0.04 * s;
                body.Box(0, 0, d / 2, w, h, d);
                double t = 0.04 * s;                                    // Rahmen
                frame.Box(0, h / 2 - t / 2, d + t / 2, w, t, t);
                frame.Box(0, -h / 2 + t / 2, d + t / 2, w, t, t);
                frame.Box(-w / 2 + t / 2, 0, d + t / 2, t, h - 2 * t, t);
                frame.Box(w / 2 - t / 2, 0, d + t / 2, t, h - 2 * t, t);
                break;
            }
        }

        AddMesh(group, frame, FrameMaterial);
        AddMesh(group, body, BodyMaterial);
        AddMesh(group, blades, BladeMaterial);
        AddMesh(group, diffuser, DiffuserMaterial);
        AddMesh(group, contacts, ContactMaterial);
        return group;
    }

    /// <summary>Höhe der Vorderseite an der Normposition (u, v) — dort wird eine LED aufgesetzt, damit sie auf
    /// Ring, Lichtleiste oder Nabe sitzt statt zu schweben oder darin zu versinken.</summary>
    public static double FrontZ(DeviceModelKind model, double u, double v, double w, double h)
    {
        double s = Math.Min(w, h);
        double r = Math.Sqrt((u - 0.5) * (u - 0.5) + (v - 0.5) * (v - 0.5));
        return model switch
        {
            DeviceModelKind.Fan => (r >= 0.44 || Math.Abs(u - 0.5) > 0.38 && Math.Abs(v - 0.5) > 0.38 ? FanDepth
                                   : r <= 0.16 ? FanDepth - 0.01 : FanDepth * 0.6) * s,
            DeviceModelKind.Pump => (r is >= 0.36 and <= 0.46 ? PumpDepth + 0.03
                                    : r < 0.36 ? PumpDepth + 0.01 : r <= 0.48 ? PumpDepth : 0.06) * s,
            DeviceModelKind.Ram => v <= 0.2 ? 0.12 * s : v >= 0.92 ? 0.02 * s : 0.1 * s,
            DeviceModelKind.Strip => Math.Max(0.12 * s, 0.004),
            _ => 0.04 * s
        };
    }

    public static void AddMesh(Model3DGroup group, MeshBuilder builder, Material material)
    {
        if (builder.Mesh.Positions.Count == 0) return;
        builder.Mesh.Freeze();
        group.Children.Add(new GeometryModel3D(builder.Mesh, material));
    }

    /// <summary>Leuchtendes Material (über Schwarz, damit die Helligkeit nicht vom Licht abhängt).</summary>
    public static Material Glow(Brush brush)
    {
        var m = new MaterialGroup();
        m.Children.Add(new DiffuseMaterial(Brushes.Black));
        m.Children.Add(new EmissiveMaterial(brush));
        return m;
    }

    private static Material CreateBodyMaterial(Color color)
    {
        var m = new MaterialGroup();
        m.Children.Add(new DiffuseMaterial(new SolidColorBrush(color)));
        m.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)), 30));
        m.Freeze();
        return m;
    }
}

/// <summary>Sammelt Quader und Ringe in einem Mesh; <see cref="Transform"/> wird auf alle Punkte angewandt.</summary>
internal sealed class MeshBuilder
{
    public readonly MeshGeometry3D Mesh = new();
    public Matrix3D Transform = Matrix3D.Identity;

    /// <summary>Viereck a-b-c-d, gegen den Uhrzeigersinn von außen gesehen (= Vorderseite).</summary>
    public void Quad(Point3D a, Point3D b, Point3D c, Point3D d)
    {
        int i = Mesh.Positions.Count;
        Mesh.Positions.Add(Transform.Transform(a));
        Mesh.Positions.Add(Transform.Transform(b));
        Mesh.Positions.Add(Transform.Transform(c));
        Mesh.Positions.Add(Transform.Transform(d));
        foreach (var t in new[] { i, i + 1, i + 2, i, i + 2, i + 3 }) Mesh.TriangleIndices.Add(t);
    }

    /// <summary>Achsparalleler Quader um (cx, cy, cz).</summary>
    public void Box(double cx, double cy, double cz, double sx, double sy, double sz)
    {
        var m = Matrix3D.Identity;
        m.Scale(new Vector3D(sx, sy, sz));
        m.Translate(new Vector3D(cx, cy, cz));
        Box(m);
    }

    /// <summary>Einheitswürfel (-0.5..0.5), mit <paramref name="local"/> skaliert/gedreht/verschoben.</summary>
    public void Box(Matrix3D local)
    {
        Point3D P(double x, double y, double z) => local.Transform(new Point3D(x, y, z));
        const double a = -0.5, b = 0.5;
        Quad(P(a, a, b), P(b, a, b), P(b, b, b), P(a, b, b)); // vorne (+z)
        Quad(P(a, a, a), P(a, b, a), P(b, b, a), P(b, a, a)); // hinten
        Quad(P(b, a, b), P(b, a, a), P(b, b, a), P(b, b, b)); // rechts
        Quad(P(a, a, a), P(a, a, b), P(a, b, b), P(a, b, a)); // links
        Quad(P(a, b, b), P(b, b, b), P(b, b, a), P(a, b, a)); // oben
        Quad(P(a, a, a), P(b, a, a), P(b, a, b), P(a, a, b)); // unten
    }

    /// <summary>Ring (bzw. Scheibe bei <paramref name="rIn"/> = 0) um die z-Achse von z0 bis z1.</summary>
    public void Tube(double rIn, double rOut, double z0, double z1, int segments)
    {
        for (int k = 0; k < segments; k++)
        {
            double a0 = 2 * Math.PI * k / segments, a1 = 2 * Math.PI * (k + 1) / segments;
            Point3D P(double r, double a, double z) => new(r * Math.Cos(a), r * Math.Sin(a), z);
            Quad(P(rIn, a0, z1), P(rOut, a0, z1), P(rOut, a1, z1), P(rIn, a1, z1)); // vorne
            Quad(P(rIn, a0, z0), P(rIn, a1, z0), P(rOut, a1, z0), P(rOut, a0, z0)); // hinten
            Quad(P(rOut, a0, z0), P(rOut, a1, z0), P(rOut, a1, z1), P(rOut, a0, z1)); // außen
            if (rIn > 0) Quad(P(rIn, a0, z0), P(rIn, a0, z1), P(rIn, a1, z1), P(rIn, a1, z0)); // innen
        }
    }
}
