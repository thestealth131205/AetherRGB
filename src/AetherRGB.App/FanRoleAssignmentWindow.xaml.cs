using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AetherRGB.App.Cooling;
using AetherRGB.Core.Config;
using AetherRGB.Core.Cooling;

namespace AetherRGB.App;

/// <summary>Zuordnungs-Dialog vor der Smart-Kalibrierung: der Nutzer weist jedem erkannten Lüfter eine Rolle
/// zu (Ausblasend/Einblasend/Radiator/Unbekannt) und kann per "Identifizieren" einen Lüfter einzeln auf
/// 100 % hochfahren, um ihn am Geräusch dem Eintrag in der Liste zuzuordnen. Ein Lüfter, dessen Name/Id "CPU"
/// enthält, wird automatisch als CPU-Lüfter erkannt und bleibt während der gesamten Kalibrierung auf einem
/// sicheren Minimum — er taucht hier nur als Hinweistext auf, nicht als Dropdown.</summary>
public sealed partial class FanRoleAssignmentWindow : Window
{
    private sealed class FanRow
    {
        public required FanInfo Info { get; init; }
        public FanRole Role { get; set; }
        public bool IsCpu { get; set; }
        public ToggleButton? IdentifyToggle { get; set; }
        public ComboBox? RoleCombo { get; set; }
    }

    private readonly CoolingService _service;
    private readonly CoolingConfig _config;
    private readonly List<FanRow> _rows = new();
    private FanRow? _identifying;
    private bool _hasCpuFan;
    private bool _closedHandled;
    private IDisposable? _regulationSuspend;
    private CancellationTokenSource? _identifyLoopCts;
    private bool _suppressEvents;
    private string? _pumpFanId;

    /// <summary>Rollenzuordnung + CPU-Kühlungsart + Pumpen-Kanal nach "Weiter" — <c>null</c>, wenn der Dialog
    /// mit "Abbrechen" verlassen wurde.</summary>
    public FanRoleAssignmentResult? Result { get; private set; }

    public FanRoleAssignmentWindow(CoolingService service, CoolingConfig config)
    {
        InitializeComponent();
        _service = service;
        _config = config;
        _pumpFanId = config.PumpFanId;
        // Solange dieser Dialog offen ist, darf die automatische Kurven-Nachregelung nicht gegen die hier
        // manuell gesetzten Werte (Identifizieren, sicherer Grundzustand) gegenlaufen — sonst wird jeder
        // Wert binnen des nächsten Regel-Takts wieder Richtung Kurve zurückgeschoben, bevor er hörbar wird.
        Loaded += (_, _) =>
        {
            _regulationSuspend = _service.SuspendRegulation();
            _suppressEvents = true;
            WaterCoolingRadio.IsChecked = config.CpuCoolingType == CpuCoolingType.Water;
            PumpPanel.Visibility = config.CpuCoolingType == CpuCoolingType.Water ? Visibility.Visible : Visibility.Collapsed;
            _suppressEvents = false;
            LoadFans();
        };
        Closed += (_, _) => { StopIdentifyLoop(); RestoreSafeState(); _regulationSuspend?.Dispose(); _regulationSuspend = null; };
    }

    private void OnCoolingTypeChanged(object sender, RoutedEventArgs e)
    {
        PumpPanel.Visibility = WaterCoolingRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RebuildPumpCombo()
    {
        _suppressEvents = true;
        try
        {
            PumpCombo.Items.Clear();
            PumpCombo.Items.Add(new ComboBoxItem { Content = "Keine/unbekannt", Tag = null });
            object selected = PumpCombo.Items[0];
            foreach (var row in _rows)
            {
                if (row.IsCpu) continue;
                var item = new ComboBoxItem { Content = row.Info.Name, Tag = row.Info.Id };
                PumpCombo.Items.Add(item);
                if (row.Info.Id == _pumpFanId) selected = item;
            }
            PumpCombo.SelectedItem = selected;
        }
        finally { _suppressEvents = false; }
    }

    private void OnPumpChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        _pumpFanId = (PumpCombo.SelectedItem as ComboBoxItem)?.Tag as string;
    }

    private void LoadFans()
    {
        var fans = _service.Detect().Where(f => f.Controllable).ToList();

        // CPU-Lüfter automatisch erkennen: zuerst anhand einer bereits gespeicherten Rolle, sonst der erste
        // steuerbare Lüfter, dessen Name/Id "CPU" enthält (fall-insensitiv).
        var cpuFan = fans.FirstOrDefault(f => _config.Fans.FirstOrDefault(p => p.FanId == f.Id)?.Role == FanRole.Cpu)
            ?? fans.FirstOrDefault(f => f.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase) || f.Id.Contains("CPU", StringComparison.OrdinalIgnoreCase));
        _hasCpuFan = cpuFan is not null;
        NoCpuWarning.Visibility = _hasCpuFan ? Visibility.Collapsed : Visibility.Visible;

        FanRowsPanel.Children.Clear();
        _rows.Clear();
        foreach (var fan in fans)
        {
            bool isCpu = fan.Id == cpuFan?.Id;
            var existingRole = _config.Fans.FirstOrDefault(p => p.FanId == fan.Id)?.Role ?? FanRole.Unknown;
            var row = new FanRow { Info = fan, IsCpu = isCpu, Role = isCpu ? FanRole.Cpu : (existingRole == FanRole.Cpu ? FanRole.Unknown : existingRole) };
            _rows.Add(row);
            FanRowsPanel.Children.Add(BuildRow(row));
        }
        RebuildPumpCombo();
    }

    private UIElement BuildRow(FanRow row)
    {
        var border = new Border { Style = (Style)FindResource("Card"), Margin = new Thickness(0, 0, 0, 8) };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var nameText = new TextBlock { Text = row.Info.Name, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
        Grid.SetColumn(nameText, 0);
        grid.Children.Add(nameText);

        if (row.IsCpu)
        {
            var cpuText = new TextBlock
            {
                Text = "CPU-Lüfter — bleibt während der Kalibrierung auf Minimum",
                Style = (Style)FindResource("MutedText"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
            };
            Grid.SetColumn(cpuText, 1);
            Grid.SetColumnSpan(cpuText, 2);
            grid.Children.Add(cpuText);
        }
        else
        {
            var combo = new ComboBox { Width = 160, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
            combo.Items.Add(new ComboBoxItem { Content = "Unbekannt/Übrige", Tag = FanRole.Unknown });
            combo.Items.Add(new ComboBoxItem { Content = "Einblasend", Tag = FanRole.Intake });
            combo.Items.Add(new ComboBoxItem { Content = "Ausblasend", Tag = FanRole.Exhaust });
            combo.Items.Add(new ComboBoxItem { Content = "Radiator", Tag = FanRole.Radiator });
            combo.Items.Add(new ComboBoxItem { Content = "Pumpe", Tag = FanRole.Pump });
            combo.Items.Add(new ComboBoxItem { Content = "Nicht belegt", Tag = FanRole.Unused });
            combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (FanRole)i.Tag! == row.Role) ?? combo.Items[0];
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedItem is ComboBoxItem item) row.Role = (FanRole)item.Tag!;
            };
            row.RoleCombo = combo;
            Grid.SetColumn(combo, 1);
            grid.Children.Add(combo);

            var identify = new ToggleButton { Content = "Identifizieren", Padding = new Thickness(10, 4, 10, 4) };
            identify.Checked += (_, _) => OnIdentifyChecked(row);
            identify.Unchecked += (_, _) => OnIdentifyUnchecked(row);
            row.IdentifyToggle = identify;
            Grid.SetColumn(identify, 2);
            grid.Children.Add(identify);
        }

        border.Child = grid;
        return border;
    }

    private void OnIdentifyChecked(FanRow row)
    {
        if (_identifying is not null && _identifying != row && _identifying.IdentifyToggle is not null)
            _identifying.IdentifyToggle.IsChecked = false; // löst OnIdentifyUnchecked für den vorherigen aus
        _identifying = row;
        StopIdentifyLoop();

        int safeOff = FanCalibrator.SafeOffPercent(_hasCpuFan);
        foreach (var other in _rows)
        {
            if (other.IsCpu) { _service.SetPercent(other.Info.Id, 35); continue; }
            if (other == row) continue; // der Zielventilator wird von der Schleife unten angesteuert
            _service.SetPercent(other.Info.Id, safeOff);
        }

        // Dauerhaft auf 100 % war in der Praxis zu kurz/unauffällig, um den Lüfter zuzuordnen — stattdessen
        // abwechselnd ganz AUS (gut hörbar, der Lüfter verstummt) und länger auf 100 % (deutlich hochdrehend),
        // wiederholt, bis der Nutzer "Identifizieren" wieder abwählt.
        _identifyLoopCts = new CancellationTokenSource();
        _ = RunIdentifyLoopAsync(row, _identifyLoopCts.Token);
    }

    private async Task RunIdentifyLoopAsync(FanRow row, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                _service.SetPercent(row.Info.Id, 0);
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
                _service.SetPercent(row.Info.Id, 100);
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }
        catch (TaskCanceledException) { /* Identifizieren wurde abgewählt */ }
    }

    private void StopIdentifyLoop()
    {
        _identifyLoopCts?.Cancel();
        _identifyLoopCts?.Dispose();
        _identifyLoopCts = null;
    }

    private void OnIdentifyUnchecked(FanRow row)
    {
        if (_identifying == row) { _identifying = null; StopIdentifyLoop(); }
        if (_identifying is null) RestoreSafeState();
    }

    /// <summary>Setzt alle Lüfter in einen sicheren, nicht-hängenden Zustand zurück — beim Verlassen des
    /// Dialogs (Weiter, Abbrechen oder Schließen) und sobald "Identifizieren" ohne Nachfolger deaktiviert wird.</summary>
    private void RestoreSafeState()
    {
        if (_closedHandled && !IsLoaded) return;
        foreach (var row in _rows)
        {
            var profile = _config.Fans.FirstOrDefault(p => p.FanId == row.Info.Id);
            int target = row.IsCpu
                ? Math.Max(35, profile?.MeasuredMinPercent ?? 35)
                : Math.Max(50, profile?.MeasuredMinPercent ?? 50);
            try { _service.SetPercent(row.Info.Id, target); } catch { /* Lüfter evtl. nicht mehr ansprechbar */ }
        }
    }

    private void OnContinueClick(object sender, RoutedEventArgs e)
    {
        var roles = _rows.ToDictionary(r => r.Info.Id, r => r.IsCpu ? FanRole.Cpu : r.Role);
        var coolingType = WaterCoolingRadio.IsChecked == true ? CpuCoolingType.Water : CpuCoolingType.Air;
        Result = new FanRoleAssignmentResult(roles, coolingType, coolingType == CpuCoolingType.Water ? _pumpFanId : null);
        _closedHandled = true;
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        Result = null;
        _closedHandled = true;
        DialogResult = false;
    }
}

/// <summary>Ergebnis des Zuordnungs-Dialogs: Rollen je Lüfter-Id, gewählte CPU-Kühlungsart und — bei
/// Wasserkühlung — der als Pumpe markierte Lüfterkanal.</summary>
public sealed record FanRoleAssignmentResult(Dictionary<string, FanRole> Roles, CpuCoolingType CoolingType, string? PumpFanId);
