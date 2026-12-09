using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using AetherRGB.Providers.ZuoyaX51;
using Forms = System.Windows.Forms;

namespace AetherRGB.App;

/// <summary>Bereich „Tastaturen“: Verbindung, Profile, Beleuchtung, Tastenbelegung und Makros der Zuoya X51
/// (ersetzt die Original-Software). Die Ereignis-Beleuchtung folgt.</summary>
public partial class KeyboardsView : UserControl
{
    private ZuoyaStore _store = ZuoyaStore.CreateDefault();
    private ZuoyaX51DeviceProvider? _provider;
    private bool _loading;
    private int? _selectedKey;
    private string _paint = "FF0000";
    private int _paletteIndex;
    private DateTime _lastRecordEvent;
    private readonly HashSet<Key> _held = new();
    private readonly DispatcherTimer _autoTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private int? _autoFrom;
    private bool _busy;

    /// <summary>Wird ausgelöst, wenn „Tastatur verwenden“ geändert wird (Hauptfenster speichert und baut die Provider neu).</summary>
    public event Action<bool>? EnabledChanged;

    public KeyboardsView()
    {
        // Slider.Minimum/Maximum in der XAML loesen beim Setzen eine Value-Koerzion und damit
        // ValueChanged aus, noch während InitializeComponent läuft - zu diesem Zeitpunkt sind
        // spaeter im XAML deklarierte Felder (z.B. BrightSlider waehrend SpeedSlider verarbeitet
        // wird) noch null. _loading muss deshalb schon VOR InitializeComponent stehen, nicht erst
        // danach, sonst greifen die _loading-Haken in den Event-Handlern zu spaet.
        _loading = true;
        InitializeComponent();
        _loading = false;
        foreach (var kind in new[] { "Standard", "Deaktiviert", "Taste", "Medien", "Makro" }) KindCombo.Items.Add(kind);
        foreach (var (name, _) in ZuoyaX51Protocol.Media) MediaCombo.Items.Add(name);
        foreach (var k in ZuoyaX51Layout.Keys) TargetKeyCombo.Items.Add(k.Name);
        MacroModeCombo.Items.Add("so oft wie eingestellt");
        MacroModeCombo.Items.Add("solange die Taste gehalten wird");
        MacroModeCombo.Items.Add("bis eine andere Taste kommt");
        foreach (var m in ZuoyaX51Protocol.Effects) ModeCombo.Items.Add(m);
        for (int g = 0; g < ZuoyaX51Protocol.Groups; g++)
        {
            int gi = g;
            var rb = new RadioButton { Content = (g + 1).ToString(), GroupName = "ZGroup", Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            rb.Checked += (_, _) => { if (_loading) return; CurrentProfile.Group = gi; Changed(); RedrawKeys(); };
            GroupRow.Children.Add(rb);
        }
        BuildSwatches(PaintRow, ZuoyaX51Protocol.BasicColors, hex => { _paint = hex; UpdatePaintSwatch(); });
        _autoTimer.Tick += (_, _) => AutoSwitchProfile();
        _autoTimer.Start();
        Focusable = true;
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewKeyUp += OnPreviewKeyUp;
        LoadFromStore();
    }

    private ZuoyaProfile CurrentProfile => _store.ActiveProfile;

    /// <summary>Hauptfenster übergibt Speicher und (falls aktiviert) den Provider.</summary>
    public void Attach(ZuoyaStore store, ZuoyaX51DeviceProvider? provider, bool enabled)
    {
        if (_provider is not null) _provider.StatusChanged -= OnStatusChanged;
        _store = store;
        _provider = provider;
        if (provider is not null) provider.StatusChanged += OnStatusChanged;
        _loading = true;
        EnabledCheck.IsChecked = enabled;
        _loading = false;
        LoadFromStore();
        UpdateStatus();
    }

    private void OnStatusChanged() => Dispatcher.BeginInvoke(UpdateStatus);

    private void UpdateStatus()
    {
        bool on = _provider is not null;
        bool ok = on && _provider!.IsConnected;
        StatusDot.Foreground = (Brush)FindResource(ok ? "BrushSuccess" : "BrushDanger");
        StatusText.Text = !on ? "Ausgeschaltet" : _provider!.StatusText;
        ConnectButton.IsEnabled = on && !_busy;
        ApplyButton.IsEnabled = ok && !_busy;
        LightOnlyButton.IsEnabled = ok && !_busy;
    }

    private void Changed()
    {
        try { _store.Save(); } catch (Exception ex) { MessageText.Text = "Speichern fehlgeschlagen: " + ex.Message; }
    }

    // ===================== Anzeige laden =====================

    private void LoadFromStore()
    {
        _loading = true;
        ProfileList.Items.Clear();
        foreach (var p in _store.Profiles) ProfileList.Items.Add(p.Name);
        ProfileList.SelectedIndex = Math.Clamp(_store.Active, 0, _store.Profiles.Count - 1);
        _loading = false;
        LoadProfile();
        LoadMacroList();
    }

    private void LoadProfile()
    {
        _loading = true;
        var p = CurrentProfile;
        HeaderText.Text = $"{p.Name}  ·  {ZuoyaX51Protocol.Effects[p.Mode]}";
        LinkedProgramBox.Text = p.LinkedProgram;
        ModeCombo.SelectedIndex = p.Mode;
        SwapCheck.IsChecked = _store.SwapSpeedBrightness;
        foreach (RadioButton rb in GroupRow.Children) rb.IsChecked = GroupRow.Children.IndexOf(rb) == p.Group;
        _loading = false;
        LoadEffect();
        RedrawKeys();
        UpdatePaintSwatch();
    }

    private ZuoyaEffectSetting CurrentEffect => CurrentProfile.Effects[Math.Min(CurrentProfile.Mode, 13)];

    private void LoadEffect()
    {
        _loading = true;
        bool custom = CurrentProfile.Mode == ZuoyaX51Protocol.CustomMode;
        EffectBox.Visibility = custom ? Visibility.Collapsed : Visibility.Visible;
        CustomBox.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        if (!custom)
        {
            var e = CurrentEffect;
            SpeedSlider.Value = e.Speed;
            BrightSlider.Value = e.Brightness;
            SpeedText.Text = e.Speed.ToString();
            BrightText.Text = $"{(e.Brightness - 1) * 25} %";
            ColorfulCheck.IsChecked = e.Colorful;
            ReverseCheck.IsChecked = e.Reverse;
            PaletteRow.Children.Clear();
            for (int i = 0; i < 7; i++)
            {
                int idx = i;
                var hex = CurrentProfile.Palette[i];
                var b = new Button
                {
                    Width = 24, Height = 24, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(0),
                    Background = new SolidColorBrush(ToColor(hex)),
                    BorderBrush = (!e.Colorful && e.ColorIndex == i) ? Brushes.White : Brushes.Transparent,
                    BorderThickness = new Thickness(2)
                };
                b.Click += (_, _) =>
                {
                    CurrentEffect.ColorIndex = idx; CurrentEffect.Colorful = false; _paletteIndex = idx;
                    Changed(); LoadEffect(); RedrawKeys();
                };
                PaletteRow.Children.Add(b);
            }
        }
        _loading = false;
    }

    private static Color ToColor(string hex)
    {
        var (r, g, b) = ZuoyaX51Protocol.ParseColor(hex);
        return Color.FromRgb(r, g, b);
    }

    private static string ToHex(Color c) => $"{c.R:X2}{c.G:X2}{c.B:X2}";

    private void BuildSwatches(Panel row, IEnumerable<string> colors, Action<string> pick)
    {
        foreach (var hex in colors)
        {
            var b = new Button { Width = 22, Height = 22, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(0), Background = new SolidColorBrush(ToColor(hex)) };
            string h = hex;
            b.Click += (_, _) => pick(h);
            row.Children.Add(b);
        }
    }

    private void UpdatePaintSwatch() => PaintSwatch.Background = new SolidColorBrush(ToColor(_paint));

    private static string? PickColor(string startHex)
    {
        using var dlg = new Forms.ColorDialog { FullOpen = true, Color = System.Drawing.ColorTranslator.FromHtml("#" + startHex) };
        if (dlg.ShowDialog() != Forms.DialogResult.OK) return null;
        return $"{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
    }

    // ===================== Tastatur zeichnen =====================

    private void RedrawKeys()
    {
        KeyCanvas.Children.Clear();
        var p = CurrentProfile;
        bool custom = p.Mode == ZuoyaX51Protocol.CustomMode;
        foreach (var k in ZuoyaX51Layout.Keys)
        {
            Color c;
            if (custom)
                c = p.KeyColors[p.Group].TryGetValue(k.Id, out var hex) ? ToColor(hex) : Color.FromRgb(40, 40, 44);
            else
            {
                var e = p.Effects[Math.Min(p.Mode, 13)];
                double f = 0.25 + 0.75 * (e.Brightness - 1) / 4.0;
                var baseC = e.Colorful ? Rainbow((k.X - 26) / 480.0) : ToColor(p.Palette[Math.Min(e.ColorIndex, 6)]);
                c = Color.FromRgb((byte)(baseC.R * f), (byte)(baseC.G * f), (byte)(baseC.B * f));
            }
            bool hasFunc = p.Assignments.TryGetValue(k.Id, out var a) && a.Kind != "Standard";
            bool selected = _selectedKey == k.Id;
            var border = new Border
            {
                Width = k.W - 1, Height = k.H - 1, CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(Color.FromRgb(26, 26, 30)),
                BorderBrush = selected ? Brushes.White : hasFunc ? Brushes.Red : new SolidColorBrush(c),
                BorderThickness = new Thickness(selected || hasFunc ? 2 : 1.3),
                Child = new TextBlock
                {
                    Text = k.Name, FontSize = k.Name.Length > 4 ? 6.5 : 8, Foreground = new SolidColorBrush(c),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                },
                Cursor = Cursors.Hand,
                ToolTip = k.Name
            };
            int id = k.Id;
            border.MouseLeftButtonDown += (_, _) => OnKeyClicked(id);
            Canvas.SetLeft(border, k.X - 10);
            Canvas.SetTop(border, k.Y - 40);
            KeyCanvas.Children.Add(border);
        }
    }

    private static Color Rainbow(double h)
    {
        h = Math.Clamp(h, 0, 0.999);
        double i = Math.Floor(h * 6), f = h * 6 - i;
        (double r, double g, double b) = ((int)i % 6) switch
        {
            0 => (1.0, f, 0.0), 1 => (1 - f, 1.0, 0.0), 2 => (0.0, 1.0, f),
            3 => (0.0, 1 - f, 1.0), 4 => (f, 0.0, 1.0), _ => (1.0, 0.0, 1 - f)
        };
        return Color.FromRgb((byte)(r * 255), (byte)(g * 255), (byte)(b * 255));
    }

    private void OnKeyClicked(int id)
    {
        if (PanelLight.Visibility == Visibility.Visible && CurrentProfile.Mode == ZuoyaX51Protocol.CustomMode)
        {
            var map = CurrentProfile.KeyColors[CurrentProfile.Group];
            if (map.TryGetValue(id, out var cur) && cur == _paint) map.Remove(id); else map[id] = _paint;
            Changed();
        }
        else
        {
            _selectedKey = id;
            LoadAssignment();
        }
        RedrawKeys();
    }

    // ===================== Verbindung & Übertragen =====================

    private void OnEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        EnabledChanged?.Invoke(EnabledCheck.IsChecked == true);
    }

    private async void OnConnectClick(object sender, RoutedEventArgs e)
    {
        if (_provider is null) return;
        await _provider.ConnectAsync();
        UpdateStatus();
    }

    private async Task RunBusyAsync(Func<Task<bool>> action, string ok)
    {
        if (_provider is null || _busy) return;
        _busy = true; UpdateStatus();
        MessageText.Text = "Bitte warten …";
        try { MessageText.Text = await action() ? ok : "Fehlgeschlagen – Details im Protokoll."; }
        finally { _busy = false; UpdateStatus(); }
    }

    private async void OnApplyAllClick(object sender, RoutedEventArgs e)
        => await RunBusyAsync(() => _provider!.ApplyAllAsync(), "Profil auf die Tastatur übertragen.");

    private async void OnApplyLightClick(object sender, RoutedEventArgs e)
        => await RunBusyAsync(() => _provider!.ApplyLightingAsync(), "Beleuchtung übertragen.");

    private async void AutoSwitchProfile()
    {
        if (_provider is null || !_provider.IsConnected || _busy) return;
        try
        {
            var running = new HashSet<string>(Process.GetProcesses().Select(p => p.ProcessName.ToLowerInvariant() + ".exe"));
            int hit = _store.Profiles.FindIndex(p => p.LinkedProgram.Trim().Length > 0 && running.Contains(p.LinkedProgram.Trim().ToLowerInvariant()));
            if (hit >= 0 && hit != _store.Active)
            {
                _autoFrom ??= _store.Active;
                _store.Active = hit;
                Changed();
                LoadFromStore();
                await RunBusyAsync(() => _provider.ApplyAllAsync(), $"Programm erkannt – Profil „{CurrentProfile.Name}“ aktiv.");
            }
            else if (hit < 0 && _autoFrom is int prev)
            {
                _autoFrom = null;
                _store.Active = Math.Clamp(prev, 0, _store.Profiles.Count - 1);
                Changed();
                LoadFromStore();
                await RunBusyAsync(() => _provider.ApplyAllAsync(), "Programm beendet – vorheriges Profil wieder aktiv.");
            }
        }
        catch { /* Prozessliste nicht lesbar – beim nächsten Takt erneut */ }
    }

    // ===================== Profile =====================

    private void OnProfileSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ProfileList.SelectedIndex < 0) return;
        _store.Active = ProfileList.SelectedIndex;
        _autoFrom = null;
        Changed();
        LoadProfile();
        _ = RunBusyAsync(() => _provider!.ApplyAllAsync(), $"Profil „{CurrentProfile.Name}“ übertragen.");
    }

    private void OnProfileNew(object sender, RoutedEventArgs e)
    {
        _store.Profiles.Add(new ZuoyaProfile { Name = $"Profil {_store.Profiles.Count + 1}" });
        _store.Active = _store.Profiles.Count - 1;
        Changed(); LoadFromStore();
    }

    private void OnProfileRename(object sender, RoutedEventArgs e)
    {
        var name = Prompt("Neuer Name für das Profil:", CurrentProfile.Name);
        if (string.IsNullOrWhiteSpace(name)) return;
        CurrentProfile.Name = name.Trim();
        Changed(); LoadFromStore();
    }

    private void OnProfileDelete(object sender, RoutedEventArgs e)
    {
        if (_store.Profiles.Count <= 1) { MessageText.Text = "Mindestens ein Profil muss bleiben."; return; }
        _store.Profiles.RemoveAt(_store.Active);
        _store.Active = Math.Max(0, _store.Active - 1);
        Changed(); LoadFromStore();
    }

    private void OnLinkedProgramChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        CurrentProfile.LinkedProgram = LinkedProgramBox.Text.Trim();
        Changed();
    }

    private string? Prompt(string text, string initial)
    {
        var box = new TextBox
        {
            Text = initial, Margin = new Thickness(0, 8, 0, 12), MinWidth = 260,
            Background = (Brush)FindResource("BrushPanelAlt"), Foreground = (Brush)FindResource("BrushText")
        };
        var ok = new Button { Content = "OK", IsDefault = true, Padding = new Thickness(18, 5, 18, 5), HorizontalAlignment = HorizontalAlignment.Right };
        var win = new Window
        {
            Title = "AetherRGB", SizeToContent = SizeToContent.WidthAndHeight, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this), ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
            Background = (Brush)FindResource("BrushPanel"), Foreground = (Brush)FindResource("BrushText"),
            Content = new StackPanel { Margin = new Thickness(16), Children = { new TextBlock { Text = text }, box, ok } }
        };
        ok.Click += (_, _) => win.DialogResult = true;
        box.SelectAll(); box.Focus();
        return win.ShowDialog() == true ? box.Text : null;
    }

    // ===================== Tabs =====================

    private void OnTabClick(object sender, RoutedEventArgs e)
    {
        foreach (var b in new[] { TabLightButton, TabKeysButton, TabMacrosButton, TabEventsButton }) b.Tag = null;
        PanelLight.Visibility = PanelKeys.Visibility = PanelMacros.Visibility = PanelEvents.Visibility = Visibility.Collapsed;
        if (sender == TabLightButton) PanelLight.Visibility = Visibility.Visible;
        else if (sender == TabKeysButton) PanelKeys.Visibility = Visibility.Visible;
        else if (sender == TabMacrosButton) PanelMacros.Visibility = Visibility.Visible;
        else PanelEvents.Visibility = Visibility.Visible;
        ((Button)sender).Tag = "Active";
    }

    // ===================== Beleuchtung =====================

    private void OnModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ModeCombo.SelectedIndex < 0) return;
        CurrentProfile.Mode = ModeCombo.SelectedIndex;
        Changed();
        HeaderText.Text = $"{CurrentProfile.Name}  ·  {ZuoyaX51Protocol.Effects[CurrentProfile.Mode]}";
        LoadEffect(); RedrawKeys();
        _ = RunBusyAsync(() => _provider!.ApplyLightingAsync(), "Lichtmodus übertragen.");
    }

    private void OnEffectValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || CurrentProfile.Mode == ZuoyaX51Protocol.CustomMode) return;
        var eff = CurrentEffect;
        eff.Speed = (int)SpeedSlider.Value;
        eff.Brightness = (int)BrightSlider.Value;
        SpeedText.Text = eff.Speed.ToString();
        BrightText.Text = $"{(eff.Brightness - 1) * 25} %";
        Changed(); RedrawKeys();
    }

    private void OnEffectFlagChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || CurrentProfile.Mode == ZuoyaX51Protocol.CustomMode) return;
        CurrentEffect.Colorful = ColorfulCheck.IsChecked == true;
        CurrentEffect.Reverse = ReverseCheck.IsChecked == true;
        Changed(); LoadEffect(); RedrawKeys();
    }

    private void OnPaletteEditClick(object sender, RoutedEventArgs e)
    {
        int i = Math.Min(CurrentEffect.ColorIndex, 6);
        var hex = PickColor(CurrentProfile.Palette[i]);
        if (hex is null) return;
        CurrentProfile.Palette[i] = hex;
        Changed(); LoadEffect(); RedrawKeys();
    }

    private void OnFullBrightClick(object sender, RoutedEventArgs e)
    {
        foreach (var eff in CurrentProfile.Effects) eff.Brightness = 5;
        Changed(); LoadEffect(); RedrawKeys();
        _ = RunBusyAsync(() => _provider!.ApplyLightingAsync(), "Alle Effekte auf volle Helligkeit gestellt.");
    }

    private void OnSwapChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _store.SwapSpeedBrightness = SwapCheck.IsChecked == true;
        ZuoyaX51Protocol.SwapSpeedBrightness = _store.SwapSpeedBrightness;
        Changed();
    }

    private void OnPaintPickClick(object sender, RoutedEventArgs e)
    {
        var hex = PickColor(_paint);
        if (hex is null) return;
        _paint = hex; UpdatePaintSwatch();
    }

    private void OnPaintAllClick(object sender, RoutedEventArgs e)
    {
        var map = CurrentProfile.KeyColors[CurrentProfile.Group];
        foreach (var k in ZuoyaX51Layout.Keys) map[k.Id] = _paint;
        Changed(); RedrawKeys();
    }

    private void OnPaintClearClick(object sender, RoutedEventArgs e)
    {
        CurrentProfile.KeyColors[CurrentProfile.Group].Clear();
        Changed(); RedrawKeys();
    }

    // ===================== Tastenbelegung =====================

    private void LoadAssignment()
    {
        if (_selectedKey is not int id) return;
        var key = ZuoyaX51Layout.Keys.First(k => k.Id == id);
        _loading = true;
        KeyTitle.Text = $"Taste: {key.Name}";
        KeyEditor.Visibility = Visibility.Visible;
        var a = CurrentProfile.Assignments.TryGetValue(id, out var x) ? x : new ZuoyaAssignment();
        KindCombo.SelectedItem = a.Kind;
        ModCtrl.IsChecked = (a.Mods & 1) != 0;
        ModShift.IsChecked = (a.Mods & 2) != 0;
        ModAlt.IsChecked = (a.Mods & 4) != 0;
        ModWin.IsChecked = (a.Mods & 8) != 0;
        int ti = Array.FindIndex(ZuoyaX51Layout.Keys, k => k.Vk == (a.Vk == 0 ? key.Vk : a.Vk));
        TargetKeyCombo.SelectedIndex = Math.Max(0, ti);
        MediaCombo.SelectedIndex = Math.Max(0, Array.FindIndex(ZuoyaX51Protocol.Media, m => m.Usage == a.Usage));
        MacroPickCombo.Items.Clear();
        foreach (var m in _store.Macros) MacroPickCombo.Items.Add(m.Name);
        MacroPickCombo.SelectedIndex = Math.Clamp(a.MacroIndex, 0, Math.Max(0, _store.Macros.Count - 1));
        MacroModeCombo.SelectedIndex = Math.Clamp(a.MacroMode, 0, 2);
        _loading = false;
        ShowAssignmentRows();
    }

    private void ShowAssignmentRows()
    {
        string kind = KindCombo.SelectedItem as string ?? "Standard";
        KeyComboRow.Visibility = kind == "Taste" ? Visibility.Visible : Visibility.Collapsed;
        MediaRow.Visibility = kind == "Medien" ? Visibility.Visible : Visibility.Collapsed;
        MacroRow.Visibility = kind == "Makro" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnAssignmentChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || _selectedKey is not int id) return;
        string kind = KindCombo.SelectedItem as string ?? "Standard";
        ShowAssignmentRows();
        if (kind == "Standard") CurrentProfile.Assignments.Remove(id);
        else
        {
            int mods = (ModCtrl.IsChecked == true ? 1 : 0) | (ModShift.IsChecked == true ? 2 : 0) | (ModAlt.IsChecked == true ? 4 : 0) | (ModWin.IsChecked == true ? 8 : 0);
            CurrentProfile.Assignments[id] = new ZuoyaAssignment
            {
                Kind = kind,
                Mods = mods,
                Vk = TargetKeyCombo.SelectedIndex >= 0 ? ZuoyaX51Layout.Keys[TargetKeyCombo.SelectedIndex].Vk : 0,
                Usage = MediaCombo.SelectedIndex >= 0 ? ZuoyaX51Protocol.Media[MediaCombo.SelectedIndex].Usage : 0,
                MacroIndex = Math.Max(0, MacroPickCombo.SelectedIndex),
                MacroMode = Math.Max(0, MacroModeCombo.SelectedIndex)
            };
        }
        Changed(); RedrawKeys();
    }

    private void OnAssignmentChanged(object sender, SelectionChangedEventArgs e) => OnAssignmentChanged(sender, (RoutedEventArgs)e);

    private void OnResetAssignmentsClick(object sender, RoutedEventArgs e)
    {
        CurrentProfile.Assignments.Clear();
        Changed(); RedrawKeys();
        if (_selectedKey is not null) LoadAssignment();
    }

    // ===================== Makros =====================

    private ZuoyaMacro? CurrentMacro => MacroList.SelectedIndex >= 0 && MacroList.SelectedIndex < _store.Macros.Count ? _store.Macros[MacroList.SelectedIndex] : null;

    private void LoadMacroList(int? select = null)
    {
        _loading = true;
        MacroList.Items.Clear();
        foreach (var m in _store.Macros) MacroList.Items.Add($"{m.Name}  ({m.Steps.Count})");
        MacroCountText.Text = $"Makros ({_store.Macros.Count}/{ZuoyaX51Protocol.MacroSlots})";
        if (_store.Macros.Count > 0) MacroList.SelectedIndex = Math.Clamp(select ?? 0, 0, _store.Macros.Count - 1);
        _loading = false;
        LoadMacro();
    }

    private void LoadMacro()
    {
        _loading = true;
        var m = CurrentMacro;
        MacroEditor.IsEnabled = m is not null;
        MacroNameBox.Text = m?.Name ?? "";
        MacroRepeatBox.Text = (m?.Repeat ?? 1).ToString();
        int sel = StepList.SelectedIndex;
        StepList.Items.Clear();
        if (m is not null)
            for (int i = 0; i < m.Steps.Count; i++)
            {
                var s = m.Steps[i];
                StepList.Items.Add($"{i + 1}. {(s.Down ? "▼ drücken" : "▲ loslassen")}  {KeyName(s.Vk)}   dann {s.DelayMs} ms");
            }
        if (sel >= 0 && sel < StepList.Items.Count) StepList.SelectedIndex = sel;
        _loading = false;
    }

    private static string KeyName(int vk) => ZuoyaX51Layout.Keys.FirstOrDefault(k => k.Vk == vk)?.Name ?? vk switch
    {
        0xF0 => "Maus links", 0xF1 => "Maus Mitte", 0xF2 => "Maus rechts", 0x10 or 0xA0 => "Umschalt", 0x11 or 0xA2 => "Strg", 0x12 or 0xA4 => "Alt",
        _ => $"Taste 0x{vk:X2}"
    };

    private void OnMacroSelected(object sender, SelectionChangedEventArgs e) { if (!_loading) LoadMacro(); }

    private void OnMacroNew(object sender, RoutedEventArgs e)
    {
        if (_store.Macros.Count >= ZuoyaX51Protocol.MacroSlots) { MessageText.Text = "Die maximale Anzahl Makros ist erreicht."; return; }
        _store.Macros.Add(new ZuoyaMacro { Name = $"Makro {_store.Macros.Count + 1}" });
        Changed(); LoadMacroList(_store.Macros.Count - 1);
    }

    private void OnMacroDelete(object sender, RoutedEventArgs e)
    {
        int i = MacroList.SelectedIndex;
        if (i < 0) return;
        _store.Macros.RemoveAt(i);
        foreach (var p in _store.Profiles)
            foreach (var a in p.Assignments.Values.Where(a => a.Kind == "Makro"))
                if (a.MacroIndex == i) a.Kind = "Standard"; else if (a.MacroIndex > i) a.MacroIndex--;
        Changed(); LoadMacroList(Math.Max(0, i - 1));
    }

    private void OnMacroNameChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || CurrentMacro is not { } m) return;
        m.Name = MacroNameBox.Text;
        Changed();
        int i = MacroList.SelectedIndex;
        _loading = true; MacroList.Items[i] = $"{m.Name}  ({m.Steps.Count})"; MacroList.SelectedIndex = i; _loading = false;
    }

    private void OnMacroRepeatChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || CurrentMacro is not { } m) return;
        if (int.TryParse(MacroRepeatBox.Text, out var n)) { m.Repeat = Math.Clamp(n, 1, 999); Changed(); }
    }

    private void OnMacroClearSteps(object sender, RoutedEventArgs e)
    {
        if (CurrentMacro is not { } m) return;
        m.Steps.Clear(); Changed(); LoadMacroList(MacroList.SelectedIndex);
    }

    private void OnMacroDeleteStep(object sender, RoutedEventArgs e)
    {
        if (CurrentMacro is not { } m || StepList.SelectedIndex < 0) return;
        m.Steps.RemoveAt(StepList.SelectedIndex); Changed(); LoadMacroList(MacroList.SelectedIndex);
    }

    private void OnStepDelayChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || CurrentMacro is not { } m || StepList.SelectedIndex < 0) return;
        if (int.TryParse(StepDelayBox.Text, out var ms) && StepList.SelectedIndex < m.Steps.Count)
        {
            m.Steps[StepList.SelectedIndex].DelayMs = Math.Clamp(ms, 3, 60000);
            Changed();
        }
    }

    private void OnRecordChanged(object sender, RoutedEventArgs e)
    {
        bool rec = RecordToggle.IsChecked == true;
        RecordHint.Visibility = rec ? Visibility.Visible : Visibility.Collapsed;
        RecordToggle.Content = rec ? "■ Stopp" : "● Aufnehmen";
        _held.Clear();
        _lastRecordEvent = DateTime.UtcNow;
        if (rec) Focus();
        else LoadMacroList(MacroList.SelectedIndex);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e) => Record(e, true);
    private void OnPreviewKeyUp(object sender, KeyEventArgs e) => Record(e, false);

    private void Record(KeyEventArgs e, bool down)
    {
        if (RecordToggle.IsChecked != true || CurrentMacro is not { } m) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (down && !_held.Add(key)) { e.Handled = true; return; }
        if (!down) _held.Remove(key);
        int vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0 || m.Steps.Count >= 60) return;
        var now = DateTime.UtcNow;
        int delay = (int)Math.Clamp((now - _lastRecordEvent).TotalMilliseconds, 3, 60000);
        _lastRecordEvent = now;
        if (m.Steps.Count > 0) m.Steps[^1].DelayMs = delay;
        m.Steps.Add(new ZuoyaMacroStep { Vk = vk, Down = down, DelayMs = 30 });
        Changed();
        e.Handled = true;
        LoadMacro();
    }
}
