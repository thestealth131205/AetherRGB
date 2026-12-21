using System.Windows.Media;
using System.Windows.Media.Media3D;
using AetherRGB.Core.Layout;

namespace AetherRGB.App;

/// <summary>Kulisse der 3D-Ansicht: ein PC-Gehäuse in Seitenansicht, durch dessen Glasseite man auf die Effekt-Fläche
/// schaut. Die Fläche ist die Mainboard-Wand (Tray); links liegt die Rückseite (Hecklüfter, I/O-Blende,
/// Slotblenden), rechts die Front, oben Deckel mit zwei Lüftern, unten die Netzteil-Abdeckung. Rückwand, Front,
/// Deckel und Netzteil-Abdeckung liegen außerhalb der Fläche, damit sie keine platzierten Geräte verdecken; auf der
/// Fläche selbst liegen nur flache Teile (Platine, Sockel, Slots) und die Grafikkarte, die deshalb halbtransparent
/// ist. Alles ist reine Deko ohne LEDs und hängt nicht von den erkannten Geräten ab.
/// Koordinaten wie in <see cref="EffectsView"/>: Fläche w × h mittig auf z = 0, x nach rechts, y nach oben, z zur
/// Glasseite.</summary>
internal static class PcCase3D
{
    /// <summary>Innentiefe des Gehäuses (Tray bis Glas), relativ zur Flächenhöhe.</summary>
    public const double DepthFactor = 0.55;
    private const double Wall = 0.03, ShroudFactor = 0.2;

    private static readonly Material CaseMaterial = Metal(Color.FromRgb(0x1A, 0x1B, 0x21));
    private static readonly Material TrayMaterial = Metal(Color.FromRgb(0x14, 0x15, 0x1A));
    private static readonly Material VentMaterial = Metal(Color.FromRgb(0x0A, 0x0A, 0x0D));
    private static readonly Material PcbMaterial = Metal(Color.FromRgb(0x1C, 0x22, 0x2A));
    private static readonly Material HeatsinkMaterial = Metal(Color.FromRgb(0x4A, 0x4E, 0x58));
    private static readonly Material SocketMaterial = Metal(Color.FromRgb(0x8C, 0x8F, 0x98));
    private static readonly Material SlotMaterial = Metal(Color.FromRgb(0x2E, 0x31, 0x3A));
    private static readonly Material BracketMaterial = Metal(Color.FromRgb(0x5A, 0x5D, 0x66));
    private static readonly Material GpuMaterial = Translucent(Color.FromArgb(0xB0, 0x26, 0x28, 0x30));
    private static readonly Material GpuAccentMaterial = Translucent(Color.FromArgb(0xB0, 0x50, 0x54, 0x60));
    private static readonly Material GlassMaterial = Translucent(Color.FromArgb(0x16, 0x9A, 0xA8, 0xC8));

    /// <summary>Baut das Gehäuse für eine Fläche von <paramref name="w"/> × <paramref name="h"/>. <c>Opaque</c> gehört
    /// vor die Gerätemodelle in die Szene, <c>Transparent</c> (Grafikkarte, Glas) danach — WPF sortiert
    /// durchsichtige Flächen nicht selbst, was nach ihnen gezeichnet wird, wäre sonst dahinter unsichtbar.</summary>
    public static (Model3DGroup Opaque, Model3DGroup Transparent) Build(double w, double h)
    {
        double d = DepthFactor * h;
        double shroud = ShroudFactor * h;
        double topFan = Math.Min(0.85 * d, 0.36 * h);
        double topGap = topFan * 0.25 + 0.02;               // Platz für die Deckellüfter über der Fläche
        double left = -w / 2 - Wall, right = w / 2 + Wall;  // Innenkante Rückwand / Front
        double bottom = -h / 2 - shroud, top = h / 2 + topGap;

        var opaque = new Model3DGroup();
        var transparent = new Model3DGroup();
        var tray = new MeshBuilder();
        var shell = new MeshBuilder();
        var vents = new MeshBuilder();
        var brackets = new MeshBuilder();

        // Tray hinter der Fläche, über die ganze Gehäusegröße.
        tray.Box(0, (top + bottom) / 2, -0.031, right - left + 2 * Wall, top - bottom + 2 * Wall, 0.06);

        // Rückwand (links), Front (rechts), Deckel, Boden.
        shell.Box(left - Wall / 2, (top + bottom) / 2, d / 2, Wall, top - bottom + 2 * Wall, d + 0.02);
        shell.Box(right + Wall / 2, (top + bottom) / 2, d / 2, Wall * 1.4, top - bottom + 2 * Wall, d + 0.02);
        shell.Box(0, top + Wall / 2, d / 2, right - left + 2 * Wall, Wall, d + 0.02);
        shell.Box(0, bottom - Wall / 2, d / 2, right - left + 2 * Wall, Wall, d + 0.02);
        foreach (double fx in new[] { left + 0.12, right - 0.12 })   // Füße
            shell.Box(fx, bottom - Wall - 0.02, d / 2, 0.14, 0.04, d * 0.8);

        // Lüftungsschlitze: Front (Außenseite) und Deckel (Oberseite).
        for (double y = bottom + 0.06; y < top - 0.04; y += 0.045)
            vents.Box(right + Wall * 1.2 + 0.002, y, d / 2, 0.004, 0.018, d * 0.7);
        for (double x = left + 0.1; x < right - 0.1; x += 0.06)
            vents.Box(x, top + Wall + 0.001, d / 2, 0.025, 0.004, d * 0.7);

        // Netzteil-Abdeckung unter der Fläche, mit Lüftungsschlitzen oben und einer Kante zur Glasseite.
        shell.Box(0, bottom + shroud / 2, d / 2, right - left, shroud, d);
        for (double x = left + 0.08; x < right - 0.3; x += 0.05)
            vents.Box(x, -h / 2 + 0.001, d * 0.55, 0.02, 0.004, d * 0.6);
        vents.Box(0, bottom + shroud * 0.55, d + 0.001, (right - left) * 0.9, 0.006, 0.004);

        // Slotblenden an der Rückwand (Höhe der PCIe-Slots, siehe Mainboard).
        var board = BoardRect(w, h);
        for (int i = 0; i < 7; i++)
        {
            double y = board.Top - (0.56 + i * 0.075) * board.Height;
            if (y < -h / 2 + 0.02) break;
            brackets.Box(left + 0.006, y, d * 0.4, 0.012, 0.05 * h, d * 0.5);
        }

        DeviceModels3D.AddMesh(opaque, tray, TrayMaterial);
        DeviceModels3D.AddMesh(opaque, shell, CaseMaterial);
        DeviceModels3D.AddMesh(opaque, vents, VentMaterial);
        DeviceModels3D.AddMesh(opaque, brackets, BracketMaterial);

        // Hecklüfter an der Rückwand, bläst nach links raus (Vorderseite zeigt ins Gehäuse = +x).
        double rearFan = Math.Min(0.8 * d, 0.4 * h);
        opaque.Children.Add(StaticFan(rearFan, Matrix(new Vector3D(0, 1, 0), 90,
            new Vector3D(left, board.Top - rearFan / 2 - 0.04 * h, d / 2))));

        // Zwei Deckellüfter, hängen vom Deckel nach unten (Vorderseite zeigt nach unten = −y).
        foreach (double fx in new[] { 0.0, topFan + 0.06 })
            opaque.Children.Add(StaticFan(topFan, Matrix(new Vector3D(1, 0, 0), 90,
                new Vector3D(fx, top, d / 2))));

        AddMainboard(opaque, transparent, board, h, left);

        // Glasseite mit schwarzem Rand.
        var glass = new MeshBuilder();
        glass.Box(0, (top + bottom) / 2, d + 0.004, right - left + 2 * Wall, top - bottom + 2 * Wall, 0.006);
        DeviceModels3D.AddMesh(transparent, glass, GlassMaterial);
        var glassFrame = new MeshBuilder();
        double gw = right - left + 2 * Wall, gh = top - bottom + 2 * Wall, gy = (top + bottom) / 2, e = 0.025;
        glassFrame.Box(0, gy + gh / 2 - e / 2, d + 0.008, gw, e, 0.004);
        glassFrame.Box(0, gy - gh / 2 + e / 2, d + 0.008, gw, e, 0.004);
        glassFrame.Box(-gw / 2 + e / 2, gy, d + 0.008, e, gh - 2 * e, 0.004);
        glassFrame.Box(gw / 2 - e / 2, gy, d + 0.008, e, gh - 2 * e, 0.004);
        DeviceModels3D.AddMesh(transparent, glassFrame, VentMaterial);

        opaque.Freeze();
        transparent.Freeze();
        return (opaque, transparent);
    }

    /// <summary>Mittelpunkt der Gehäusehöhe — die Kamera schaut dorthin statt auf die Flächenmitte.</summary>
    public static double CenterY(double h)
    {
        double d = DepthFactor * h, topFan = Math.Min(0.85 * d, 0.36 * h);
        return (topFan * 0.25 + 0.02 - ShroudFactor * h) / 2;
    }

    private readonly record struct Rect3(double Left, double Top, double Width, double Height)
    {
        /// <summary>Punkt im Rechteck: fx von links (Rückseite), fy von oben, beides 0..1.</summary>
        public (double X, double Y) At(double fx, double fy) => (Left + fx * Width, Top - fy * Height);
    }

    /// <summary>ATX-Platine (244 × 305 mm) oben links an der Rückseite, fast so hoch wie die Fläche.</summary>
    private static Rect3 BoardRect(double w, double h)
    {
        double bh = 0.94 * h, bw = bh * 244 / 305;
        return new Rect3(-w / 2 + 0.04 * h, h / 2 - 0.03 * h, bw, bh);
    }

    private static void AddMainboard(Model3DGroup opaque, Model3DGroup transparent, Rect3 b, double h, double caseLeft)
    {
        var pcb = new MeshBuilder();
        var heatsink = new MeshBuilder();
        var socket = new MeshBuilder();
        var slots = new MeshBuilder();
        const double pcbZ = 0.012, pcbD = 0.008, onBoard = pcbZ + pcbD / 2;

        // Bauteil von (fx0, fy0) bis (fx1, fy1) auf der Platine, ragt depth aus ihr heraus.
        void Part(MeshBuilder mb, double fx0, double fy0, double fx1, double fy1, double depth)
        {
            var (x0, y0) = b.At(fx0, fy0);
            var (x1, y1) = b.At(fx1, fy1);
            mb.Box((x0 + x1) / 2, (y0 + y1) / 2, onBoard + depth / 2, x1 - x0, y0 - y1, depth);
        }

        pcb.Box(b.Left + b.Width / 2, b.Top - b.Height / 2, pcbZ, b.Width, b.Height, pcbD);

        Part(heatsink, 0.00, 0.02, 0.14, 0.36, 0.06);   // I/O-Abdeckung
        Part(heatsink, 0.18, 0.03, 0.56, 0.11, 0.04);   // Spannungswandler oben
        Part(heatsink, 0.15, 0.13, 0.23, 0.40, 0.04);   // Spannungswandler links
        Part(heatsink, 0.68, 0.68, 0.90, 0.86, 0.03);   // Chipsatz
        Part(heatsink, 0.10, 0.63, 0.58, 0.67, 0.015);  // M.2-Kühler
        Part(heatsink, 0.10, 0.79, 0.58, 0.83, 0.015);  // zweiter M.2-Kühler

        Part(socket, 0.32, 0.17, 0.52, 0.33, 0.012);    // CPU-Sockel
        Part(slots, 0.36, 0.20, 0.48, 0.30, 0.016);     // Sockelrahmen innen

        foreach (double fx in new[] { 0.64, 0.68, 0.74, 0.78 })  // vier RAM-Slots
            Part(slots, fx, 0.05, fx + 0.022, 0.50, 0.02);
        Part(slots, 0.92, 0.28, 0.97, 0.46, 0.03);      // 24-Pin-Stecker
        Part(slots, 0.24, 0.00, 0.30, 0.025, 0.025);    // CPU-Stromstecker
        foreach (double fy in new[] { 0.56, 0.71, 0.86 })        // PCIe-Slots
            Part(slots, 0.04, fy, 0.62, fy + 0.018, 0.02);

        DeviceModels3D.AddMesh(opaque, pcb, PcbMaterial);
        DeviceModels3D.AddMesh(opaque, heatsink, HeatsinkMaterial);
        DeviceModels3D.AddMesh(opaque, socket, SocketMaterial);
        DeviceModels3D.AddMesh(opaque, slots, SlotMaterial);

        // Grafikkarte im oberen PCIe-Slot: ragt bis zur Rückwand und weit Richtung Glas. Halbtransparent, damit
        // dahinter platzierte Geräte (Streifen, Lüfter) sichtbar bleiben.
        var (_, slotY) = b.At(0, 0.56);
        double gpuLen = 1.25 * b.Width, gpuThick = 0.1 * h, gpuDepth = 0.28 * h;
        double gx0 = caseLeft, gx1 = b.Left + gpuLen;
        var gpu = new MeshBuilder();
        var accent = new MeshBuilder();
        gpu.Box((gx0 + gx1) / 2, slotY - gpuThick / 2, 0.03 + gpuDepth / 2, gx1 - gx0, gpuThick, gpuDepth);
        accent.Box((gx0 + gx1) / 2 + 0.02, slotY - gpuThick * 0.5, 0.03 + gpuDepth + 0.002,
            (gx1 - gx0) * 0.8, gpuThick * 0.25, 0.004);   // Zierleiste auf der Kante zur Glasseite
        DeviceModels3D.AddMesh(transparent, gpu, GpuMaterial);
        DeviceModels3D.AddMesh(transparent, accent, GpuAccentMaterial);
    }

    /// <summary>Gehäuselüfter ohne LEDs (dasselbe Modell wie im LED-Editor), Größe s × s.</summary>
    private static Model3DGroup StaticFan(double s, Matrix3D place)
    {
        var fan = DeviceModels3D.BuildBody(DeviceModelKind.Fan, s, s);
        fan.Transform = new MatrixTransform3D(place);
        return fan;
    }

    private static Matrix3D Matrix(Vector3D axis, double angle, Vector3D offset)
    {
        var m = Matrix3D.Identity;
        m.Rotate(new Quaternion(axis, angle));
        m.Translate(offset);
        return m;
    }

    private static Material Metal(Color color)
    {
        var m = new MaterialGroup();
        m.Children.Add(new DiffuseMaterial(new SolidColorBrush(color)));
        m.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), 25));
        m.Freeze();
        return m;
    }

    private static Material Translucent(Color color)
    {
        var m = new MaterialGroup();
        m.Children.Add(new DiffuseMaterial(new SolidColorBrush(color)));
        m.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), 60));
        m.Freeze();
        return m;
    }
}
