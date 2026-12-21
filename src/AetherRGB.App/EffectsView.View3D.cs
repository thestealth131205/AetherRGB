using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using AetherRGB.Core.Layout;

namespace AetherRGB.App;

/// <summary>2D/3D-Schalter der Effekt-Fläche. In 3D schaut man durch die Glasseite in ein PC-Gehäuse
/// (<see cref="PcCase3D"/>, Rückseite links, Front rechts); die Live-Vorschau des Effekts liegt als Textur auf der
/// Mainboard-Wand, davor steht jedes platzierte Gerät als eigenes 3D-Modell (<see cref="DeviceModels3D"/>) — das im
/// LED-Editor gewählte 3D-Gerät, sonst passend zur LED-Form. Die LEDs der Modelle
/// teilen sich die Pinsel mit den 2D-Kacheln und leuchten dadurch live in der Farbe, die an die echte LED geht.
/// Die Kamera kreist per Maus um die Szene; bearbeitet (Geräte ziehen, drehen, auswählen) wird weiterhin in 2D.</summary>
public partial class EffectsView
{
    private const double DefaultYaw = 28, DefaultPitch = 14, DefaultDistance = 3.4;
    /// <summary>Breite der Wand in 3D-Einheiten; die Höhe folgt dem Seitenverhältnis der Fläche.</summary>
    private const double WallWidth = 2.0;

    private double _yaw = DefaultYaw, _pitch = DefaultPitch, _distance = DefaultDistance;
    private Point _orbitStart;
    private bool _orbiting;
    private GeometryModel3D? _surfaceModel;
    private Model3DGroup? _caseOpaque, _caseTransparent;
    private double _cameraTargetY;
    private readonly Dictionary<DeviceVisual, Model3DGroup> _deviceModels = new();

    private void OnView2DClick(object sender, RoutedEventArgs e) => SetView3D(false, save: true);
    private void OnView3DClick(object sender, RoutedEventArgs e) => SetView3D(true, save: true);

    private void SetView3D(bool on, bool save)
    {
        View2DButton.Tag = on ? null : "Active";
        View3DButton.Tag = on ? "Active" : null;
        bool changed = _scenes.View3D != on;
        _scenes.View3D = on;
        if (on) Rebuild3DModel();
        else Clear3DDevices();
        View3DHost.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (changed && save) SaveScenes();
    }

    /// <summary>Baut Mainboard-Wand, Gehäuse und alle Gerätemodelle passend zur aktuellen Fläche neu.</summary>
    private void Rebuild3DModel()
    {
        double canvasW = SurfaceRoot.Width > 0 ? SurfaceRoot.Width : 1600;
        double canvasH = SurfaceRoot.Height > 0 ? SurfaceRoot.Height : 800;
        double w = WallWidth, h = WallWidth * canvasH / canvasW;

        if (_surfaceModel != null) Scene3D.Children.Remove(_surfaceModel);
        if (_caseOpaque != null) Scene3D.Children.Remove(_caseOpaque);
        if (_caseTransparent != null) Scene3D.Children.Remove(_caseTransparent);

        // Mainboard-Wand: nur die Effekt-Vorschau (ohne die flachen 2D-Geräte), etwas gedimmt, damit die Geräte davor
        // hervortreten. Emissive über Schwarz, damit die Helligkeit nicht vom Licht abhängt.
        var surfaceBrush = new ImageBrush(_preview) { Stretch = Stretch.Fill, Opacity = 0.7 };
        var front = new MaterialGroup();
        front.Children.Add(new DiffuseMaterial(Brushes.Black));
        front.Children.Add(new EmissiveMaterial(surfaceBrush));

        var plane = new MeshGeometry3D
        {
            Positions = { new(-w / 2, h / 2, 0), new(w / 2, h / 2, 0), new(w / 2, -h / 2, 0), new(-w / 2, -h / 2, 0) },
            TextureCoordinates = { new(0, 0), new(1, 0), new(1, 1), new(0, 1) },
            TriangleIndices = { 0, 3, 2, 0, 2, 1 },
        };
        _surfaceModel = new GeometryModel3D(plane, front);

        (_caseOpaque, _caseTransparent) = PcCase3D.Build(w, h);
        _cameraTargetY = PcCase3D.CenterY(h);

        Scene3D.Children.Add(_surfaceModel);
        Scene3D.Children.Add(_caseOpaque);
        Scene3D.Children.Add(_caseTransparent);

        Clear3DDevices();
        foreach (var visual in _visuals) Update3DDevice(visual);
        UpdateCamera();
    }

    private void Clear3DDevices()
    {
        foreach (var model in _deviceModels.Values) Scene3D.Children.Remove(model);
        _deviceModels.Clear();
    }

    /// <summary>Gerät neu gebaut/verschoben/umgeformt — sein Modell ersetzen (nur wenn die 3D-Ansicht offen ist).</summary>
    private void Update3DDevice(DeviceVisual visual)
    {
        if (!_scenes.View3D || _scene is null) return;
        Remove3DDevice(visual);
        var model = BuildDeviceModel(visual, WallWidth / _scene.CanvasWidth);
        if (model is null) return;
        _deviceModels[visual] = model;
        Scene3D.Children.Add(model);
        // Grafikkarte und Glas sind durchsichtig und müssen nach allen Geräten gezeichnet werden.
        if (_caseTransparent != null && Scene3D.Children.Remove(_caseTransparent)) Scene3D.Children.Add(_caseTransparent);
    }

    private void Remove3DDevice(DeviceVisual visual)
    {
        if (!_deviceModels.Remove(visual, out var old)) return;
        Scene3D.Children.Remove(old);
    }

    // ===================== Gerätemodelle =====================

    /// <summary>Ein Gerät als 3D-Modell. Lokales System: Ursprung in der Gerätemitte auf der Wand, x nach rechts,
    /// y nach oben, z aus der Wand heraus; <paramref name="k"/> rechnet Fläche-Pixel in 3D-Einheiten um.
    /// Im LED-Editor auf ein 3D-Gerät gesetzte LEDs bekommen genau dieses Modell; ältere Formen eine passende
    /// Entsprechung (Ring → Lüfter, Linie → Streifen, frei → Platte), nur der Rahmen ist ein eigener Sonderfall.</summary>
    private Model3DGroup? BuildDeviceModel(DeviceVisual visual, double k)
    {
        var item = visual.Item;
        var shape = visual.Shape;
        var positions = shape.ComputeNormalizedPositions();
        if (positions.Count == 0) return null;

        double w = item.Width * k, h = item.Height * k;
        var (tileW, tileH) = visual.LedTileSize();
        tileW *= k; tileH *= k;
        double tile = Math.Min(tileW, tileH);

        Model3DGroup group;
        Func<double, double, double> ledZ;
        double ledSize = tile * 0.85, ledDepth = tile * 0.35;

        DeviceModelKind? model = shape.Kind switch
        {
            LedShapeKind.Model => shape.Model,
            LedShapeKind.Circle => DeviceModelKind.Fan,
            LedShapeKind.Custom => DeviceModelKind.Panel,
            _ => null
        };

        if (model is { } m)
        {
            group = DeviceModels3D.BuildBody(m, w, h);
            ledZ = (u, v) => DeviceModels3D.FrontZ(m, u, v, w, h);
            if (m == DeviceModelKind.Fan) ledDepth = 0.03 * Math.Min(w, h);
        }
        else if (shape.Kind == LedShapeKind.Line)
        {
            // LED-Streifen: schmales Trägerband, die LED-Chips quadratisch darauf.
            group = new Model3DGroup();
            var body = new MeshBuilder();
            double bandH = Math.Min(h, ledSize * 1.6), bandD = Math.Max(ledSize * 0.3, 0.004);
            body.Box(0, 0, bandD / 2, w, bandH, bandD);
            DeviceModels3D.AddMesh(group, body, DeviceModels3D.BodyMaterial);
            ledZ = (_, _) => bandD;
        }
        else
        {
            // Rahmen/Leiste: vier Stege, auf denen die LEDs entlang der Kante sitzen.
            group = new Model3DGroup();
            var frame = new MeshBuilder();
            double t = tile * 1.4, d = Math.Max(t * 0.5, 0.004);
            frame.Box(0, h / 2, d / 2, w + t, t, d);
            frame.Box(0, -h / 2, d / 2, w + t, t, d);
            frame.Box(-w / 2, 0, d / 2, t, h - t, d);
            frame.Box(w / 2, 0, d / 2, t, h - t, d);
            DeviceModels3D.AddMesh(group, frame, DeviceModels3D.FrameMaterial);
            ledZ = (_, _) => d;
        }

        // LEDs: je ein Würfel mit dem Live-Pinsel der passenden 2D-Kachel als Leuchtfarbe.
        var brushes = visual.LedBrushes;
        for (int i = 0; i < positions.Count && i < brushes.Count; i++)
        {
            var pos = positions[item.ReverseLeds ? positions.Count - 1 - i : i];
            var led = new MeshBuilder();
            led.Box((pos.U - 0.5) * w, (0.5 - pos.V) * h, ledZ(pos.U, pos.V) + ledDepth / 2, ledSize, ledSize, ledDepth);
            var material = visual.IsOnline ? DeviceModels3D.Glow(brushes[i]) : DeviceModels3D.OfflineLedMaterial;
            group.Children.Add(new GeometryModel3D(led.Mesh, material));
        }

        // Auf die Wand setzen: 2D dreht im Uhrzeigersinn bei y nach unten, in 3D (y nach oben) also um -Winkel.
        double canvasW = _scene!.CanvasWidth, canvasH = _scene.CanvasHeight;
        var place = Matrix3D.Identity;
        place.Rotate(new Quaternion(new Vector3D(0, 0, 1), -item.RotationDegrees));
        place.Translate(new Vector3D((item.CenterX - canvasW / 2) * k, (canvasH / 2 - item.CenterY) * k, 0.003));
        group.Transform = new MatrixTransform3D(place);
        return group;
    }

    // ===================== Kamera =====================

    private void UpdateCamera()
    {
        double yaw = _yaw * Math.PI / 180, pitch = _pitch * Math.PI / 180;
        // Kreist um die Gehäusemitte etwas vor der Mainboard-Wand.
        var target = new Point3D(0, _cameraTargetY, 0.15);
        var offset = new Vector3D(
            _distance * Math.Cos(pitch) * Math.Sin(yaw),
            _distance * Math.Sin(pitch),
            _distance * Math.Cos(pitch) * Math.Cos(yaw));
        Camera3D.Position = target + offset;
        Camera3D.LookDirection = -offset;
    }

    private void On3DMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            _yaw = DefaultYaw; _pitch = DefaultPitch; _distance = DefaultDistance;
            UpdateCamera();
            return;
        }
        _orbiting = true;
        _orbitStart = e.GetPosition(View3DHost);
        View3DHost.CaptureMouse();
    }

    private void On3DMouseMove(object sender, MouseEventArgs e)
    {
        if (!_orbiting) return;
        var p = e.GetPosition(View3DHost);
        _yaw -= (p.X - _orbitStart.X) * 0.4;
        _pitch = Math.Clamp(_pitch + (p.Y - _orbitStart.Y) * 0.4, -85, 85);
        _orbitStart = p;
        UpdateCamera();
    }

    private void On3DMouseUp(object sender, MouseButtonEventArgs e)
    {
        _orbiting = false;
        View3DHost.ReleaseMouseCapture();
    }

    private void On3DMouseWheel(object sender, MouseWheelEventArgs e)
    {
        _distance = Math.Clamp(_distance * (e.Delta > 0 ? 0.9 : 1.1), 1.2, 8);
        UpdateCamera();
    }

    /// <summary>Gerät aus der Liste in die 3D-Ansicht gezogen → zurück auf 2D, damit es dort abgelegt werden kann.</summary>
    private void On3DDragEnter(object sender, DragEventArgs e) => SetView3D(false, save: true);
}
