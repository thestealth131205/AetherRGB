using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using AetherRGB.Core.Devices;
using AetherRGB.Core.Effects;
using AetherRGB.Core.Layout;

namespace AetherRGB.App;

/// <summary>Legt die physische LED-Anordnung eines Geräts fest: Schnur, Kreis, Quadrat, frei auf einer
/// 100x100-Pixelmatrix gezeichnet oder auf ein fertiges 3D-Gerät gesetzt (Klickreihenfolge = LED-Reihenfolge,
/// siehe <c>LedShapeEditorWindow.Model3D.cs</c>). Gespeichert wird nur Form + Anzahl,
/// nie die Position auf der Matrix — siehe <see cref="LedShape.FromPoints"/>.</summary>
public partial class LedShapeEditorWindow : Window
{
    private const int N = LedShape.MatrixSize;
    private const double Cell = 6;

    private readonly List<LedPoint> _customPoints = new();
    private readonly int _reportedCount;
    private readonly CanvasEffectEngine? _engine;
    private readonly string? _deviceId;
    private readonly int _zoneIndex;
    private bool _drawing;
    private bool _initializing = true;
    private int _gridSize = 4;
    private Line? _previewLine;

    private static readonly Brush CellFill = new SolidColorBrush(Color.FromRgb(0x7C, 0x5C, 0xFF));
    private static readonly Brush FirstFill = new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
    private static readonly Brush LastFill = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
    private static readonly Brush GridMinor = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
    private static readonly Brush GridMajor = new SolidColorBrush(Color.FromArgb(0x60, 0xFF, 0xFF, 0xFF));
    private static readonly Brush GridSnap = new SolidColorBrush(Color.FromArgb(0x80, 0x7C, 0x5C, 0xFF));
    private static readonly Brush PathBrush = new SolidColorBrush(Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF));
    private static readonly Brush TemplateBrush = new SolidColorBrush(Color.FromArgb(0x50, 0x7C, 0x5C, 0xFF));
    private static readonly TimeSpan TapIdentifyDuration = TimeSpan.FromSeconds(3);

    /// <summary>Ergebnis nach "Speichern", sonst null.</summary>
    public LedShape? Result { get; private set; }

    /// <summary>Der im Textfeld eingetragene Name nach "Speichern" — unverändert gleich dem Startwert, falls
    /// der Nutzer nichts angepasst hat.</summary>
    public string? NewName { get; private set; }

    /// <summary>Der <paramref name="engine"/>/<paramref name="deviceId"/>/<paramref name="zoneIndex"/>-Satz ist
    /// optional — ohne ihn (z. B. kein Gerät verbunden) wird einfach nur gezeichnet, ohne echte LEDs
    /// anzusteuern.</summary>
    public LedShapeEditorWindow(string deviceName, int reportedLedCount, LedShape current,
        CanvasEffectEngine? engine = null, string? deviceId = null, int zoneIndex = 0)
    {
        InitializeComponent();
        _reportedCount = reportedLedCount;
        _engine = engine;
        _deviceId = deviceId;
        _zoneIndex = zoneIndex;
        Closed += (_, _) => StopTapIdentify();

        DeviceNameBox.Text = deviceName;
        ReportedCountText.Text = reportedLedCount > 0
            ? $"Das Gerät meldet {reportedLedCount} LED(s)."
            : "Das Gerät meldet keine LED-Anzahl — bitte selbst angeben.";

        LedCountBox.Text = (current.Kind == LedShapeKind.Custom ? Math.Max(1, reportedLedCount) : current.LedCount).ToString();
        if (current.Kind == LedShapeKind.Custom)
            _customPoints.AddRange(current.ToMatrixPreview());
        if (current.Kind == LedShapeKind.Model)
            _modelPoints.AddRange(current.Points);
        InitModelCombo(current.Kind == LedShapeKind.Model ? current.Model : DeviceModelKind.Fan);

        if (current.Kind is not (LedShapeKind.Custom or LedShapeKind.Model)) _lastPresetKind = current.Kind;
        switch (current.Kind)
        {
            case LedShapeKind.Circle: KindCircle.IsChecked = true; break;
            case LedShapeKind.Square: KindSquare.IsChecked = true; break;
            case LedShapeKind.Custom: KindCustom.IsChecked = true; break;
            case LedShapeKind.Model: KindModel.IsChecked = true; break;
            default: KindLine.IsChecked = true; break;
        }

        _initializing = false;
        UpdatePanels();
        Redraw();
    }

    private LedShapeKind SelectedKind =>
        KindCircle.IsChecked == true ? LedShapeKind.Circle :
        KindSquare.IsChecked == true ? LedShapeKind.Square :
        KindCustom.IsChecked == true ? LedShapeKind.Custom :
        KindModel.IsChecked == true ? LedShapeKind.Model : LedShapeKind.Line;

    private int PresetCount => int.TryParse(LedCountBox.Text, out var n) ? Math.Clamp(n, 1, 2000) : Math.Max(1, _reportedCount);

    private LedShape BuildShape() => SelectedKind switch
    {
        LedShapeKind.Custom => LedShape.FromPoints(_customPoints),
        LedShapeKind.Model => LedShape.FromModelPoints(SelectedModel, _modelPoints),
        _ => new LedShape { Kind = SelectedKind, LedCount = PresetCount }
    };

    /// <summary>Die per Klick gesetzten Punkte der aktuellen Anordnung (Rückgängig/Leeren wirken darauf).</summary>
    private List<LedPoint> ActivePoints => SelectedKind == LedShapeKind.Model ? _modelPoints : _customPoints;

    private void OnKindChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;

        // Beim Wechsel auf "Frei zeichnen" die bisherige Vorlage als Startpunkt übernehmen (doppelte
        // Zellen entfernt) — so lässt sich z. B. ein Kreis nachträglich anpassen. "Leeren" startet bei null.
        if (SelectedKind is LedShapeKind.Custom or LedShapeKind.Model && ActivePoints.Count == 0)
        {
            var preview = new LedShape { Kind = _lastPresetKind, LedCount = PresetCount };
            _customPoints.AddRange(preview.ToMatrixPreview().Distinct());
        }
        // Beim ersten Wechsel auf "3D-Gerät" die LEDs schon mal gleichmäßig auf das Modell setzen.
        if (SelectedKind == LedShapeKind.Model && _modelPoints.Count == 0)
            _modelPoints.AddRange(DeviceModelCatalog.SuggestPoints(SelectedModel, PresetCount));
        if (SelectedKind is not (LedShapeKind.Custom or LedShapeKind.Model)) _lastPresetKind = SelectedKind;

        UpdatePanels();
        Redraw();
    }

    private LedShapeKind _lastPresetKind = LedShapeKind.Line;

    private void OnLedCountChanged(object sender, TextChangedEventArgs e)
    {
        if (!_initializing) Redraw();
    }

    private void UpdatePanels()
    {
        bool custom = SelectedKind == LedShapeKind.Custom, model = SelectedKind == LedShapeKind.Model;
        PresetPanel.Visibility = custom ? Visibility.Collapsed : Visibility.Visible;
        CustomPanel.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        ModelPanel.Visibility = ModelPlacePanel.Visibility = model ? Visibility.Visible : Visibility.Collapsed;
        MatrixHost.Visibility = model ? Visibility.Collapsed : Visibility.Visible;
        ModelHost.Visibility = model ? Visibility.Visible : Visibility.Collapsed;
        MatrixCanvas.Cursor = custom ? Cursors.Pen : Cursors.Arrow;
    }

    // ===================== Zeichnen =====================

    private void Redraw()
    {
        if (SelectedKind == LedShapeKind.Model)
        {
            RedrawModel();
            return;
        }
        MatrixCanvas.Children.Clear();
        DrawBackgroundTemplate();
        DrawGrid();

        bool custom = SelectedKind == LedShapeKind.Custom;
        var points = custom ? (IReadOnlyList<LedPoint>)_customPoints : BuildShape().ToMatrixPreview();

        if (points.Count > 1)
        {
            var path = new Polyline { Stroke = PathBrush, StrokeThickness = 1, IsHitTestVisible = false };
            foreach (var p in points) path.Points.Add(new Point(p.X * Cell + Cell / 2, p.Y * Cell + Cell / 2));
            MatrixCanvas.Children.Add(path);
        }

        for (int i = 0; i < points.Count; i++)
        {
            var rect = new Rectangle
            {
                Width = Cell - 1,
                Height = Cell - 1,
                Fill = i == 0 ? FirstFill : i == points.Count - 1 ? LastFill : CellFill,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(rect, points[i].X * Cell + 0.5);
            Canvas.SetTop(rect, points[i].Y * Cell + 0.5);
            MatrixCanvas.Children.Add(rect);
        }

        int count = custom ? _customPoints.Count : PresetCount;
        CountText.Text = $"{count} LED(s)" + (_reportedCount > 0 && count != _reportedCount ? $" — Gerät meldet {_reportedCount}" : "");
    }

    /// <summary>Nur zum Nachzeichnen gedachte Hintergrundvorlage für "Frei zeichnen" — Lüfter-Ring oder
    /// LED-Band-Umriss als Orientierung. Rein optisch, nicht Teil der gespeicherten Form, daher nicht
    /// klickbar (<c>IsHitTestVisible = false</c>) und bei jedem <see cref="Redraw"/> neu gezeichnet.</summary>
    private void DrawBackgroundTemplate()
    {
        if (SelectedKind != LedShapeKind.Custom || BackgroundTemplateCombo.SelectedIndex <= 0) return;

        double size = N * Cell;
        double c = size / 2;
        double outerR = size * 0.47;
        switch (BackgroundTemplateCombo.SelectedIndex)
        {
            case 1: // Lüfter (nur Außenring)
                AddTemplateEllipse(c, c, outerR);
                break;
            case 2: // Lüfter (Ring + Speichen)
                AddTemplateEllipse(c, c, outerR);
                AddTemplateEllipse(c, c, size * 0.16);
                for (int i = 0; i < 4; i++)
                {
                    double angle = i * Math.PI / 2;
                    MatrixCanvas.Children.Add(new Line
                    {
                        X1 = c, Y1 = c,
                        X2 = c + Math.Cos(angle) * outerR, Y2 = c + Math.Sin(angle) * outerR,
                        Stroke = TemplateBrush, StrokeThickness = 1.5, IsHitTestVisible = false
                    });
                }
                break;
            case 3: // Lüfter (Ring + Blätter)
                AddTemplateEllipse(c, c, outerR);
                AddFanBlades(c, c, size * 0.1, outerR, 7);
                break;
            case 4: // Lüfter (Ring + Nabe + Blätter)
                AddTemplateEllipse(c, c, outerR);
                AddTemplateEllipse(c, c, size * 0.1);
                AddFanBlades(c, c, size * 0.1, outerR, 7);
                break;
            case 5: // LED-Band (waagerecht)
            {
                double h = size * 0.12;
                var rect = new Rectangle { Width = size, Height = h, Stroke = TemplateBrush, StrokeThickness = 2, Fill = Brushes.Transparent, IsHitTestVisible = false };
                Canvas.SetLeft(rect, 0);
                Canvas.SetTop(rect, c - h / 2);
                MatrixCanvas.Children.Add(rect);
                break;
            }
            case 6: // LED-Band (senkrecht)
            {
                double w = size * 0.12;
                var rect = new Rectangle { Width = w, Height = size, Stroke = TemplateBrush, StrokeThickness = 2, Fill = Brushes.Transparent, IsHitTestVisible = false };
                Canvas.SetLeft(rect, c - w / 2);
                Canvas.SetTop(rect, 0);
                MatrixCanvas.Children.Add(rect);
                break;
            }
        }
    }

    /// <summary>Zeichnet <paramref name="bladeCount"/> geschwungene Lüfterblätter als Orientierungshilfe —
    /// jedes Blatt eine Bezier-Kurve von der Nabe (<paramref name="hubRadius"/>) zum Außenring
    /// (<paramref name="outerRadius"/>), leicht gegen die Blattrichtung verdreht.</summary>
    private void AddFanBlades(double centerX, double centerY, double hubRadius, double outerRadius, int bladeCount)
    {
        for (int i = 0; i < bladeCount; i++)
        {
            double baseAngle = i * 2 * Math.PI / bladeCount;
            double tipAngle = baseAngle + 0.9;
            double ctrlAngle = baseAngle + 0.45;

            Point start = new(centerX + Math.Cos(baseAngle) * hubRadius, centerY + Math.Sin(baseAngle) * hubRadius);
            Point end = new(centerX + Math.Cos(tipAngle) * outerRadius, centerY + Math.Sin(tipAngle) * outerRadius);
            Point ctrl1 = new(centerX + Math.Cos(baseAngle) * outerRadius * 0.6, centerY + Math.Sin(baseAngle) * outerRadius * 0.6);
            Point ctrl2 = new(centerX + Math.Cos(ctrlAngle) * outerRadius * 0.9, centerY + Math.Sin(ctrlAngle) * outerRadius * 0.9);

            var figure = new PathFigure { StartPoint = start };
            figure.Segments.Add(new BezierSegment(ctrl1, ctrl2, end, true));
            var path = new Path
            {
                Data = new PathGeometry(new[] { figure }),
                Stroke = TemplateBrush,
                StrokeThickness = 1.5,
                IsHitTestVisible = false
            };
            MatrixCanvas.Children.Add(path);
        }
    }

    private void AddTemplateEllipse(double centerX, double centerY, double radius)
    {
        var ellipse = new Ellipse { Width = radius * 2, Height = radius * 2, Stroke = TemplateBrush, StrokeThickness = 1.5, Fill = Brushes.Transparent, IsHitTestVisible = false };
        Canvas.SetLeft(ellipse, centerX - radius);
        Canvas.SetTop(ellipse, centerY - radius);
        MatrixCanvas.Children.Add(ellipse);
    }

    private void OnBackgroundTemplateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initializing) Redraw();
    }

    private void DrawGrid()
    {
        for (int i = 0; i <= N; i++)
        {
            var brush = i % 10 == 0 ? GridMajor : GridMinor;
            MatrixCanvas.Children.Add(new Line { X1 = i * Cell, Y1 = 0, X2 = i * Cell, Y2 = N * Cell, Stroke = brush, StrokeThickness = 0.5, IsHitTestVisible = false });
            MatrixCanvas.Children.Add(new Line { X1 = 0, Y1 = i * Cell, X2 = N * Cell, Y2 = i * Cell, Stroke = brush, StrokeThickness = 0.5, IsHitTestVisible = false });
        }

        // Nur beim Freihand-Zeichnen: das Raster hervorheben, auf das der Stift beim Setzen/Ziehen einrastet.
        if (SelectedKind == LedShapeKind.Custom && _gridSize > 1)
        {
            for (int i = 0; i <= N; i += _gridSize)
            {
                MatrixCanvas.Children.Add(new Line { X1 = i * Cell, Y1 = 0, X2 = i * Cell, Y2 = N * Cell, Stroke = GridSnap, StrokeThickness = 1, IsHitTestVisible = false });
                MatrixCanvas.Children.Add(new Line { X1 = 0, Y1 = i * Cell, X2 = N * Cell, Y2 = i * Cell, Stroke = GridSnap, StrokeThickness = 1, IsHitTestVisible = false });
            }
        }
    }

    private void OnGridSizeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _gridSize = Math.Max(1, (int)Math.Round(e.NewValue));
        if (GridSizeText != null) GridSizeText.Text = $"{_gridSize} Zelle{(_gridSize == 1 ? "" : "n")}";
        if (!_initializing) Redraw();
    }

    // ===================== Maus =====================

    private static LedPoint? CellAt(Point p)
    {
        int x = (int)(p.X / Cell), y = (int)(p.Y / Cell);
        return x is >= 0 and < N && y is >= 0 and < N ? new LedPoint(x, y) : null;
    }

    /// <summary>Wie <see cref="CellAt"/>, aber auf das Raster (<see cref="_gridSize"/>) eingerastet — darauf
    /// setzt das Freihand-Zeichnen jede LED, damit gerade Linien/Reihen mit gleichmäßigem Abstand entstehen.</summary>
    private LedPoint? SnappedCellAt(Point p)
    {
        double rawX = p.X / Cell, rawY = p.Y / Cell;
        if (rawX < 0 || rawX >= N || rawY < 0 || rawY >= N) return null;
        int grid = Math.Max(1, _gridSize);
        int x = Math.Clamp((int)Math.Round(rawX / grid) * grid, 0, N - 1);
        int y = Math.Clamp((int)Math.Round(rawY / grid) * grid, 0, N - 1);
        return new LedPoint(x, y);
    }

    /// <summary>Die 8 Richtungen (horizontal, vertikal, diagonal), auf die der nächste Punkt einrasten kann,
    /// sobald die Mausbewegung ungefähr in eine davon zeigt.</summary>
    private static readonly (int Dx, int Dy)[] MagnetDirections =
    {
        (1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1)
    };

    private static double NormalizeAngle(double a)
    {
        while (a > Math.PI) a -= 2 * Math.PI;
        while (a < -Math.PI) a += 2 * Math.PI;
        return a;
    }

    /// <summary>Wie <see cref="SnappedCellAt"/>, rastet aber zusätzlich auf Horizontale/Vertikale/Diagonale
    /// zur zuletzt gesetzten LED ein, sobald die Mausbewegung ungefähr (±12°) in eine dieser 8 Richtungen
    /// zeigt — der nächste Punkt liegt dann exakt im eingestellten Mindestabstand in dieser Richtung, auch
    /// wenn die Maus nicht pixelgenau dort steht. Damit lassen sich gerade Linien/Reihen ziehen, ohne zielen
    /// zu müssen. Ohne vorherige LED oder außerhalb der Toleranz verhält es sich wie <see cref="SnappedCellAt"/>.</summary>
    private LedPoint? TargetCellAt(Point p)
    {
        double rawX = p.X / Cell, rawY = p.Y / Cell;
        if (rawX < 0 || rawX >= N || rawY < 0 || rawY >= N) return null;
        int grid = Math.Max(1, _gridSize);

        if (_customPoints.Count > 0)
        {
            var from = _customPoints[^1];
            double dx = rawX - from.X, dy = rawY - from.Y;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist >= grid * 0.5)
            {
                double angle = Math.Atan2(dy, dx);
                (int Dx, int Dy) best = default;
                double bestDiff = double.MaxValue;
                foreach (var dir in MagnetDirections)
                {
                    double diff = Math.Abs(NormalizeAngle(angle - Math.Atan2(dir.Dy, dir.Dx)));
                    if (diff < bestDiff) { bestDiff = diff; best = dir; }
                }

                const double toleranceRad = 12.0 * Math.PI / 180;
                if (bestDiff <= toleranceRad)
                {
                    int steps = Math.Max(1, (int)Math.Round(dist / grid));
                    int mx = Math.Clamp(from.X + best.Dx * steps * grid, 0, N - 1);
                    int my = Math.Clamp(from.Y + best.Dy * steps * grid, 0, N - 1);
                    return new LedPoint(mx, my);
                }
            }
        }

        int x = Math.Clamp((int)Math.Round(rawX / grid) * grid, 0, N - 1);
        int y = Math.Clamp((int)Math.Round(rawY / grid) * grid, 0, N - 1);
        return new LedPoint(x, y);
    }

    private void OnMatrixLeftDown(object sender, MouseButtonEventArgs e)
    {
        if (SelectedKind != LedShapeKind.Custom || TargetCellAt(e.GetPosition(MatrixCanvas)) is not { } cell) return;
        _drawing = true;
        MatrixCanvas.CaptureMouse();
        bool added = TryAdd(cell);
        if (added) Redraw();

        // Egal ob neu gesetzt oder eine bereits vorhandene LED erneut angetippt — beides soll am echten
        // Gerät kurz weiß aufleuchten, damit der Nutzer die Matrix-Zelle der physischen LED zuordnen kann.
        int index = added ? _customPoints.Count - 1 : _customPoints.IndexOf(cell);
        if (index >= 0) TapIdentify(index);
    }

    /// <summary>Lässt die physische LED mit Index <paramref name="ledIndex"/> (Reihenfolge = Klickreihenfolge,
    /// genau wie beim echten Effekt-Rendering) für <see cref="TapIdentifyDuration"/> weiß aufleuchten.
    /// Ohne verbundenes Gerät (<see cref="_engine"/>/<see cref="_deviceId"/> null) passiert nichts.</summary>
    private void TapIdentify(int ledIndex) =>
        _engine?.Identify(_deviceId, _zoneIndex, _reportedCount, TapIdentifyDuration, ledIndex, RgbColor.White);

    private void StopTapIdentify() => _engine?.Identify(null, 0, 0, TimeSpan.Zero);

    private void OnMatrixMouseMove(object sender, MouseEventArgs e)
    {
        var pos = e.GetPosition(MatrixCanvas);
        var cell = SelectedKind == LedShapeKind.Custom ? TargetCellAt(pos) : CellAt(pos);
        if (cell is { } c)
        {
            int index = _customPoints.IndexOf(c);
            HoverText.Text = SelectedKind == LedShapeKind.Custom && index >= 0 ? $"LED {index + 1} ({c.X}, {c.Y})" : $"({c.X}, {c.Y})";
        }

        if (SelectedKind == LedShapeKind.Custom) UpdatePreviewLine(cell);

        if (!_drawing || cell is not { } target || _customPoints.Count == 0) return;

        // Schnelle Mausbewegungen überspringen Rasterpunkte — die Lücke per Bresenham-Linie auf dem
        // eingestellten Raster auffüllen, damit eine gezogene Linie lückenlos und gleichmäßig reiht.
        bool changed = false;
        foreach (var p in GridLineCells(_customPoints[^1], target, _gridSize))
            if (TryAdd(p)) { changed = true; TapIdentify(_customPoints.Count - 1); }
        if (changed) Redraw();
    }

    private void OnMatrixLeftUp(object sender, MouseButtonEventArgs e)
    {
        _drawing = false;
        MatrixCanvas.ReleaseMouseCapture();
    }

    private void OnMatrixMouseLeave(object sender, MouseEventArgs e)
    {
        if (!_drawing) HoverText.Text = "";
        RemovePreviewLine();
    }

    private void OnMatrixRightDown(object sender, MouseButtonEventArgs e)
    {
        if (SelectedKind != LedShapeKind.Custom || SnappedCellAt(e.GetPosition(MatrixCanvas)) is not { } cell) return;
        if (_customPoints.Remove(cell)) Redraw();
    }

    /// <summary>Zeigt live eine gestrichelte Linie von der zuletzt gesetzten LED zur aktuellen
    /// Mausposition (bzw. zum eingerasteten Zielpunkt) — so sieht man sofort, ob man gerade eine
    /// gerade Linie zieht, ohne dafür klicken zu müssen.</summary>
    private void UpdatePreviewLine(LedPoint? target)
    {
        if (_customPoints.Count == 0 || target is not { } t)
        {
            RemovePreviewLine();
            return;
        }

        var from = _customPoints[^1];
        if (_previewLine == null)
        {
            _previewLine = new Line
            {
                Stroke = GridSnap,
                StrokeThickness = 1.5,
                StrokeDashArray = new DoubleCollection { 3, 2 },
                IsHitTestVisible = false
            };
        }
        if (!MatrixCanvas.Children.Contains(_previewLine)) MatrixCanvas.Children.Add(_previewLine);

        _previewLine.X1 = from.X * Cell + Cell / 2;
        _previewLine.Y1 = from.Y * Cell + Cell / 2;
        _previewLine.X2 = t.X * Cell + Cell / 2;
        _previewLine.Y2 = t.Y * Cell + Cell / 2;
        Panel.SetZIndex(_previewLine, 100);
    }

    private void RemovePreviewLine()
    {
        if (_previewLine != null) MatrixCanvas.Children.Remove(_previewLine);
    }

    private bool TryAdd(LedPoint cell)
    {
        if (_customPoints.Contains(cell)) return false;
        _customPoints.Add(cell);
        return true;
    }

    private static IEnumerable<LedPoint> LineCells(LedPoint from, LedPoint to)
    {
        int x0 = from.X, y0 = from.Y, x1 = to.X, y1 = to.Y;
        int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
        int err = dx + dy;
        while (true)
        {
            yield return new LedPoint(x0, y0);
            if (x0 == x1 && y0 == y1) yield break;
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
        }
    }

    /// <summary>Wie <see cref="LineCells"/>, aber nur auf Punkten, die ein Vielfaches von <paramref name="grid"/>
    /// sind — <paramref name="from"/>/<paramref name="to"/> müssen bereits darauf eingerastet sein
    /// (siehe <see cref="SnappedCellAt"/>). So bleibt auch beim schnellen Ziehen jeder Zwischenpunkt exakt
    /// im eingestellten Mindestabstand.</summary>
    private static IEnumerable<LedPoint> GridLineCells(LedPoint from, LedPoint to, int grid)
    {
        grid = Math.Max(1, grid);
        if (grid == 1)
        {
            foreach (var p in LineCells(from, to)) yield return p;
            yield break;
        }
        var fromGrid = new LedPoint(from.X / grid, from.Y / grid);
        var toGrid = new LedPoint(to.X / grid, to.Y / grid);
        foreach (var g in LineCells(fromGrid, toGrid))
            yield return new LedPoint(g.X * grid, g.Y * grid);
    }

    // ===================== Buttons =====================

    private void OnUndoClick(object sender, RoutedEventArgs e)
    {
        if (ActivePoints.Count == 0) return;
        ActivePoints.RemoveAt(ActivePoints.Count - 1);
        Redraw();
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        ActivePoints.Clear();
        Redraw();
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (SelectedKind == LedShapeKind.Custom && _customPoints.Count == 0)
        {
            MessageBox.Show(this, "Bitte mindestens eine LED einzeichnen.", "LED-Anordnung", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        Result = BuildShape();
        NewName = DeviceNameBox.Text.Trim();
        StopTapIdentify();
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        StopTapIdentify();
        DialogResult = false;
    }
}
