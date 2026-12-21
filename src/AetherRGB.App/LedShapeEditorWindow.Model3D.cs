using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using AetherRGB.Core.Layout;

namespace AetherRGB.App;

/// <summary>Anordnung "3D-Gerät": das gewählte fertige Modell (<see cref="DeviceModels3D"/>) steht drehbar im Editor,
/// die LEDs werden per Klick direkt auf seine Oberfläche gesetzt. Gespeichert wird nur die Lage auf der Vorderseite
/// (u, v im <see cref="LedShape.ModelGrid"/>-Raster) — die Tiefe ergibt sich beim Anzeigen wieder aus dem Modell.</summary>
public partial class LedShapeEditorWindow
{
    private const double ModelDefaultYaw = -12, ModelDefaultPitch = 10, ModelDefaultDistance = 3.2;
    /// <summary>Größte Kante des Modells im Editor (3D-Einheiten).</summary>
    private const double ModelSpan = 2.0;

    private readonly List<LedPoint> _modelPoints = new();
    private readonly Dictionary<GeometryModel3D, int> _ledModels = new();
    private Model3DGroup? _modelBody;
    private double _modelW = ModelSpan, _modelH = ModelSpan;
    private double _modelYaw = ModelDefaultYaw, _modelPitch = ModelDefaultPitch, _modelDistance = ModelDefaultDistance;
    private bool _modelDrawing, _modelRotating, _modelRotated;
    private Point _modelRotateLast;

    private DeviceModelKind SelectedModel =>
        ModelCombo.SelectedItem is ComboBoxItem { Tag: DeviceModelKind m } ? m : DeviceModelKind.Fan;

    private void InitModelCombo(DeviceModelKind selected)
    {
        foreach (var model in DeviceModelCatalog.All)
        {
            var entry = new ComboBoxItem { Content = DeviceModelCatalog.DisplayName(model), Tag = model };
            ModelCombo.Items.Add(entry);
            if (model == selected) ModelCombo.SelectedItem = entry;
        }
    }

    /// <summary>Anderes Gerät gewählt — die bisherigen Punkte passen nicht mehr zu dessen Form, daher die gleiche
    /// Anzahl LEDs gleichmäßig auf der neuen Leuchtfläche verteilen (lässt sich danach anpassen).</summary>
    private void OnModelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        int count = _modelPoints.Count > 0 ? _modelPoints.Count : PresetCount;
        _modelPoints.Clear();
        _modelPoints.AddRange(DeviceModelCatalog.SuggestPoints(SelectedModel, count));
        Redraw();
    }

    private void OnDistributeClick(object sender, RoutedEventArgs e)
    {
        _modelPoints.Clear();
        _modelPoints.AddRange(DeviceModelCatalog.SuggestPoints(SelectedModel, PresetCount));
        Redraw();
    }

    // ===================== Darstellung =====================

    private void RedrawModel()
    {
        var model = SelectedModel;
        double aspect = DeviceModelCatalog.AspectRatio(model);
        (_modelW, _modelH) = aspect >= 1 ? (ModelSpan, ModelSpan / aspect) : (ModelSpan * aspect, ModelSpan);

        var group = new Model3DGroup();
        _modelBody = DeviceModels3D.BuildBody(model, _modelW, _modelH);
        group.Children.Add(_modelBody);

        _ledModels.Clear();
        double size = ModelLedSize(), depth = size * 0.4;
        for (int i = 0; i < _modelPoints.Count; i++)
        {
            var (u, v) = ToUv(_modelPoints[i]);
            var mesh = new MeshBuilder();
            mesh.Box((u - 0.5) * _modelW, (0.5 - v) * _modelH,
                DeviceModels3D.FrontZ(model, u, v, _modelW, _modelH) + depth / 2, size, size, depth);
            var brush = i == 0 ? FirstFill : i == _modelPoints.Count - 1 ? LastFill : CellFill;
            var led = new GeometryModel3D(mesh.Mesh, DeviceModels3D.Glow(brush));
            _ledModels[led] = i;
            group.Children.Add(led);
        }

        ModelScene.Content = group;
        UpdateModelCamera();

        int count = _modelPoints.Count;
        CountText.Text = $"{count} LED(s)" + (_reportedCount > 0 && count != _reportedCount ? $" — Gerät meldet {_reportedCount}" : "");
    }

    /// <summary>Würfelgröße der LEDs: etwas kleiner als der mittlere Abstand zur Nachbar-LED, damit sich dichte
    /// Streifen nicht überlappen und einzelne LEDs trotzdem gut anklickbar bleiben.</summary>
    private double ModelLedSize()
    {
        double max = 0.035 * ModelSpan, min = 0.012 * ModelSpan;
        if (_modelPoints.Count < 2) return max;
        double gap = 0;
        for (int i = 1; i < _modelPoints.Count; i++)
        {
            var (u0, v0) = ToUv(_modelPoints[i - 1]);
            var (u1, v1) = ToUv(_modelPoints[i]);
            gap += Math.Sqrt(Math.Pow((u1 - u0) * _modelW, 2) + Math.Pow((v1 - v0) * _modelH, 2));
        }
        return Math.Clamp(gap / (_modelPoints.Count - 1) * 0.75, min, max);
    }

    private static (double U, double V) ToUv(LedPoint p) =>
        ((p.X + 0.5) / LedShape.ModelGrid, (p.Y + 0.5) / LedShape.ModelGrid);

    private void UpdateModelCamera()
    {
        double yaw = _modelYaw * Math.PI / 180, pitch = _modelPitch * Math.PI / 180;
        var target = new Point3D(0, 0, 0.1);
        var pos = new Point3D(
            target.X + _modelDistance * Math.Cos(pitch) * Math.Sin(yaw),
            target.Y + _modelDistance * Math.Sin(pitch),
            target.Z + _modelDistance * Math.Cos(pitch) * Math.Cos(yaw));
        ModelCamera.Position = pos;
        ModelCamera.LookDirection = target - pos;
    }

    // ===================== Maus =====================

    /// <summary>Nächstgelegener Treffer unter dem Mauszeiger: eine LED (Index) oder das Gerät selbst (Punkt auf
    /// der Oberfläche, in Modellkoordinaten — das Modell hat keine eigene Transformation).</summary>
    private (int LedIndex, Point3D? BodyPoint) ModelHitAt(Point p)
    {
        int ledIndex = -1;
        Point3D? bodyPoint = null;
        VisualTreeHelper.HitTest(ModelViewport, null, result =>
        {
            if (result is not RayMeshGeometry3DHitTestResult hit) return HitTestResultBehavior.Continue;
            if (hit.ModelHit is GeometryModel3D model && _ledModels.TryGetValue(model, out int index)) ledIndex = index;
            else if (_modelBody?.Children.Contains(hit.ModelHit) == true) bodyPoint = hit.PointHit;
            else return HitTestResultBehavior.Continue;
            return HitTestResultBehavior.Stop;
        }, new PointHitTestParameters(p));
        return (ledIndex, bodyPoint);
    }

    private LedPoint ToModelPoint(Point3D p) =>
        LedShape.ToModelPoint(p.X / _modelW + 0.5, 0.5 - p.Y / _modelH);

    private void OnModelLeftDown(object sender, MouseButtonEventArgs e)
    {
        var (ledIndex, bodyPoint) = ModelHitAt(e.GetPosition(ModelViewport));
        if (ledIndex >= 0)
        {
            // Vorhandene LED angetippt → am echten Gerät aufleuchten lassen, nichts hinzufügen.
            TapIdentify(ledIndex);
            return;
        }
        if (bodyPoint is not { } point) return;

        _modelDrawing = true;
        ModelHost.CaptureMouse();
        AddModelPoint(ToModelPoint(point));
    }

    private void OnModelLeftUp(object sender, MouseButtonEventArgs e)
    {
        _modelDrawing = false;
        if (!_modelRotating) ModelHost.ReleaseMouseCapture();
    }

    private void OnModelRightDown(object sender, MouseButtonEventArgs e)
    {
        _modelRotating = true;
        _modelRotated = false;
        _modelRotateLast = e.GetPosition(ModelHost);
        ModelHost.CaptureMouse();
    }

    /// <summary>Rechte Maustaste ohne Ziehen = LED unter dem Zeiger entfernen; mit Ziehen wurde nur gedreht.</summary>
    private void OnModelRightUp(object sender, MouseButtonEventArgs e)
    {
        bool rotated = _modelRotated;
        _modelRotating = false;
        if (!_modelDrawing) ModelHost.ReleaseMouseCapture();
        if (rotated) return;

        var (ledIndex, _) = ModelHitAt(e.GetPosition(ModelViewport));
        if (ledIndex < 0) return;
        _modelPoints.RemoveAt(ledIndex);
        Redraw();
    }

    private void OnModelMouseMove(object sender, MouseEventArgs e)
    {
        if (_modelRotating)
        {
            var p = e.GetPosition(ModelHost);
            if (!_modelRotated && (p - _modelRotateLast).Length < 4) return;
            _modelRotated = true;
            _modelYaw -= (p.X - _modelRotateLast.X) * 0.4;
            _modelPitch = Math.Clamp(_modelPitch + (p.Y - _modelRotateLast.Y) * 0.4, -85, 85);
            _modelRotateLast = p;
            UpdateModelCamera();
            return;
        }

        var (ledIndex, bodyPoint) = ModelHitAt(e.GetPosition(ModelViewport));
        HoverText.Text = ledIndex >= 0 ? $"LED {ledIndex + 1}" : "";

        // Entlangziehen setzt LEDs in festem Mindestabstand — für dichte Streifen eher "Gleichmäßig verteilen".
        if (!_modelDrawing || bodyPoint is not { } point || _modelPoints.Count == 0) return;
        var (u0, v0) = ToUv(_modelPoints[^1]);
        var (u1, v1) = ToUv(ToModelPoint(point));
        double dist = Math.Sqrt(Math.Pow((u1 - u0) * _modelW, 2) + Math.Pow((v1 - v0) * _modelH, 2));
        if (dist >= 0.03 * ModelSpan) AddModelPoint(ToModelPoint(point));
    }

    private void OnModelMouseWheel(object sender, MouseWheelEventArgs e)
    {
        _modelDistance = Math.Clamp(_modelDistance * (e.Delta > 0 ? 0.9 : 1.1), 1.2, 8);
        UpdateModelCamera();
    }

    private void AddModelPoint(LedPoint point)
    {
        if (_modelPoints.Contains(point)) return;
        _modelPoints.Add(point);
        Redraw();
        TapIdentify(_modelPoints.Count - 1);
    }
}
