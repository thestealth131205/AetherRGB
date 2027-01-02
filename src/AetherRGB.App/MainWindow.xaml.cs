using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
using AetherRGB.Api;
using AetherRGB.Core.Chroma;
using AetherRGB.Core.Screen;
using AetherRGB.Core.Panels;
using AetherRGB.Core.Sensors;
using AetherRGB.App.Panels;
using AetherRGB.Core.Config;
using AetherRGB.Core.Devices;
using AetherRGB.Core.Diagnostics;
using AetherRGB.Core.Effects;
using AetherRGB.Core.Effects.Custom;
using AetherRGB.Core.Layout;
using AetherRGB.Core.Update;
using AetherRGB.Providers.HomeAssistant;
using AetherRGB.Providers.MsiMysticLight;
using AetherRGB.Providers.OpenRGB;
using AetherRGB.Providers.Redragon;
using AetherRGB.Providers.Nollie;
using AetherRGB.Providers.AsRockPolychrome;
using AetherRGB.Providers.Arctic;
using AetherRGB.Providers.AmdWraithPrism;
using AetherRGB.Providers.MsiMonitor;
using AetherRGB.Providers.AsusLegacyUsb;
using AetherRGB.Providers.AsusAuraCore;
using AetherRGB.Providers.AsusAuraUsb;
using AetherRGB.Providers.MsiMotherboard;
using AetherRGB.Providers.AsRockSmbus;
using AetherRGB.Providers.FanBus;
using AetherRGB.Providers.EneSmbus;
using AetherRGB.Providers.ZuoyaX51;
using AetherRGB.Providers.PreyonLongClaw;
using AetherRGB.Providers.ThinkPad;
using AetherRGB.Providers.Wled;

namespace AetherRGB.App;

/// <summary>Zeile für die WLED-Instanzliste in der Einstellungen-Seite.</summary>
public sealed class WledRow
{
    public required string Name { get; init; }
    public required string Host { get; init; }
}

public partial class MainWindow : Window
{
    private AppConfig _config;
    private DeviceRegistry _registry = new();
    private readonly CanvasEffectEngine _engine;
    private readonly SceneCollection _scenes = SceneCollection.LoadOrCreateDefault();
    private readonly LedShapeStore _shapes = LedShapeStore.LoadOrCreateDefault();
    private readonly DeviceNameStore _deviceNames = DeviceNameStore.LoadOrCreateDefault();
    private readonly CustomEffectStore _customEffects = new();
    private LocalApiHost? _api;
    private ChromaRestServer? _chromaRest;
    private readonly ScreenProfileStore _screenProfiles = new();
    private ScreenCaptureService? _screenCapture;
    private ScreenRegionEditorWindow? _screenEditor;
    private GameProfileWatcher? _gameProfileWatcher;
    private SensorPanelService? _sensorPanels;
    private CoolingService? _cooling;
    private AetherMouse.Bridge.AetherMouseService? _aetherMouse;
    private readonly System.Windows.Threading.DispatcherTimer _screenStatusTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    /// <summary>Prüft im Hintergrund regelmäßig erneut auf neue Geräte (z. B. einen gerade
    /// eingesteckten Nollie-ARGB-Hub oder ein neu gestartetes OpenRGB) — ohne dass "Geräte suchen"
    /// von Hand geklickt werden muss. Läuft nur an, solange mindestens ein Provider noch nicht
    /// verbunden ist; sobald alle verbunden sind, bleibt sie stumm und kostet nichts.</summary>
    private readonly System.Windows.Threading.DispatcherTimer _deviceRescanTimer = new() { Interval = TimeSpan.FromSeconds(20) };
    private ChromaBridgeListener? _chromaBridge;
    private MsiMysticLightDeviceProvider? _msiProvider;
    private RedragonDeviceProvider? _redragonProvider;
    private NollieDeviceProvider? _nollieProvider;
    private PolychromeDeviceProvider? _polychromeProvider;
    private ArcticDeviceProvider? _arcticProvider;
    private WraithPrismDeviceProvider? _amdWraithPrismProvider;
    private MsiMonitorDeviceProvider? _msiMonitorProvider;
    private AsusLegacyUsbDeviceProvider? _asusLegacyUsbProvider;
    private AuraCoreDeviceProvider? _asusAuraCoreProvider;
    private AuraUsbDeviceProvider? _asusAuraUsbProvider;
    private MsiMotherboardDeviceProvider? _msiMotherboardProvider;
    private AsRockSmbusDeviceProvider? _asRockSmbusProvider;
    private FanBusDeviceProvider? _fanBusProvider;
    private EneDramDeviceProvider? _eneDramProvider;
    private ZuoyaX51DeviceProvider? _zuoyaProvider;
    private readonly ZuoyaStore _zuoyaStore = ZuoyaStore.LoadOrCreate();
    private PreyonLongClawDeviceProvider? _preyonProvider;
    private readonly MsiBoardInfo? _msiBoard = MsiBoardDetector.Detect();
    private readonly RepairService _repair = new();
    private readonly UpdateChecker _updateChecker = new();
    private readonly List<WledRow> _wledRows = new();
    private Forms.NotifyIcon? _trayIcon;
    private bool _isExiting;
    /// <summary>Per Autostart mit <see cref="Autostart.MinimizedArgument"/> gestartet: gleich in den Tray.</summary>
    private readonly bool _startMinimized;
    private readonly ObservableCollection<LogEntry> _log = new();
    private const int MaxLogEntries = 3000;
    private int _logWarnings, _logErrors;

    private static string AppVersion => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
    private static bool IsInstalled => File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    public MainWindow(bool startMinimized = false)
    {
        _startMinimized = startMinimized;
        if (startMinimized)
        {
            // Loaded (Geräte verbinden, Engine starten) kommt nur, wenn das Fenster gezeigt wird — also
            // minimiert und ohne Fokus zeigen und in Loaded gleich in den Tray verstecken.
            WindowState = WindowState.Minimized;
            ShowActivated = false;
        }
        InitializeComponent();
        LogList.ItemsSource = _log;

        CleanupOldPortableExe();
        _config = AppConfig.LoadOrCreateDefault();
        LogStartupInfo();
        _engine = new CanvasEffectEngine(_registry);
        _engine.SetScenes(_scenes);
        _engine.SetShapes(_shapes);
        _engine.SendError += (deviceId, error) => Log($"Senden an {deviceId} fehlgeschlagen: {error}", LogLevel.Warning);
        _engine.Statistics += message => Log(message, LogLevel.Debug);

        // Eigene Effekte vor dem Effekte-Panel laden, damit gespeicherte Fenster ihren Effekt gleich finden.
        _customEffects.Log += (level, msg) => Log(msg, level);
        try
        {
            _customEffects.LoadAll();
            _customEffects.StartWatching();
            Log($"Eigene Effekte: {_customEffects.Effects.Count} in {_customEffects.Directory}", LogLevel.Debug);
        }
        catch (Exception ex) { Log("Eigene Effekte konnten nicht geladen werden: " + ExceptionText.Describe(ex), LogLevel.Warning); }

        InitializeScreenSync();
        InitializeSensorPanels();
        InitializeCooling();
        InitializeAetherMouse();

        InitializeProfiles();
        EffectsPanel.LogMessage += Log;
        KeyboardsPanel.EnabledChanged += OnKeyboardsEnabledChanged;
        EffectsPanel.AddWledDevicesAsync = AddWledDevicesAsync;
        EffectsPanel.OpenScreenSync = OpenScreenEditor;
        EffectsPanel.Initialize(_engine, _scenes, _shapes, _customEffects, _profiles, _deviceNames);

        LoadSettingsIntoUi();
        InitializeTrayIcon();
        StartProfiles();
        ChromaHub.Shared.Log += (level, msg) => Log("[Chroma] " + msg, level);
        ApplyChroma();
        Closing += OnWindowClosing;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;

        try
        {
            BuildProviders();
        }
        catch (Exception ex)
        {
            // Ein fehlerhafter Provider (z. B. nicht erreichbares OpenRGB/HA, falsch konfigurierter
            // Port) darf die ganze App nicht mit in den Abgrund reißen — lieber sichtbar loggen und
            // mit den übrigen, funktionierenden Providern weiterlaufen.
            Log("Fehler beim Aufbau der Geräte-Provider: " + ExceptionText.Describe(ex), LogLevel.Error);
        }

        Loaded += async (_, _) =>
        {
            if (_startMinimized)
            {
                Hide();
                if (_trayIcon is not null) _trayIcon.Visible = true;
                Log("Minimiert gestartet (Autostart) — Fenster über das Tray-Symbol neben der Uhr öffnen.");
            }
            ApplyAutostart();
            _sensorPanels?.Apply();

            try
            {
                bool msiChanged = AskMsiBackendIfNeeded();
                if (_isExiting) return; // Neustart als Administrator läuft bereits.
                // Mainboard-RGB-Zugriff (USB-HID wie ASRock Polychrome, SMBus) sowie ggf. MSI SDK/
                // Lüftersteuerung brauchen Adminrechte — ohne sie liefert weder LEDKeeper2
                // (MLAPI_GetDeviceInfo → Timeout) noch LibreHardwareMonitor (WinRing0-Treiber) noch der
                // HID-Zugriff auf Mainboard-Header vollständige/korrekte Daten. Bei jedem Start anbieten,
                // bis entweder elevated gestartet wird oder der Nutzer explizit ablehnt.
                if (!msiChanged && !MsiBoardDetector.IsElevated())
                {
                    var reasons = AdminRequiredReasons();
                    if (reasons.Count > 0)
                    {
                        Log("AetherRGB läuft ohne Administratorrechte — benötigt für: " + string.Join(", ", reasons), LogLevel.Warning);
                        if (OfferElevatedRestart(reasons)) return;
                    }
                }
                if (msiChanged) await RebuildProvidersAndReconnectAsync();
                // Nach dem Update auf Konfig-Version 3: die bisher pauschal eingeschalteten Geräteklassen
                // einmal prüfen und nur die mit echten Geräten wieder einschalten.
                else if (_config.RecheckProviderIds.Count > 0)
                {
                    var recheck = _config.RecheckProviderIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
                    _config.RecheckProviderIds.Clear();
                    await DetectAndConnectAsync(d => recheck.Contains(d.ProviderId), saveAlways: true);
                }
                else await ConnectAndRefreshAsync();
            }
            catch (Exception ex) { Log("Fehler beim Verbinden/Suchen von Geräten: " + ExceptionText.Describe(ex), LogLevel.Error); }

            _deviceRescanTimer.Tick += async (_, _) =>
            {
                // Still im Hintergrund — nicht erneut versuchen, solange schon eine Suche läuft
                // (Klick auf "Geräte suchen" oder Einstellungen gespeichert), und nur dann, wenn
                // wirklich noch ein Provider fehlt (z. B. Hub noch nicht eingesteckt, OpenRGB noch
                // nicht gestartet) — sind schon alle verbunden, kostet der Tick praktisch nichts.
                if (_refreshing || _registry.Providers.Count == 0) return;
                if (_registry.Providers.All(p => p.IsConnected)) return;
                try { await ConnectAndRefreshAsync(); }
                catch (Exception ex) { Log("Hintergrund-Gerätesuche fehlgeschlagen: " + ExceptionText.Describe(ex), LogLevel.Debug); }
            };
            _deviceRescanTimer.Start();

            // Die Engine läuft dauerhaft; was tatsächlich an die LEDs geht, steuert jedes
            // Effekt-Fenster selbst (Abspielen/Pausieren).
            _engine.Start();
        };
    }

    // ===================== Taskleiste / System-Tray =====================

    /// <summary>Lädt das eingebettete Logo in Tray-Größe; fällt auf das Windows-Standardsymbol zurück.</summary>
    private static Drawing.Icon LoadTrayIcon()
    {
        using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("AetherRGB.ico");
        return stream is null
            ? Drawing.SystemIcons.Application
            : new Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
    }

    private void InitializeTrayIcon()
    {
        try
        {
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Öffnen", null, (_, _) => RestoreFromTray());
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Beenden", null, (_, _) => ExitFromTray());

            _trayIcon = new Forms.NotifyIcon
            {
                Icon = LoadTrayIcon(),
                Text = "AetherRGB",
                Visible = false,
                ContextMenuStrip = menu
            };
            _trayIcon.DoubleClick += (_, _) => RestoreFromTray();
        }
        catch (Exception ex)
        {
            Log("Tray-Symbol konnte nicht erstellt werden: " + ExceptionText.Describe(ex), LogLevel.Warning);
        }
    }

    /// <summary>Ein zweiter Start von AetherRGB (z. B. über das Startmenü, während die App im Tray läuft)
    /// holt dieses Fenster nach vorn.</summary>
    public void ShowFromOtherInstance()
    {
        if (_isExiting) return;
        RestoreFromTray();
        Topmost = true;  // Windows lässt Hintergrundprozesse sonst nicht in den Vordergrund
        Topmost = false;
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        if (_trayIcon is not null) _trayIcon.Visible = false;
    }

    private void ExitFromTray()
    {
        _isExiting = true;
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
        Close();
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_isExiting) return;

        // Schließen minimiert nur noch in die Taskleiste bei der Uhr, statt die App zu beenden —
        // "Beenden" im Tray-Menü ist der einzige echte Exit-Weg.
        e.Cancel = true;
        Hide();
        if (_trayIcon is not null) _trayIcon.Visible = true;
    }

    // ===================== Seiten-Navigation (immer offene Sidebar) =====================

    private void OnNavClick(object sender, RoutedEventArgs e)
    {
        foreach (var btn in new[] { NavDevicesButton, NavEffectsButton, NavKeyboardsButton, NavMouseButton, NavSettingsButton })
            btn.Tag = null;

        PageDevices.Visibility = Visibility.Collapsed;
        PageEffects.Visibility = Visibility.Collapsed;
        PageKeyboards.Visibility = Visibility.Collapsed;
        PageMouse.Visibility = Visibility.Collapsed;
        PageSettings.Visibility = Visibility.Collapsed;

        if (sender == NavDevicesButton) { PageDevices.Visibility = Visibility.Visible; NavDevicesButton.Tag = "Active"; }
        else if (sender == NavEffectsButton) { PageEffects.Visibility = Visibility.Visible; NavEffectsButton.Tag = "Active"; }
        else if (sender == NavKeyboardsButton) { PageKeyboards.Visibility = Visibility.Visible; NavKeyboardsButton.Tag = "Active"; }
        else if (sender == NavMouseButton) { PageMouse.Visibility = Visibility.Visible; NavMouseButton.Tag = "Active"; }
        else if (sender == NavSettingsButton) { PageSettings.Visibility = Visibility.Visible; NavSettingsButton.Tag = "Active"; }
    }

    // ===================== Provider-Aufbau =====================

    private void BuildProviders()
    {
        _registry = new DeviceRegistry();
        // Ohne das würde die Engine nach "Einstellungen speichern" weiter an die alte, bereits
        // entsorgte Registry senden.
        _engine.SetRegistry(_registry);
        _registry.ProviderError += (providerId, ex) => Log($"[{providerId}] {ExceptionText.Describe(ex)}", LogLevel.Error);
        _registry.ProviderTimedOut += (provider, limit) => Log(
            $"[{provider.ProviderId}] antwortet nicht innerhalb von {limit.TotalSeconds:0} s — übersprungen, die Gerätesuche läuft ohne ihn weiter. " +
            "Wird er später fertig, erscheinen seine Geräte bei der nächsten Suche.", LogLevel.Warning);
        _registry.ProviderConnectFinished += (provider, elapsed) => Log(
            $"[{provider.ProviderId}] {(provider.IsConnected ? "verbunden" : "nicht verbunden")} ({elapsed.TotalMilliseconds:0} ms)",
            provider.IsConnected ? LogLevel.Info : LogLevel.Warning);
        _msiProvider = null;
        _redragonProvider = null;
        _nollieProvider = null;
        _polychromeProvider = null;
        _zuoyaProvider = null;

        if (_config.OpenRgb.Enabled)
            _registry.Register(new OpenRgbDeviceProvider(_config.OpenRgb.Host, _config.OpenRgb.Port));

        if (_config.WledInstances.Count > 0)
            _registry.Register(new WledDeviceProvider(_config.WledInstances.Select(w => (w.Name, w.Host)))
            {
                UseUdpRealtime = _config.WledUseUdpRealtime
            });

        if (_config.HomeAssistant.Enabled && !string.IsNullOrWhiteSpace(_config.HomeAssistant.LongLivedToken))
            _registry.Register(new HomeAssistantDeviceProvider(_config.HomeAssistant.BaseUrl, _config.HomeAssistant.LongLivedToken)
            {
                MinUpdateInterval = TimeSpan.FromSeconds(_config.HomeAssistant.MinUpdateIntervalSeconds),
                UseTransition = _config.HomeAssistant.UseTransition
            });

        switch (_config.MsiMysticLight.Backend)
        {
            case MsiBackend.MysticLightSdk:
                var sdkProvider = new MsiMysticLightSdkDeviceProvider
                {
                    DllPath = string.IsNullOrWhiteSpace(_config.MsiMysticLight.SdkDllPath) ? null : _config.MsiMysticLight.SdkDllPath,
                    MaxUpdatesPerSecond = _config.MsiMysticLight.SdkMaxUpdatesPerSecond,
                    PerLed = _config.MsiMysticLight.SdkPerLed,
                    SendOnlyUsedLeds = _config.MsiMysticLight.SdkSendOnlyUsedLeds
                };
                _registry.Register(sdkProvider);
                break;
            case MsiBackend.DirectHid:
                _msiProvider = new MsiMysticLightDeviceProvider { LedCountOverride = _config.MsiMysticLight.LedCountOverride };
                _registry.Register(_msiProvider);
                break;
        }

        if (_config.Redragon.Enabled)
        {
            _redragonProvider = new RedragonDeviceProvider
            {
                LedCountOverride = _config.Redragon.LedCountOverride,
                VendorIdOverride = _config.Redragon.VendorIdOverride,
                ProductIdOverride = _config.Redragon.ProductIdOverride
            };
            _registry.Register(_redragonProvider);
        }

        if (_config.Nollie.Enabled)
        {
            _nollieProvider = new NollieDeviceProvider { LedsPerChannelOverride = _config.Nollie.LedsPerChannelOverride, TargetFps = _config.Nollie.TargetFps };
            _registry.Register(_nollieProvider);
        }

        if (_config.AsRockPolychrome.Enabled)
        {
            _polychromeProvider = new PolychromeDeviceProvider(_config.AsRockPolychrome.StaticMode);
            _registry.Register(_polychromeProvider);
        }

        if (_config.Arctic.Enabled)
        {
            _arcticProvider = new ArcticDeviceProvider();
            _registry.Register(_arcticProvider);
        }

        if (_config.AmdWraithPrism.Enabled)
        {
            _amdWraithPrismProvider = new WraithPrismDeviceProvider();
            _registry.Register(_amdWraithPrismProvider);
        }

        if (_config.MsiMonitor.Enabled)
        {
            _msiMonitorProvider = new MsiMonitorDeviceProvider();
            _registry.Register(_msiMonitorProvider);
        }

        if (_config.AsusLegacyUsb.Enabled)
        {
            _asusLegacyUsbProvider = new AsusLegacyUsbDeviceProvider();
            _registry.Register(_asusLegacyUsbProvider);
        }

        if (_config.AsusAuraCore.Enabled)
        {
            _asusAuraCoreProvider = new AuraCoreDeviceProvider();
            _registry.Register(_asusAuraCoreProvider);
        }

        if (_config.AsusAuraUsb.Enabled)
        {
            _asusAuraUsbProvider = new AuraUsbDeviceProvider { AddressableLedCountOverride = _config.AsusAuraUsb.AddressableLedCountOverride };
            _registry.Register(_asusAuraUsbProvider);
        }

        if (_config.MsiMotherboard.Enabled)
        {
            _msiMotherboardProvider = CreateMsiMotherboardProvider();
            _registry.Register(_msiMotherboardProvider);
        }

        // EXPERIMENTELL/UNGETESTET — siehe AsRockSmbusDeviceProvider-Klassenkommentar. Opt-in über
        // AsRockSmbusConfig.Enabled (Standard: false). Der PawnIO-Transport selbst bleibt ohne echte
        // Testhardware ungetestet (siehe PawnIoSmBusTransport) und braucht zusätzlich ein vom Nutzer
        // manuell ausgewähltes Chipsatz-Modul (AsRockSmbusConfig.ModulePath) sowie — vor dem ersten
        // ECHTEN Verbindungsversuch, nicht nur beim Aktivieren der Checkbox — eine Risikobestätigung
        // (ConfirmAsRockSmbusRisk).
        if (_config.AsRockSmbus.Enabled)
        {
            _asRockSmbusProvider = new AsRockSmbusDeviceProvider(_config.AsRockSmbus.ModulePath)
            {
                ConfirmRealAccess = ConfirmAsRockSmbusRisk
            };
            _registry.Register(_asRockSmbusProvider);
        }

        if (_config.FanBus.Enabled)
        {
            _fanBusProvider = new FanBusDeviceProvider { ComPort = _config.FanBus.ComPort };
            _registry.Register(_fanBusProvider);
        }

        // ENE-RGB-Arbeitsspeicher direkt am AMD-Chipsatz-SMBus (am MSI B550 Gaming Plus gegen echte
        // Hardware geprüft). Opt-in, weil derselbe Bus RAM-SPD und Sensoren trägt.
        _eneDramProvider = null;
        if (_config.EneDram.Enabled)
        {
            _eneDramProvider = CreateEneDramProvider();
            _registry.Register(_eneDramProvider);
        }

        if (_config.ZuoyaX51.Enabled)
        {
            _zuoyaProvider = new ZuoyaX51DeviceProvider(_zuoyaStore) { MaxFps = _config.ZuoyaX51.MaxFps };
            _registry.Register(_zuoyaProvider);
        }

        // PREYON Long Claw: Alternative zur Zuoya X51, je nach erkannter Hardware aktiviert
        // (siehe DetectableProviders) — Protokoll noch nicht implementiert, siehe
        // AetherRGB.Providers.PreyonLongClaw.PreyonLongClawProtocol.
        if (_config.PreyonLongClaw.Enabled)
        {
            _preyonProvider = new PreyonLongClawDeviceProvider
            {
                VendorIdOverride = _config.PreyonLongClaw.VendorIdOverride,
                ProductIdOverride = _config.PreyonLongClaw.ProductIdOverride
            };
            _registry.Register(_preyonProvider);
        }

        if (_config.ThinkPadBacklight.Enabled)
            _registry.Register(new ThinkPadBacklightDeviceProvider());

        // AetherMouse: Beleuchtung der Maus über die Bridge (gibt es nur, wenn die Bridge eingeschaltet ist)
        if (_aetherMouse is not null)
            _registry.Register(new AetherMouseDeviceProvider(_aetherMouse));
        KeyboardsPanel?.Attach(_zuoyaStore, _zuoyaProvider, _config.ZuoyaX51.Enabled);

        _ = _api?.StopAsync();
        if (_config.LocalApi.Enabled)
        {
            _api = new LocalApiHost(_registry, _config.LocalApi.Port) { Profiles = _profileControl };
            _ = _api.StartAsync().ContinueWith(t =>
            {
                if (t.Exception is not null)
                    Log($"Lokale API konnte Port {_config.LocalApi.Port} nicht binden: {ExceptionText.Describe(t.Exception)}", LogLevel.Error);
                else
                    Log($"Lokale API läuft auf http://127.0.0.1:{_config.LocalApi.Port}/api — keine Verbindung nach außen.");
            });
        }

        // Alle Provider-Details (Verbindungsversuche, Fehlergründe) landen in der Log-Leiste.
        foreach (var provider in _registry.Providers.OfType<IProviderLog>())
        {
            var id = ((IDeviceProvider)provider).ProviderId;
            provider.Log += (level, msg) => Log($"[{id}] {msg}", level);
        }

        Log($"Provider aktiv: {string.Join(", ", _registry.Providers.Select(p => p.ProviderId))}" +
            (_registry.Providers.Count == 0 ? " (keiner — in den Einstellungen mindestens einen aktivieren)" : ""),
            _registry.Providers.Count == 0 ? LogLevel.Warning : LogLevel.Info);
    }

    private async void OnKeyboardsEnabledChanged(bool enabled)
    {
        _config.ZuoyaX51.Enabled = enabled;
        _config.Save();
        await RebuildProvidersAndReconnectAsync();
    }

    private async Task RebuildProvidersAndReconnectAsync()
    {
        await _registry.DisposeAsync();
        BuildProviders();
        await ConnectAndRefreshAsync();
    }

    /// <summary>Nach Windows-Standby (S3) oder Ruhezustand sind USB-Geräte (OpenRGB, HID-Hubs wie
    /// Nollie, Zuoya-Tastatur, Redragon-Maus) neu enumeriert — ihre alten Handles/Sockets sind tot,
    /// aber kein Provider bemerkt das selbst (IsConnected bleibt true, Senden schlägt nur still fehl).
    /// Ohne diesen Neuaufbau bleibt die Engine für immer an toten Verbindungen hängen, und die Geräte
    /// fallen auf ihr eigenes Firmware-Standardmuster zurück (oft eine einzelne Farbe wie Blau).</summary>
    private async void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode != Microsoft.Win32.PowerModes.Resume) return;
        Log("Windows ist aus dem Standby zurück — Geräteverbindungen werden neu aufgebaut.", LogLevel.Info);
        // USB-Geräte brauchen nach dem Aufwachen einen Moment, bis Windows sie neu enumeriert hat;
        // ein sofortiger Verbindungsversuch würde sie oft noch nicht finden.
        await Task.Delay(TimeSpan.FromSeconds(5));
        if (_isExiting) return;
        try { await RebuildProvidersAndReconnectAsync(); }
        catch (Exception ex) { Log("Neuaufbau nach Standby fehlgeschlagen: " + ExceptionText.Describe(ex), LogLevel.Error); }
    }

    private bool _refreshing;

    private async Task ConnectAndRefreshAsync()
    {
        // Eine Suche kann wegen des MSI-SDK bis zu ~1 min dauern; ein zweiter Klick darf keine
        // parallele Verbindung zu denselben Providern starten.
        if (_refreshing)
        {
            Log("Gerätesuche läuft bereits — bitte warten.");
            return;
        }
        _refreshing = true;
        try { await ConnectAndRefreshCoreAsync(); }
        finally { _refreshing = false; }
    }

    private async Task ConnectAndRefreshCoreAsync()
    {
        StatusText.Text = "Suche Geräte …";
        SidebarStatusText.Text = "Suche Geräte …";
        Log($"Suche Geräte bei {_registry.Providers.Count} Provider(n) …", LogLevel.Debug);
        await _registry.ConnectAllAsync();
        var devices = await _registry.GetAllDevicesAsync();
        LogDevices(devices);

        // Eine Zeile pro Zone/Port, nicht pro physischem USB-Controller — sonst verschwinden mehrere
        // Header an einem einzigen Chip (ASUS Aura, ASRock Polychrome: RGB1/RGB2/ARGB1/...) hinter
        // einer einzigen zusammengefassten Gerätezeile.
        DeviceList.ItemsSource = devices.SelectMany(d => d.Zones.Select(z => new DeviceRow
        {
            Id = d.Id,
            ZoneIndex = z.Index,
            Name = d.Zones.Count > 1 ? $"{d.Name} — {z.Name}" : d.Name,
            Vendor = d.Vendor.ToString(),
            LedCountText = z.LedCount.ToString(),
            StatusText = d.IsOnline ? "Verbunden" : "Offline"
        })).ToList();

        var onlineProviders = _registry.Providers.Count(p => p.IsConnected);
        StatusText.Text = $"{devices.Count} Gerät(e) gefunden — {onlineProviders}/{_registry.Providers.Count} Provider online";
        SidebarStatusText.Text = devices.Count > 0
            ? $"{devices.Count} Gerät(e) verbunden"
            : (_registry.Providers.Count == 0 ? "Kein Provider aktiv" : "Keine Geräte gefunden");

        EffectsPanel.SetDevices(devices);
    }

    /// <summary>„Geräte suchen“: prüft zusätzlich alle abgeschalteten Geräteklassen, die sich gefahrlos selbst
    /// erkennen lassen, schaltet die mit gefundenen Geräten ein und verbindet dann alle aktiven Provider.</summary>
    private async void OnConnectClick(object sender, RoutedEventArgs e) => await DetectAndConnectAsync(d => d.AutoDetect);

    // ===================== Geräteerkennung =====================

    /// <summary>Geräteklasse, die AetherRGB beim Klick auf „Geräte suchen“ auch im abgeschalteten Zustand prüfen
    /// kann. <see cref="AutoDetect"/> = false: nur beim einmaligen Nachprüfen nach dem Update (OpenRGB — soll nicht
    /// nebenbei eingeschaltet werden, nur weil zufällig ein Server läuft).</summary>
    private sealed record DetectableProvider(string ProviderId, string Name, bool AutoDetect,
        Func<bool> IsEnabled, Action Enable, Func<IDeviceProvider> Create);

    /// <summary>Bewusst NICHT dabei: ASRock-SMBus (Risiko + Modul/Bestätigung nötig), FanBus (COM-Port muss
    /// angegeben werden), MSI SDK und der alte MSI-HID-Rateversuch, Home Assistant und WLED (brauchen Adresse/Token).</summary>
    private IReadOnlyList<DetectableProvider> DetectableProviders() => new DetectableProvider[]
    {
        new("enedram", "RGB-Arbeitsspeicher (ENE)", true, () => _config.EneDram.Enabled, () => _config.EneDram.Enabled = true, CreateEneDramProvider),
        new("msimotherboard", "MSI-Mainboard (USB-HID)", true, () => _config.MsiMotherboard.Enabled, () => _config.MsiMotherboard.Enabled = true, CreateMsiMotherboardProvider),
        new("asrock-polychrome", "ASRock Polychrome USB", true, () => _config.AsRockPolychrome.Enabled, () => _config.AsRockPolychrome.Enabled = true, () => new PolychromeDeviceProvider(_config.AsRockPolychrome.StaticMode)),
        new("asusauraUsb", "ASUS Aura USB", true, () => _config.AsusAuraUsb.Enabled, () => _config.AsusAuraUsb.Enabled = true,
            () => new AuraUsbDeviceProvider { AddressableLedCountOverride = _config.AsusAuraUsb.AddressableLedCountOverride }),
        new("asusauracore", "ASUS Aura Core", true, () => _config.AsusAuraCore.Enabled, () => _config.AsusAuraCore.Enabled = true, () => new AuraCoreDeviceProvider()),
        new("asuslegacyusb", "ASUS Legacy USB", true, () => _config.AsusLegacyUsb.Enabled, () => _config.AsusLegacyUsb.Enabled = true, () => new AsusLegacyUsbDeviceProvider()),
        new("nollie", "Nollie-ARGB-Hub", true, () => _config.Nollie.Enabled, () => _config.Nollie.Enabled = true,
            () => new NollieDeviceProvider { LedsPerChannelOverride = _config.Nollie.LedsPerChannelOverride, TargetFps = _config.Nollie.TargetFps }),
        new("arctic", "Arctic RGB Controller", true, () => _config.Arctic.Enabled, () => _config.Arctic.Enabled = true, () => new ArcticDeviceProvider()),
        new("amdwraithprism", "AMD Wraith Prism", true, () => _config.AmdWraithPrism.Enabled, () => _config.AmdWraithPrism.Enabled = true, () => new WraithPrismDeviceProvider()),
        new("msimonitor", "MSI-Monitor", true, () => _config.MsiMonitor.Enabled, () => _config.MsiMonitor.Enabled = true, () => new MsiMonitorDeviceProvider()),
        new("redragon", "Redragon-Maus", true, () => _config.Redragon.Enabled, () => _config.Redragon.Enabled = true,
            () => new RedragonDeviceProvider
            {
                LedCountOverride = _config.Redragon.LedCountOverride,
                VendorIdOverride = _config.Redragon.VendorIdOverride,
                ProductIdOverride = _config.Redragon.ProductIdOverride
            }),
        new("thinkpad", "ThinkPad-Tastaturbeleuchtung", true, () => _config.ThinkPadBacklight.Enabled, () => _config.ThinkPadBacklight.Enabled = true,
            () => new ThinkPadBacklightDeviceProvider()),
        new("zuoyax51", "Zuoya-X51-Tastatur", true, () => _config.ZuoyaX51.Enabled, () => _config.ZuoyaX51.Enabled = true,
            () => new ZuoyaX51DeviceProvider(_zuoyaStore) { MaxFps = _config.ZuoyaX51.MaxFps }),
        // Alternative zur Zuoya X51 — solange die Vendor-ID unbekannt ist (0), findet die Prüfung nichts
        // und schaltet nichts fälschlich ein; sobald VendorIdOverride in den Einstellungen gesetzt ist,
        // greift dieselbe automatische Erkennung wie bei den anderen Geräteklassen.
        new("preyonlongclaw", "PREYON Long Claw", true, () => _config.PreyonLongClaw.Enabled, () => _config.PreyonLongClaw.Enabled = true,
            () => new PreyonLongClawDeviceProvider
            {
                VendorIdOverride = _config.PreyonLongClaw.VendorIdOverride,
                ProductIdOverride = _config.PreyonLongClaw.ProductIdOverride
            }),
        new("openrgb", "OpenRGB-Server", false, () => _config.OpenRgb.Enabled, () => _config.OpenRgb.Enabled = true,
            () => new OpenRgbDeviceProvider(_config.OpenRgb.Host, _config.OpenRgb.Port)),
    };

    /// <summary>Prüft die abgeschalteten Geräteklassen aus <paramref name="filter"/> mit eigenen, kurzlebigen
    /// Provider-Instanzen (die laufenden bleiben unberührt), schaltet die mit gefundenen Geräten ein und
    /// verbindet danach alle aktiven Provider.</summary>
    private async Task DetectAndConnectAsync(Func<DetectableProvider, bool> filter, bool saveAlways = false)
    {
        if (_refreshing)
        {
            Log("Gerätesuche läuft bereits — bitte warten.");
            return;
        }

        var found = new List<string>();
        _refreshing = true;
        try
        {
            var candidates = DetectableProviders().Where(d => filter(d) && !d.IsEnabled()).ToList();
            if (candidates.Count > 0)
            {
                StatusText.Text = "Prüfe, welche Geräte angeschlossen sind …";
                SidebarStatusText.Text = "Suche Geräte …";
                Log($"Prüfe {candidates.Count} abgeschaltete Geräteklasse(n): {string.Join(", ", candidates.Select(c => c.Name))}", LogLevel.Debug);
                foreach (var candidate in candidates)
                {
                    if (await ProbeAsync(candidate))
                    {
                        candidate.Enable();
                        found.Add(candidate.Name);
                    }
                }
            }
        }
        finally { _refreshing = false; }

        if (found.Count > 0 || saveAlways)
        {
            _config.Save();
            LoadSettingsIntoUi();
        }
        if (found.Count > 0)
        {
            Log("Neu gefunden und eingeschaltet: " + string.Join(", ", found));
            await RebuildProvidersAndReconnectAsync();
        }
        else await ConnectAndRefreshAsync();
    }

    /// <summary>True, wenn ein frischer Provider dieser Klasse verbindet und mindestens ein Gerät meldet.</summary>
    private async Task<bool> ProbeAsync(DetectableProvider candidate)
    {
        IDeviceProvider? provider = null;
        try
        {
            provider = candidate.Create();
            // Meldungen der Probe nur als Debug — „nicht gefunden“ ist hier der Normalfall, keine Warnung.
            if (provider is IProviderLog providerLog)
                providerLog.Log += (_, msg) => Log($"[{candidate.ProviderId}/suche] {msg}", LogLevel.Debug);

            var probe = provider;
            await Task.Run(() => probe.ConnectAsync()).WaitAsync(TimeSpan.FromSeconds(20));
            if (!provider.IsConnected) return false;
            var devices = await Task.Run(() => probe.GetDevicesAsync()).WaitAsync(TimeSpan.FromSeconds(10));
            return devices.Count > 0;
        }
        catch (Exception ex)
        {
            Log($"[{candidate.ProviderId}/suche] {ExceptionText.Describe(ex)}", LogLevel.Debug);
            return false;
        }
        finally
        {
            if (provider is not null)
            {
                try { await provider.DisposeAsync(); }
                catch (Exception ex) { Log($"[{candidate.ProviderId}/suche] Freigeben: {ExceptionText.Describe(ex)}", LogLevel.Debug); }
            }
        }
    }

    // ===================== Einstellungen =====================

    private void LoadSettingsIntoUi()
    {
        StartWithWindowsCheck.IsChecked = _config.StartWithWindows;

        OpenRgbEnabledCheck.IsChecked = _config.OpenRgb.Enabled;
        OpenRgbHostBox.Text = _config.OpenRgb.Host;
        OpenRgbPortBox.Text = _config.OpenRgb.Port.ToString();

        MsiBoardText.Text = _msiBoard is null
            ? "Kein MSI-Mainboard erkannt. Die Auswahl gilt trotzdem, z. B. für MSI-Grafikkarten über das SDK."
            : $"Erkannt: {_msiBoard.Manufacturer} — {_msiBoard.Product}";
        (_config.MsiMysticLight.Backend switch
        {
            MsiBackend.MysticLightSdk => MsiBackendSdk,
            MsiBackend.DirectHid => MsiBackendHid,
            _ => MsiBackendOff
        }).IsChecked = true;
        MsiSdkPathBox.Text = _config.MsiMysticLight.SdkDllPath;
        MsiSdkRateBox.Text = _config.MsiMysticLight.SdkMaxUpdatesPerSecond.ToString();
        MsiSdkPerLedCheck.IsChecked = _config.MsiMysticLight.SdkPerLed;
        MsiSdkUsedLedsCheck.IsChecked = _config.MsiMysticLight.SdkSendOnlyUsedLeds;
        MsiElevatedAutostartCheck.IsChecked = _config.MsiMysticLight.ElevatedAutostartConsent == true;
        MsiLedCountBox.Text = _config.MsiMysticLight.LedCountOverride.ToString();
        UpdateMsiPanels();

        RedragonEnabledCheck.IsChecked = _config.Redragon.Enabled;
        RedragonVendorIdBox.Text = _config.Redragon.VendorIdOverride > 0 ? $"{_config.Redragon.VendorIdOverride:X4}" : "";
        RedragonProductIdBox.Text = _config.Redragon.ProductIdOverride > 0 ? $"{_config.Redragon.ProductIdOverride:X4}" : "";

        PreyonEnabledCheck.IsChecked = _config.PreyonLongClaw.Enabled;
        PreyonVendorIdBox.Text = _config.PreyonLongClaw.VendorIdOverride > 0 ? $"{_config.PreyonLongClaw.VendorIdOverride:X4}" : "";
        PreyonProductIdBox.Text = _config.PreyonLongClaw.ProductIdOverride > 0 ? $"{_config.PreyonLongClaw.ProductIdOverride:X4}" : "";

        NollieEnabledCheck.IsChecked = _config.Nollie.Enabled;
        NollieLedsPerChannelBox.Text = _config.Nollie.LedsPerChannelOverride > 0 ? _config.Nollie.LedsPerChannelOverride.ToString() : "";
        NollieFpsSlider.Value = Math.Clamp(_config.Nollie.TargetFps, 1, 80);
        NollieFpsValueText.Text = $"{(int)NollieFpsSlider.Value} FPS";

        PolychromeEnabledCheck.IsChecked = _config.AsRockPolychrome.Enabled;
        PolychromeStaticCheck.IsChecked = _config.AsRockPolychrome.StaticMode ?? PolychromeDevices.BoardNeedsStaticMode();
        ArcticEnabledCheck.IsChecked = _config.Arctic.Enabled;
        AmdWraithPrismEnabledCheck.IsChecked = _config.AmdWraithPrism.Enabled;
        MsiMonitorEnabledCheck.IsChecked = _config.MsiMonitor.Enabled;
        ThinkPadEnabledCheck.IsChecked = _config.ThinkPadBacklight.Enabled;
        AsusLegacyUsbEnabledCheck.IsChecked = _config.AsusLegacyUsb.Enabled;
        AsusAuraCoreEnabledCheck.IsChecked = _config.AsusAuraCore.Enabled;
        AsusAuraUsbEnabledCheck.IsChecked = _config.AsusAuraUsb.Enabled;
        AsusAuraUsbLedCountBox.Text = _config.AsusAuraUsb.AddressableLedCountOverride > 0 ? _config.AsusAuraUsb.AddressableLedCountOverride.ToString() : "";
        MsiMotherboardEnabledCheck.IsChecked = _config.MsiMotherboard.Enabled;
        MsiJRainbow1LedsBox.Text = _config.MsiMotherboard.JRainbow1Leds.ToString();
        MsiJRainbow2LedsBox.Text = _config.MsiMotherboard.JRainbow2Leds.ToString();
        AsRockSmbusEnabledCheck.IsChecked = _config.AsRockSmbus.Enabled;
        AsRockSmbusModulePathBox.Text = _config.AsRockSmbus.ModulePath;
        FanBusEnabledCheck.IsChecked = _config.FanBus.Enabled;
        EneDramEnabledCheck.IsChecked = _config.EneDram.Enabled;
        EneDramSplitCheck.IsChecked = _config.EneDram.SplitSharedAddresses;
        FanBusComPortBox.Text = _config.FanBus.ComPort;

        HaEnabledCheck.IsChecked = _config.HomeAssistant.Enabled;
        HaUrlBox.Text = _config.HomeAssistant.BaseUrl;
        HaTokenBox.Password = _config.HomeAssistant.LongLivedToken;
        HaIntervalBox.Text = _config.HomeAssistant.MinUpdateIntervalSeconds.ToString("0.#", CultureInfo.CurrentCulture);
        HaTransitionCheck.IsChecked = _config.HomeAssistant.UseTransition;
        WledUdpCheck.IsChecked = _config.WledUseUdpRealtime;

        LocalApiEnabledCheck.IsChecked = _config.LocalApi.Enabled;
        LocalApiPortBox.Text = _config.LocalApi.Port.ToString();
        ChromaEnabledCheck.IsChecked = _config.RazerChroma.Enabled;
        UpdateChromaStatus();
        LoadScreenSettingsIntoUi();
        LoadPanelSettingsIntoUi();

        _wledRows.Clear();
        _wledRows.AddRange(_config.WledInstances.Select(w => new WledRow { Name = w.Name, Host = w.Host }));
        WledList.ItemsSource = null;
        WledList.ItemsSource = _wledRows;
    }

    private void OnWledAddClick(object sender, RoutedEventArgs e)
    {
        var name = WledNameBox.Text.Trim();
        var host = WledHostBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(host))
        {
            MessageBox.Show(this, "Bitte Name und Host/IP angeben.", "WLED", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _wledRows.Add(new WledRow { Name = name, Host = host });
        WledList.ItemsSource = null;
        WledList.ItemsSource = _wledRows;
        WledNameBox.Text = "";
        WledHostBox.Text = "";
    }

    private void OnWledRemoveClick(object sender, RoutedEventArgs e)
    {
        if (WledList.SelectedItem is WledRow row)
        {
            _wledRows.Remove(row);
            WledList.ItemsSource = null;
            WledList.ItemsSource = _wledRows;
        }
    }

    private async void OnSettingsSaveClick(object sender, RoutedEventArgs e)
    {
        _config.OpenRgb.Enabled = OpenRgbEnabledCheck.IsChecked == true;
        _config.OpenRgb.Host = string.IsNullOrWhiteSpace(OpenRgbHostBox.Text) ? "127.0.0.1" : OpenRgbHostBox.Text.Trim();
        _config.OpenRgb.Port = int.TryParse(OpenRgbPortBox.Text, out var orgbPort) ? orgbPort : 6742;

        _config.MsiMysticLight.Backend = SelectedMsiBackend();
        _config.MsiMysticLight.SdkDllPath = MsiSdkPathBox.Text.Trim();
        _config.MsiMysticLight.SdkMaxUpdatesPerSecond = int.TryParse(MsiSdkRateBox.Text, out var sdkRate)
            ? Math.Clamp(sdkRate, 1, MsiMysticLightSdkDeviceProvider.MaxAllowedUpdatesPerSecond)
            : _config.MsiMysticLight.SdkMaxUpdatesPerSecond;
        _config.MsiMysticLight.SdkPerLed = MsiSdkPerLedCheck.IsChecked == true;
        _config.MsiMysticLight.SdkSendOnlyUsedLeds = MsiSdkUsedLedsCheck.IsChecked == true;
        _config.MsiMysticLight.ElevatedAutostartConsent = MsiElevatedAutostartCheck.IsChecked == true;
        _config.MsiMysticLight.LedCountOverride = int.TryParse(MsiLedCountBox.Text, out var ledCount) && ledCount > 0 ? ledCount : 1;

        _config.Redragon.Enabled = RedragonEnabledCheck.IsChecked == true;
        _config.Redragon.VendorIdOverride = int.TryParse(RedragonVendorIdBox.Text.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var redVid) ? redVid : 0;
        _config.Redragon.ProductIdOverride = int.TryParse(RedragonProductIdBox.Text.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var redPid) ? redPid : 0;

        _config.PreyonLongClaw.Enabled = PreyonEnabledCheck.IsChecked == true;
        _config.PreyonLongClaw.VendorIdOverride = int.TryParse(PreyonVendorIdBox.Text.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var preyonVid) ? preyonVid : 0;
        _config.PreyonLongClaw.ProductIdOverride = int.TryParse(PreyonProductIdBox.Text.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var preyonPid) ? preyonPid : 0;

        _config.Nollie.Enabled = NollieEnabledCheck.IsChecked == true;
        _config.Nollie.LedsPerChannelOverride = int.TryParse(NollieLedsPerChannelBox.Text.Trim(), out var nollieLeds) && nollieLeds > 0 ? nollieLeds : 0;
        _config.Nollie.TargetFps = (int)NollieFpsSlider.Value;
        if (_nollieProvider is not null) _nollieProvider.TargetFps = _config.Nollie.TargetFps;

        _config.AsRockPolychrome.Enabled = PolychromeEnabledCheck.IsChecked == true;
        _config.AsRockPolychrome.StaticMode = PolychromeStaticCheck.IsChecked == true;
        _config.Arctic.Enabled = ArcticEnabledCheck.IsChecked == true;
        _config.AmdWraithPrism.Enabled = AmdWraithPrismEnabledCheck.IsChecked == true;
        _config.MsiMonitor.Enabled = MsiMonitorEnabledCheck.IsChecked == true;
        _config.ThinkPadBacklight.Enabled = ThinkPadEnabledCheck.IsChecked == true;
        _config.AsusLegacyUsb.Enabled = AsusLegacyUsbEnabledCheck.IsChecked == true;
        _config.AsusAuraCore.Enabled = AsusAuraCoreEnabledCheck.IsChecked == true;
        _config.AsusAuraUsb.Enabled = AsusAuraUsbEnabledCheck.IsChecked == true;
        _config.AsusAuraUsb.AddressableLedCountOverride = int.TryParse(AsusAuraUsbLedCountBox.Text.Trim(), out var auraLeds) && auraLeds > 0 ? auraLeds : 30;
        _config.MsiMotherboard.Enabled = MsiMotherboardEnabledCheck.IsChecked == true;
        _config.MsiMotherboard.JRainbow1Leds = int.TryParse(MsiJRainbow1LedsBox.Text, out var jr1) ? Math.Clamp(jr1, 0, 200) : 0;
        _config.MsiMotherboard.JRainbow2Leds = int.TryParse(MsiJRainbow2LedsBox.Text, out var jr2) ? Math.Clamp(jr2, 0, 240) : 0;
        _config.AsRockSmbus.Enabled = AsRockSmbusEnabledCheck.IsChecked == true;
        _config.AsRockSmbus.ModulePath = AsRockSmbusModulePathBox.Text.Trim();
        _config.FanBus.Enabled = FanBusEnabledCheck.IsChecked == true;
        _config.EneDram.Enabled = EneDramEnabledCheck.IsChecked == true;
        _config.EneDram.SplitSharedAddresses = EneDramSplitCheck.IsChecked == true;
        _config.FanBus.ComPort = FanBusComPortBox.Text.Trim();

        _config.HomeAssistant.Enabled = HaEnabledCheck.IsChecked == true;
        _config.HomeAssistant.BaseUrl = string.IsNullOrWhiteSpace(HaUrlBox.Text) ? _config.HomeAssistant.BaseUrl : HaUrlBox.Text.Trim();
        _config.HomeAssistant.LongLivedToken = HaTokenBox.Password;
        _config.HomeAssistant.MinUpdateIntervalSeconds = double.TryParse(HaIntervalBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var haInterval)
            ? Math.Clamp(haInterval, HomeAssistantDeviceProvider.MinAllowedInterval.TotalSeconds, 60)
            : _config.HomeAssistant.MinUpdateIntervalSeconds;
        _config.HomeAssistant.UseTransition = HaTransitionCheck.IsChecked == true;
        _config.WledUseUdpRealtime = WledUdpCheck.IsChecked == true;

        _config.LocalApi.Enabled = LocalApiEnabledCheck.IsChecked == true;
        _config.LocalApi.Port = int.TryParse(LocalApiPortBox.Text, out var apiPort) ? apiPort : 34533;

        _config.WledInstances = _wledRows.Select(r => new WledInstanceConfig { Name = r.Name, Host = r.Host }).ToList();
        _config.StartWithWindows = StartWithWindowsCheck.IsChecked == true;
        SaveScreenSettingsFromUi();
        SavePanelSettingsFromUi();
        bool chromaChanged = _config.RazerChroma.Enabled != (ChromaEnabledCheck.IsChecked == true);
        _config.RazerChroma.Enabled = ChromaEnabledCheck.IsChecked == true;

        _config.Save();
        ApplyAutostart();
        if (chromaChanged) ApplyChroma();
        ApplyScreenProfiles();
        _screenCapture?.Reconfigure();
        _sensorPanels?.Apply();
        if (_config.MsiMysticLight.Backend == MsiBackend.MysticLightSdk && OfferElevatedRestart()) return;
        Log("Einstellungen gespeichert. Provider werden neu aufgebaut …");
        await RebuildProvidersAndReconnectAsync();
    }

    // ===================== Sensor-Panel (Zweitdisplay, AIDA64) =====================

    private void InitializeSensorPanels()
    {
        try
        {
            _sensorPanels = new SensorPanelService(() => _config.SensorPanel) { SaveConfig = () => _config.Save() };
            _sensorPanels.LogMessage += Log;
            _sensorPanels.Store.Changed += () => Dispatcher.BeginInvoke(ReloadPanelPanelCombo);
            _sensorPanels.StatusChanged += () => Dispatcher.BeginInvoke(() =>
            {
                if (_sensorPanels is null) return;
                PanelDisplayCheck.IsChecked = _config.SensorPanel.DisplayEnabled;
                PanelStatusText.Text = _sensorPanels.DisplayStatus();
                ReloadPanelPanelCombo();
                // Neu angemeldete Monitore (z. B. USB-Display nach dem Start) gleich in der Auswahl zeigen.
                if (!PanelMonitorCombo.IsDropDownOpen) OnPanelMonitorRefreshClick(PanelMonitorCombo, new RoutedEventArgs());
            });
        }
        catch (Exception ex) { Log("Sensor-Panel konnte nicht gestartet werden: " + ExceptionText.Describe(ex), LogLevel.Error); }
    }

    private const string PanelAutoMonitor = "Automatisch (weiterer Monitor, nie der Hauptmonitor)";

    private void LoadPanelSettingsIntoUi()
    {
        var c = _config.SensorPanel;
        PanelDisplayCheck.IsChecked = c.DisplayEnabled;
        FillPanelMonitorCombo(c.Monitor, c.MonitorId);
        ReloadPanelPanelCombo();
        PanelIntervalBox.Text = c.IntervalMs.ToString(CultureInfo.CurrentCulture);
        PanelFpsBox.Text = c.Fps.ToString(CultureInfo.CurrentCulture);
        PanelAidaCheck.IsChecked = c.UseAida64;
        PanelNvidiaCheck.IsChecked = c.UseNvidia;
        PanelTopmostCheck.IsChecked = c.Topmost;
        if (_sensorPanels is not null) PanelStatusText.Text = _sensorPanels.DisplayStatus();
    }

    /// <summary>Gewählter Monitor im Dropdown (Gerätename + stabile Kennung), Auto = beides leer.</summary>
    private sealed record PanelMonitorChoice(string DeviceName, string Id);

    /// <summary>Monitor-Dropdown neu füllen; die Auswahl (Gerätename/stabile Kennung) bleibt erhalten, auch wenn der
    /// Monitor gerade fehlt oder eine andere DISPLAY-Nummer bekommen hat.</summary>
    private void FillPanelMonitorCombo(string device, string id)
    {
        PanelMonitorCombo.Items.Clear();
        PanelMonitorCombo.Items.Add(PanelAutoMonitor);
        object selected = PanelAutoMonitor;
        try
        {
            var monitors = SensorPanelService.Monitors();
            foreach (var m in monitors)
            {
                var item = new ComboBoxItem { Content = m.Label, Tag = new PanelMonitorChoice(m.DeviceName, m.Id ?? "") };
                PanelMonitorCombo.Items.Add(item);
            }
            // Erst über die stabile Kennung zuordnen, dann über den Gerätenamen (ältere Einstellungen ohne Kennung).
            selected = PanelMonitorCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i =>
                           !string.IsNullOrEmpty(id) && string.Equals(((PanelMonitorChoice)i.Tag).Id, id, StringComparison.OrdinalIgnoreCase))
                       ?? PanelMonitorCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i =>
                           string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(device)
                           && string.Equals(((PanelMonitorChoice)i.Tag).DeviceName, device, StringComparison.OrdinalIgnoreCase))
                       ?? (object)PanelAutoMonitor;
        }
        catch (Exception ex) { Log("Monitore konnten nicht ermittelt werden: " + ExceptionText.Describe(ex), LogLevel.Warning); }
        if (selected is string && (!string.IsNullOrEmpty(device) || !string.IsNullOrEmpty(id)))
        {
            var missing = new ComboBoxItem
            {
                Content = (string.IsNullOrEmpty(device) ? "Gewählter Monitor" : device) + " (gerade nicht angeschlossen)",
                Tag = new PanelMonitorChoice(device, id),
            };
            PanelMonitorCombo.Items.Add(missing);
            selected = missing;
        }
        PanelMonitorCombo.SelectedItem = selected;
    }

    private void OnPanelMonitorRefreshClick(object sender, RoutedEventArgs e)
    {
        var current = (PanelMonitorCombo.SelectedItem as ComboBoxItem)?.Tag as PanelMonitorChoice;
        FillPanelMonitorCombo(current?.DeviceName ?? "", current?.Id ?? "");
        if (sender is Button) Log($"Sensor-Panel: Monitore neu gesucht — {PanelMonitorCombo.Items.Count - 1} Eintrag/Einträge in der Auswahl.", LogLevel.Debug);
    }

    private void ReloadPanelPanelCombo()
    {
        if (_sensorPanels is null) return;
        var panels = _sensorPanels.Store.Panels;
        PanelPanelCombo.ItemsSource = panels;
        PanelPanelCombo.SelectedItem = panels.FirstOrDefault(p => p.Id == _config.SensorPanel.PanelId) ?? panels.FirstOrDefault();
    }

    private void SavePanelSettingsFromUi()
    {
        var c = _config.SensorPanel;
        c.DisplayEnabled = PanelDisplayCheck.IsChecked == true;
        var monitor = (PanelMonitorCombo.SelectedItem as ComboBoxItem)?.Tag as PanelMonitorChoice;
        c.Monitor = monitor?.DeviceName ?? "";
        c.MonitorId = monitor?.Id ?? "";
        c.PanelId = (PanelPanelCombo.SelectedItem as SensorPanelDocument)?.Id ?? c.PanelId;
        c.IntervalMs = int.TryParse(PanelIntervalBox.Text, out var ms) ? Math.Clamp(ms, SensorHub.MinIntervalMs, SensorHub.MaxIntervalMs) : c.IntervalMs;
        c.Fps = int.TryParse(PanelFpsBox.Text, out var fps) ? Math.Clamp(fps, 1, 60) : c.Fps;
        c.UseAida64 = PanelAidaCheck.IsChecked == true;
        c.UseNvidia = PanelNvidiaCheck.IsChecked == true;
        c.Topmost = PanelTopmostCheck.IsChecked == true;
    }

    // ===================== Kühlung (Lüfterkurven) =====================

    private void InitializeCooling()
    {
        try
        {
            _cooling = new CoolingService(() => _config.Cooling) { SaveConfig = () => _config.Save() };
            _cooling.LogMessage += Log;
            _cooling.Initialize();
        }
        catch (Exception ex) { Log("Kühlung konnte nicht gestartet werden: " + ExceptionText.Describe(ex), LogLevel.Error); }
    }

    private void OnCoolingClick(object sender, RoutedEventArgs e)
    {
        if (_cooling is null)
        {
            MessageBox.Show(this, "Die Kühlung konnte nicht gestartet werden — Details stehen im Log.", "Kühlung", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _cooling.OpenWindow(this);
    }

    // ===================== AetherMouse (Bridge-Assembly) =====================

    /// <summary>Für die Profilverwaltung: Belegt die AetherMouse-Makroaufnahme dieses Kürzel?</summary>
    private string? AetherMouseHotkeyOwner(ProfileHotkey hotkey) =>
        _aetherMouse?.MacroHotkeyKey == (hotkey.Modifiers, hotkey.VirtualKey) ? "die AetherMouse-Makroaufnahme" : null;

    private void InitializeAetherMouse()
    {
        try
        {
            _aetherMouse = new AetherMouse.Bridge.AetherMouseService();
            _aetherMouse.LogMessage += (level, message) => Log(message, (LogLevel)(int)level);
            // Aufnahme-Kürzel und Profil-Kürzel dürfen sich nicht überschneiden: der Hook in GlobalHotkeys würde es
            // sonst abfangen, bevor die Makro-Aufnahme es sieht.
            _aetherMouse.HotkeyInUse = (mods, vk) => _profiles?.HotkeyUsedBy(new ProfileHotkey(mods, vk), null);
            // Maus verbunden oder weg: gleich neu suchen, damit sie unter „Effekte & Layout“ erscheint bzw. verschwindet
            // (sonst erst mit der Hintergrundsuche, und die läuft nur, solange ein Provider fehlt).
            _aetherMouse.MouseConnectionChanged += _ => Dispatcher.BeginInvoke(OnAetherMouseConnectionChanged);
            _aetherMouse.Initialize();
            MousePageHost.Content = _aetherMouse.CreateView();
            // LED-Form auf der Effekt-Fläche: die echten Positionen unter der Wabenschale, solange der Nutzer keine
            // eigene Form festgelegt hat (nicht gespeichert — eine eigene Form im LED-Editor hat Vorrang).
            if (!_shapes.HasCustom(AetherMouseDeviceProvider.DeviceId, 0) &&
                AetherMouse.Bridge.AetherMouseService.LedMatrixPoints(LedShape.MatrixSize) is { } points)
                _shapes.Set(AetherMouseDeviceProvider.DeviceId, 0, LedShape.FromPoints(points.Select(p => new LedPoint(p.X, p.Y)).ToList()));
        }
        catch (Exception ex)
        {
            var text = "AetherMouse konnte nicht gestartet werden: " + ExceptionText.Describe(ex);
            Log(text, LogLevel.Error);
            MousePageHost.Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        }
    }

    private bool _aetherMouseRefreshPending;
    private bool _aetherMouseRefreshRunning;

    /// <summary>Läuft auf dem UI-Thread. Mehrere Wechsel kurz hintereinander ergeben höchstens eine weitere Suche; eine
    /// gerade laufende Suche (z. B. „Geräte suchen“) wird erst abgewartet.</summary>
    private async void OnAetherMouseConnectionChanged()
    {
        if (_isExiting || _registry.Providers.Count == 0) return;
        _aetherMouseRefreshPending = true;
        if (_aetherMouseRefreshRunning) return; // die laufende Schleife übernimmt es
        _aetherMouseRefreshRunning = true;
        try
        {
            while (_aetherMouseRefreshPending && !_isExiting)
            {
                while (_refreshing) await Task.Delay(200);
                _aetherMouseRefreshPending = false;
                Log(_aetherMouse?.MouseConnected == true
                    ? "AetherMouse verbunden — sie erscheint als RGB-Gerät unter „Effekte & Layout“."
                    : "AetherMouse getrennt — Gerät aus der Geräteliste entfernt.", LogLevel.Info);
                try { await ConnectAndRefreshAsync(); }
                catch (Exception ex) { Log("Gerätesuche nach AetherMouse-Verbindung fehlgeschlagen: " + ExceptionText.Describe(ex), LogLevel.Debug); }
            }
        }
        finally { _aetherMouseRefreshRunning = false; }
    }

    private void OnSensorPanelEditorClick(object sender, RoutedEventArgs e)
    {
        if (_sensorPanels is null)
        {
            MessageBox.Show(this, "Das Sensor-Panel konnte nicht gestartet werden — Details stehen im Log.", "Sensor-Panel", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _sensorPanels.OpenEditor(this);
    }

    // ===================== Bildschirm-Sync =====================

    private void InitializeScreenSync()
    {
        ScreenHub.Shared.Log += (level, msg) => Log(msg, level);
        _screenProfiles.Log += (level, msg) => Log(msg, level);
        try
        {
            _screenProfiles.LoadAll();
            Log($"Bildschirm-Sync: {_screenProfiles.Profiles.Count} Profil(e) in {_screenProfiles.Directory}.", LogLevel.Debug);
        }
        catch (Exception ex) { Log("Bildschirm-Profile konnten nicht geladen werden: " + ExceptionText.Describe(ex), LogLevel.Warning); }
        _screenProfiles.Changed += () => Dispatcher.BeginInvoke(() =>
        {
            ApplyScreenProfiles();
            ReloadScreenProfileCombo();
        });
        ApplyScreenProfiles();

        try
        {
            _screenCapture = new ScreenCaptureService(ScreenHub.Shared, () => _config.ScreenSync);
            _screenCapture.Log += (level, msg) => Log(msg, level);
        }
        catch (Exception ex) { Log("Bildschirmaufnahme konnte nicht gestartet werden: " + ExceptionText.Describe(ex), LogLevel.Error); }

        _screenStatusTimer.Tick += (_, _) =>
        {
            if (PageSettings.Visibility != Visibility.Visible) return;
            ScreenStatusText.Text = ScreenHub.Shared.Status;
            if (_sensorPanels is not null) PanelStatusText.Text = _sensorPanels.DisplayStatus() + "\n" + _sensorPanels.SourceStatus();
        };
        _screenStatusTimer.Start();
    }

    private void ApplyScreenProfiles()
    {
        ScreenHub.Shared.Saturation = _config.ScreenSync.SaturationPercent / 100.0;
        ScreenHub.Shared.SetProfiles(_screenProfiles.Profiles, _config.ScreenSync.DefaultProfileId);
        // Jedes Profil erscheint als Effekt „Spiel: …“ im Effekt-Fenster.
        CanvasGameProfileEffect.PublishToCatalog(_screenProfiles.Profiles);
    }

    private const string ScreenAutoMonitor = "Automatisch (Monitor mit dem Spiel im Vordergrund)";

    private void LoadScreenSettingsIntoUi()
    {
        ScreenMonitorCombo.Items.Clear();
        ScreenMonitorCombo.Items.Add(ScreenAutoMonitor);
        try { foreach (var m in ScreenCaptureService.GetMonitors()) ScreenMonitorCombo.Items.Add(m); }
        catch (Exception ex) { Log("Monitore konnten nicht ermittelt werden: " + ExceptionText.Describe(ex), LogLevel.Warning); }
        var configured = ScreenMonitorCombo.Items.OfType<MonitorInfo>().FirstOrDefault(m => m.DeviceName == _config.ScreenSync.Monitor);
        if (configured is null && !string.IsNullOrEmpty(_config.ScreenSync.Monitor))
        {
            // Monitor gerade nicht angeschlossen — Einstellung trotzdem behalten.
            configured = new MonitorInfo(_config.ScreenSync.Monitor, 0, 0, 0, 0, false) { Label = _config.ScreenSync.Monitor + " (nicht angeschlossen)" };
            ScreenMonitorCombo.Items.Add(configured);
        }
        ScreenMonitorCombo.SelectedItem = configured ?? (object)ScreenAutoMonitor;
        ScreenMethodCombo.SelectedIndex = (int)_config.ScreenSync.Method;
        ScreenFpsBox.Text = _config.ScreenSync.MaxFps.ToString();
        ScreenSaturationBox.Text = _config.ScreenSync.SaturationPercent.ToString();
        ReloadScreenProfileCombo();
        ScreenStatusText.Text = ScreenHub.Shared.Status;
    }

    private void ReloadScreenProfileCombo()
    {
        var selected = (ScreenProfileCombo.SelectedItem as ScreenProfile)?.Id ?? _config.ScreenSync.DefaultProfileId;
        var items = new List<ScreenProfile> { new() { Id = "", Name = "(keins — nur Mischfarbe)" } };
        items.AddRange(_screenProfiles.Profiles);
        ScreenProfileCombo.ItemsSource = items;
        ScreenProfileCombo.SelectedItem = items.FirstOrDefault(p => p.Id == selected) ?? items[0];
    }

    private void SaveScreenSettingsFromUi()
    {
        _config.ScreenSync.Monitor = ScreenMonitorCombo.SelectedItem is MonitorInfo m ? m.DeviceName : "";
        _config.ScreenSync.Method = ScreenMethodCombo.SelectedIndex >= 0 ? (ScreenCaptureMethod)ScreenMethodCombo.SelectedIndex : ScreenCaptureMethod.Auto;
        _config.ScreenSync.MaxFps = int.TryParse(ScreenFpsBox.Text, out var fps) ? Math.Clamp(fps, 5, 60) : _config.ScreenSync.MaxFps;
        _config.ScreenSync.SaturationPercent = int.TryParse(ScreenSaturationBox.Text, out var sat)
            ? Math.Clamp(sat, ScreenSyncConfig.MinSaturationPercent, ScreenSyncConfig.MaxSaturationPercent)
            : _config.ScreenSync.SaturationPercent;
        ScreenHub.Shared.Saturation = _config.ScreenSync.SaturationPercent / 100.0;
        _config.ScreenSync.DefaultProfileId = (ScreenProfileCombo.SelectedItem as ScreenProfile)?.Id ?? "";
    }

    private void OnScreenEditorClick(object sender, RoutedEventArgs e) => OpenScreenEditor();

    private void OpenScreenEditor()
    {
        if (_screenCapture is null)
        {
            MessageBox.Show(this, "Die Bildschirmaufnahme läuft nicht (siehe Log).", "AetherRGB", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (_screenEditor is not null)
        {
            if (_screenEditor.WindowState == WindowState.Minimized) _screenEditor.WindowState = WindowState.Normal;
            _screenEditor.Activate();
            return;
        }
        _screenEditor = new ScreenRegionEditorWindow(_screenProfiles, _screenCapture, _config.ScreenSync, ScreenHub.Shared.CurrentProfile?.Id, _profiles) { Owner = this };
        _screenEditor.SaveConfig = () => _config.Save();
        _screenEditor.LogMessage += Log;
        _screenEditor.Closed += (_, _) => _screenEditor = null;
        _screenEditor.Show();
    }

    // ===================== Spiele (Razer Chroma) =====================

    /// <summary>Startet bzw. beendet den Empfang von Chroma-Spielen laut Einstellung: UDP von der Bridge-DLL
    /// und den nachgebauten Chroma-REST-Server. Unabhängig von den Geräte-Providern, läuft also bei
    /// „Geräte neu suchen“ einfach weiter.</summary>
    private void ApplyChroma()
    {
        _chromaBridge?.Dispose();
        _chromaBridge = null;
        var oldRest = _chromaRest;
        _chromaRest = null;
        var stopRest = oldRest?.StopAsync() ?? Task.CompletedTask;
        if (!_config.RazerChroma.Enabled)
        {
            if (oldRest is not null) Log("Razer Chroma: Empfang beendet.");
            return;
        }

        try
        {
            var bridge = new ChromaBridgeListener(ChromaHub.Shared);
            bridge.Log += (level, msg) => Log("[Chroma] " + msg, level);
            bridge.Start();
            _chromaBridge = bridge;
            Log($"Razer Chroma: Empfang von der Bridge-DLL auf 127.0.0.1:{ChromaBridgeListener.Port}.", LogLevel.Debug);
        }
        catch (System.Net.Sockets.SocketException ex)
        {
            Log($"Razer Chroma: UDP-Port {ChromaBridgeListener.Port} belegt — Spiele über die Bridge-DLL kommen nicht an ({ex.Message}).", LogLevel.Warning);
        }

        // Spiele wie Fortnite suchen die Chroma-DLL, nicht den REST-Server — ohne installierte DLL kommt von
        // ihnen nichts an. Das gehört deshalb beim Start ins Log.
        if (ChromaBridgeInstaller.IsAvailable)
        {
            foreach (var (label, path, state) in ChromaBridgeInstaller.GetStatus())
                Log(state switch
                {
                    ChromaBridgeInstaller.FileState.Ours => $"Razer Chroma: {label}: AetherRGB-DLL installiert ({path}).",
                    ChromaBridgeInstaller.FileState.OursOutdated => $"Razer Chroma: {label}: ältere AetherRGB-DLL ({path}) — in den Einstellungen neu installieren.",
                    ChromaBridgeInstaller.FileState.Foreign => $"Razer Chroma: {label}: Razer-DLL vorhanden ({path}) — Spiele reden mit Razer Synapse, nicht mit AetherRGB.",
                    _ => $"Razer Chroma: {label}: keine Chroma-DLL installiert — Spiele, die die DLL suchen, schicken nichts an AetherRGB. " +
                         "Installieren unter Einstellungen → Spiele (Razer Chroma).",
                }, state == ChromaBridgeInstaller.FileState.Ours ? LogLevel.Debug : LogLevel.Warning);
        }

        var rest = new ChromaRestServer(ChromaHub.Shared);
        _chromaRest = rest;
        // Erst starten, wenn der alte Server den Port freigegeben hat.
        _ = stopRest.ContinueWith(_ => rest.StartAsync()).Unwrap().ContinueWith(t =>
        {
            if (t.Exception is not null)
                Log($"Razer Chroma: REST-Server konnte Port {rest.Port} nicht öffnen — läuft Razer Synapse? Dann bekommt Synapse die REST-Spiele. " +
                    $"({ExceptionText.Describe(t.Exception)})", LogLevel.Info);
            else
                Log($"Razer Chroma: REST-Server läuft auf http://localhost:{rest.Port}/razer/chromasdk (nur lokal).");
        }, TaskScheduler.Default);
    }

    private void UpdateChromaStatus()
    {
        var lines = ChromaBridgeInstaller.GetStatus().Select(s => s.State switch
        {
            ChromaBridgeInstaller.FileState.Ours => $"✓ {s.Label}: AetherRGB-DLL installiert ({s.Path})",
            ChromaBridgeInstaller.FileState.OursOutdated => $"• {s.Label}: ältere AetherRGB-DLL — „installieren“ aktualisiert sie",
            ChromaBridgeInstaller.FileState.Foreign => $"• {s.Label}: Razer-DLL vorhanden ({s.Path}) — Spiele reden dann mit Razer Synapse, nicht mit AetherRGB",
            _ => $"• {s.Label}: keine Chroma-DLL installiert",
        }).ToList();
        if (!ChromaBridgeInstaller.IsAvailable) lines.Add("Diese Version enthält keine Bridge-DLL (lokaler Build) — Installieren nicht möglich.");
        ChromaStatusText.Text = string.Join("\n", lines);
        ChromaInstallButton.IsEnabled = ChromaBridgeInstaller.IsAvailable;
    }

    private void OnChromaInstallClick(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this,
            "AetherRGB legt jetzt eine eigene RzChromaSDK64.dll nach C:\\Windows\\System32 (und RzChromaSDK.dll nach SysWOW64). " +
            "Spiele mit Razer-Chroma-Unterstützung laden sie und schicken ihre Lichteffekte an AetherRGB.\n\n" +
            "Wichtig: Die DLL läuft im Spielprozess und ist nicht von Razer signiert. Spiele mit Anti-Cheat (Easy Anti-Cheat, BattlEye) " +
            "können deshalb den Start verweigern oder Chroma abschalten; ein Bann ist nicht auszuschließen. Fortnite nutzt sie nicht " +
            "(es braucht Razers signierte Chroma-Bibliothek) — dafür ist der Bildschirm-Sync da.\n\n" +
            "Spiele vorher beenden. Fortfahren?",
            "AetherRGB — Razer Chroma", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;
        RunChromaInstaller(install: true);
    }

    private void OnChromaUninstallClick(object sender, RoutedEventArgs e) => RunChromaInstaller(install: false);

    private void RunChromaInstaller(bool install)
    {
        string? result;
        try { result = ChromaBridgeInstaller.Run(install); }
        catch (Exception ex) { result = "Fehler: " + ExceptionText.Describe(ex); }
        UpdateChromaStatus();
        if (result is null)
        {
            Log("Razer Chroma: Adminrechte abgelehnt — DLL nicht " + (install ? "installiert." : "entfernt."), LogLevel.Warning);
            return;
        }
        foreach (var line in result.Split('\n')) Log("[Chroma] " + line);
        MessageBox.Show(this, result, "AetherRGB — Razer Chroma", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ===================== MSI: Auswahl SDK / eigene Variante =====================

    /// <summary>Fragt beim ersten Start mit erkanntem MSI-Board, welcher Steuerweg genutzt werden soll.
    /// True, wenn sich die Konfiguration geändert hat und die Provider neu aufgebaut werden müssen.</summary>
    private bool AskMsiBackendIfNeeded()
    {
        if (_msiBoard is null || _config.MsiMysticLight.Backend != MsiBackend.Ask) return false;
        if (!IsVisible) RestoreFromTray(); // minimiert gestartet: die Frage braucht ein sichtbares Hauptfenster

        var dialog = new MsiBackendWindow(_msiBoard, _config.MsiMysticLight.Backend, _config.MsiMysticLight.SdkDllPath) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is not { } choice)
        {
            Log("MSI-Mainboard erkannt — Steuerweg noch nicht gewählt (Einstellungen → MSI Mystic Light).");
            return false;
        }

        _config.MsiMysticLight.Backend = choice;
        _config.MsiMysticLight.SdkDllPath = dialog.DllPath;
        _config.Save();
        LoadSettingsIntoUi();
        Log("MSI-Steuerweg gewählt: " + choice switch
        {
            MsiBackend.MysticLightSdk => "offizielles Mystic Light SDK",
            MsiBackend.DirectHid => "eigene Variante (USB/HID)",
            _ => "nicht direkt steuern"
        });
        if (choice == MsiBackend.MysticLightSdk && OfferElevatedRestart()) return false;
        return true;
    }

    /// <summary>Welche Funktionen ohne Administratorrechte nicht funktionieren. Mainboard-RGB-Zugriff
    /// (USB-HID wie ASRock Polychrome, perspektivisch SMBus) ist dabei immer enthalten — anders als
    /// MSI SDK/Lüftersteuerung/SMBus-Opt-in lässt sich das nicht per Einstellung abschalten, weil
    /// AetherRGB Mainboard-Header grundsätzlich nur mit Adminrechten vollständig/zuverlässig auslesen
    /// und ansteuern kann. Deshalb ist diese Liste nie leer, solange die App nicht elevated läuft.</summary>
    private List<string> AdminRequiredReasons()
    {
        var reasons = new List<string>
        {
            "das Auslesen und Steuern der Mainboard-RGB-Header (USB-HID wie ASRock Polychrome und SMBus benötigen durchgehend Adminrechte, sonst werden Header/Zonen nicht vollständig gefunden oder falsch angesteuert)"
        };
        if (_config.MsiMysticLight.Backend == MsiBackend.MysticLightSdk)
            reasons.Add("das Mystic Light SDK (sonst liefert es keine Geräte)");
        if (_config.Cooling.Enabled)
            reasons.Add("die automatische Lüftersteuerung (LibreHardwareMonitor findet sonst keine Lüfter)");
        if (_config.AsRockSmbus.Enabled)
            reasons.Add("der ASRock-SMBus-Zugriff auf das Mainboard (PawnIO braucht Adminrechte, sonst werden keine Header gefunden)");
        return reasons;
    }

    /// <summary>Bietet einen Neustart mit UAC-Abfrage an, wenn mindestens eine konfigurierte Funktion
    /// Administratorrechte braucht; true, wenn die App dafür gerade beendet wird.</summary>
    private bool OfferElevatedRestart(List<string>? reasons = null)
    {
        if (MsiBoardDetector.IsElevated()) return false;
        reasons ??= AdminRequiredReasons();
        if (reasons.Count == 0) return false;

        var answer = MessageBox.Show(this,
            "AetherRGB läuft ohne Administratorrechte. Dafür funktioniert gerade nicht:\n\n" +
            "• " + string.Join("\n• ", reasons) + "\n\n" +
            "Jetzt als Administrator neu starten?",
            "AetherRGB — Administratorrechte", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes || Environment.ProcessPath is not { } exe) return false;

        try
        {
            Process.Start(new ProcessStartInfo(exe, RestartArguments()) { UseShellExecute = true, Verb = "runas" });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // UAC-Abfrage abgelehnt — einfach ohne Adminrechte weiterlaufen.
            Log("Neustart als Administrator abgebrochen — läuft ohne Adminrechte weiter.", LogLevel.Warning);
            return false;
        }
        ExitFromTray();
        return true;
    }

    /// <summary>Argumente für einen Neustart durch die App selbst: die neue Instanz wartet auf das Ende
    /// dieser, und ein Start aus dem Tray bleibt im Tray.</summary>
    private string RestartArguments() =>
        App.RestartArgument + (_startMinimized && !IsVisible ? " " + Autostart.MinimizedArgument : "");

    // ===================== Autostart mit Windows =====================

    /// <summary>Autostart laut Einstellung einrichten/entfernen — bei jedem Start, damit der Eintrag nach
    /// Verschieben der portablen EXE oder Wechsel auf das MSI SDK (braucht Adminrechte) wieder stimmt.</summary>
    private void ApplyAutostart()
    {
        bool enabled = _config.StartWithWindows;
        // Mainboard-RGB-Zugriff (USB-HID/SMBus) braucht immer Adminrechte, siehe AdminRequiredReasons().
        bool needsAdmin = true;
        bool elevated = MsiBoardDetector.IsElevated();
        bool elevatedConsent = enabled && needsAdmin && elevated
            ? AskElevatedAutostartConsentIfNeeded()
            : _config.MsiMysticLight.ElevatedAutostartConsent == true;
        _ = Task.Run(() =>
        {
            try
            {
                var (level, message) = Autostart.Apply(enabled, needsAdmin, elevated, elevatedConsent);
                Log(message, level);
            }
            catch (Exception ex)
            {
                Log("Autostart konnte nicht eingerichtet werden: " + ExceptionText.Describe(ex), LogLevel.Warning);
            }
        });
    }

    /// <summary>Fragt einmalig (nicht bei jedem Start erneut) nach, ob AetherRGB beim Anmelden mit
    /// Administratorrechten UND OHNE UAC-Abfrage starten darf (nötig, damit das MSI SDK im Autostart
    /// funktioniert). Genau dieses Muster — ein elevierter Task ohne Sicherheitsabfrage — ist es, was
    /// Antiviren-Heuristik (und zu Recht misstrauische Nutzer) aufhorchen lässt. Ohne ausdrückliches
    /// "Ja" bleibt es beim normalen Autostart ohne Adminrechte; das MSI SDK fragt dann bei jeder
    /// Anmeldung per UAC nach.</summary>
    private bool AskElevatedAutostartConsentIfNeeded()
    {
        if (_config.MsiMysticLight.ElevatedAutostartConsent is bool decided) return decided;

        var answer = MessageBox.Show(this,
            "AetherRGB soll beim Anmelden automatisch starten, und das Mystic Light SDK braucht dafür " +
            "Administratorrechte.\n\n" +
            "Dafür würde AetherRGB eine Aufgabe in der Windows-Aufgabenplanung anlegen, die beim Anmelden " +
            "MIT Adminrechten startet, OHNE die übliche Sicherheitsabfrage (UAC). Das ist eine offizielle " +
            "Windows-Funktion, aber genau dieses Muster nutzen auch Schadprogramme — Antivirenprogramme " +
            "können deshalb misstrauisch reagieren.\n\n" +
            "Zustimmen: AetherRGB startet im Autostart ohne weitere Abfrage mit Adminrechten.\n" +
            "Ablehnen: AetherRGB startet im Autostart ohne Adminrechte; das MSI SDK fragt dann bei jeder " +
            "Anmeldung einmal per UAC nach einem Neustart als Administrator.\n\n" +
            "Du kannst das jederzeit unter Einstellungen → MSI Mystic Light ändern.\n\n" +
            "Jetzt zustimmen?",
            "Autostart mit Adminrechten ohne UAC-Abfrage?",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);

        bool consent = answer == MessageBoxResult.Yes;
        _config.MsiMysticLight.ElevatedAutostartConsent = consent;
        _config.Save();
        Log(consent
            ? "Autostart: UAC-freiem Start mit Adminrechten zugestimmt."
            : "Autostart: UAC-freier Start mit Adminrechten abgelehnt — läuft ohne Adminrechte, MSI SDK fragt bei jeder Anmeldung per UAC nach.",
            LogLevel.Info);
        return consent;
    }

    private MsiBackend SelectedMsiBackend() =>
        MsiBackendSdk.IsChecked == true ? MsiBackend.MysticLightSdk
        : MsiBackendHid.IsChecked == true ? MsiBackend.DirectHid
        : MsiBackend.Off;

    private void UpdateMsiPanels()
    {
        // Wird schon während InitializeComponent über Checked ausgelöst, bevor alle Elemente existieren.
        if (MsiSdkPanel is null || MsiHidPanel is null || MsiSdkStatusText is null) return;
        var backend = SelectedMsiBackend();
        MsiSdkPanel.Visibility = backend == MsiBackend.MysticLightSdk ? Visibility.Visible : Visibility.Collapsed;
        MsiHidPanel.Visibility = backend == MsiBackend.DirectHid ? Visibility.Visible : Visibility.Collapsed;
        if (backend == MsiBackend.MysticLightSdk)
            MsiSdkStatusText.Text = MsiBackendWindow.DescribeSdkStatus(MsiSdkPathBox.Text.Trim());
    }

    private void OnMsiBackendChanged(object sender, RoutedEventArgs e) => UpdateMsiPanels();

    private void OnMsiSdkPathChanged(object sender, TextChangedEventArgs e) => UpdateMsiPanels();

    private void OnMsiSdkBrowseClick(object sender, RoutedEventArgs e)
    {
        if (MsiBackendWindow.BrowseForDll(this) is { } path) MsiSdkPathBox.Text = path;
    }

    // ===================== MSI-HID-Test =====================

    private async void OnMsiTestClick(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(this,
            "Dieser Test sendet einmalig einen Report an den MSI-USB-HID-Controller und setzt " +
            "eine Zone auf reines Magenta — das Protokoll ist für dieses Board nicht verifiziert, " +
            "wirkt sich aber nur auf die RGB-Beleuchtung aus, nicht auf andere Board-Funktionen.\n\n" +
            "Jetzt testen?",
            "AetherRGB — MSI-HID-Test", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        var provider = _msiProvider ?? new MsiMysticLightDeviceProvider
        {
            LedCountOverride = int.TryParse(MsiLedCountBox.Text, out var lc) && lc > 0 ? lc : 1
        };
        if (provider != _msiProvider) provider.Log += (level, msg) => Log("[msi] " + msg, level);

        await provider.ConnectAsync();
        if (!provider.IsConnected)
        {
            MessageBox.Show(this, "Kein passendes MSI-USB-HID-Gerät gefunden. Details siehe Log unten.",
                "AetherRGB — MSI-HID-Test", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        bool sent = await provider.RunSafeSingleZoneTestAsync();
        var result = MessageBox.Show(this,
            sent
                ? "Report wurde gesendet. Hat sich an einer LED (onboard oder am ARGB-Header) etwas verändert?"
                : "Senden ist fehlgeschlagen — siehe Log unten.",
            "AetherRGB — MSI-HID-Test: Ergebnis", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (sent)
        {
            Log(result == MessageBoxResult.Yes
                ? "MSI-HID-Test: Nutzer bestätigt sichtbare Reaktion — Grundprotokoll scheint zu passen."
                : "MSI-HID-Test: keine sichtbare Reaktion — Byte-Layout in MsiMysticLightProtocol muss " +
                  "anhand einer USB-Capture der offiziellen MSI-Center-App nachjustiert werden.");
        }
    }

    // ===================== Redragon-Maus-HID-Test =====================

    private async void OnRedragonTestClick(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(this,
            "Dieser Test sendet einmalig einen Report an den Redragon-USB-HID-Controller und setzt " +
            "die Zone auf reines Magenta — wirkt sich nur auf die RGB-Beleuchtung aus, nicht auf " +
            "Tasten oder Makros.\n\n" +
            "Jetzt testen?",
            "AetherRGB — Redragon-HID-Test", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        var provider = _redragonProvider ?? new RedragonDeviceProvider
        {
            VendorIdOverride = int.TryParse(RedragonVendorIdBox.Text.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var vid) ? vid : 0,
            ProductIdOverride = int.TryParse(RedragonProductIdBox.Text.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var pid) ? pid : 0
        };
        if (provider != _redragonProvider) provider.Log += (level, msg) => Log("[redragon] " + msg, level);

        await provider.ConnectAsync();
        if (!provider.IsConnected)
        {
            MessageBox.Show(this, "Kein passendes Redragon-USB-HID-Gerät gefunden. Details siehe Log unten.",
                "AetherRGB — Redragon-HID-Test", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        bool sent = await provider.RunSafeColorTestAsync();
        var result = MessageBox.Show(this,
            sent
                ? "Report wurde gesendet. Hat sich an der Maus (Logo/Scrollrad) etwas verändert?"
                : "Senden ist fehlgeschlagen — siehe Log unten.",
            "AetherRGB — Redragon-HID-Test: Ergebnis", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (sent)
        {
            Log(result == MessageBoxResult.Yes
                ? "Redragon-HID-Test: Nutzer bestätigt sichtbare Reaktion."
                : "Redragon-HID-Test: keine sichtbare Reaktion — vermutlich falsches HID-Interface getroffen " +
                  "oder Modell nicht in RedragonHidTransport.KnownProductIds gelistet; Produkt-ID-Override prüfen.");
        }
    }

    // ===================== PREYON-Long-Claw-Diagnose =====================

    /// <summary>Sendet absichtlich nichts an das Gerät — das Protokoll ist noch nicht bekannt
    /// (siehe PreyonLongClawProtocol.cs). Der Zweck ist, die HID-Interfaces der eingetragenen
    /// Vendor-/Produkt-ID ins Log zu schreiben, damit sich daraus die spätere Protokoll-Umsetzung
    /// ableiten lässt, sobald eine USB-Capture/Original-Software zur Verfügung steht.</summary>
    private async void OnPreyonTestClick(object sender, RoutedEventArgs e)
    {
        var provider = new PreyonLongClawDeviceProvider
        {
            VendorIdOverride = int.TryParse(PreyonVendorIdBox.Text.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var vid) ? vid : 0,
            ProductIdOverride = int.TryParse(PreyonProductIdBox.Text.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var pid) ? pid : 0
        };
        provider.Log += (level, msg) => Log("[preyonlongclaw] " + msg, level);

        if (provider.VendorIdOverride <= 0)
        {
            MessageBox.Show(this, "Bitte zuerst die Vendor-ID eintragen (Geräte-Manager → Eigenschaften → " +
                "Details → Hardware-IDs, \"VID_xxxx&PID_xxxx\").",
                "AetherRGB — PREYON Long Claw", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        await provider.ConnectAsync();
        await provider.DisposeAsync();
        MessageBox.Show(this, "Diagnose abgeschlossen — Details (gefundene HID-Interfaces) siehe Log unten. " +
            "Es wurde nichts an das Gerät gesendet.",
            "AetherRGB — PREYON Long Claw", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ===================== Nollie-ARGB-Hub-Test =====================

    private void OnNollieFpsSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (NollieFpsValueText is null) return;
        NollieFpsValueText.Text = $"{(int)e.NewValue} FPS";
    }

    private async void OnNollieTestClick(object sender, RoutedEventArgs e)
    {
        var provider = _nollieProvider ?? new NollieDeviceProvider
        {
            LedsPerChannelOverride = int.TryParse(NollieLedsPerChannelBox.Text.Trim(), out var leds) && leds > 0 ? leds : 0
        };
        if (provider != _nollieProvider) provider.Log += (level, msg) => Log("[nollie] " + msg, level);

        await provider.ConnectAsync();
        if (!provider.IsConnected)
        {
            MessageBox.Show(this,
                "Kein bekannter Nollie-ARGB-Hub am USB gefunden. Details siehe Log unten — dort stehen " +
                "auch alle HID-Geräte unter den bekannten Nollie-Vendor-IDs, falls eines gefunden, aber " +
                "nicht erkannt wurde.",
                "AetherRGB — Nollie-Test", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var devices = await provider.GetDevicesAsync();
        var device = devices.FirstOrDefault();
        if (device is null)
        {
            MessageBox.Show(this, "Verbunden, aber keine Kanäle gemeldet — siehe Log.",
                "AetherRGB — Nollie-Test", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        foreach (var zone in device.Zones)
            await provider.SetZoneColorAsync(device.Id, zone.Index, new RgbColor(255, 0, 255));

        MessageBox.Show(this,
            $"Magenta an alle {device.Zones.Count} Kanäle von „{device.Name}“ gesendet. " +
            "Leuchten die angeschlossenen ARGB-Strips jetzt magenta?",
            "AetherRGB — Nollie-Test: Ergebnis", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ===================== ASRock-Polychrome-USB-Test =====================

    private async void OnPolychromeTestClick(object sender, RoutedEventArgs e)
    {
        var provider = _polychromeProvider ?? new PolychromeDeviceProvider(PolychromeStaticCheck.IsChecked == true);
        if (provider != _polychromeProvider) provider.Log += (level, msg) => Log("[polychrome] " + msg, level);

        await provider.ConnectAsync();
        if (!provider.IsConnected)
        {
            MessageBox.Show(this,
                "Kein ASRock-Polychrome-USB-Mainboard am USB gefunden, oder die Konfigurationstabellen " +
                "konnten nicht gelesen werden. Details siehe Log unten.",
                "AetherRGB — Polychrome-Test", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var devices = await provider.GetDevicesAsync();
        var device = devices.FirstOrDefault();
        if (device is null)
        {
            MessageBox.Show(this, "Verbunden, aber keine Zonen gemeldet — siehe Log.",
                "AetherRGB — Polychrome-Test", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        await provider.RunSafeColorTestAsync();

        MessageBox.Show(this,
            $"Magenta an alle {device.Zones.Count} Zone(n) von „{device.Name}“ gesendet. " +
            "Leuchten RGB-Header, ARGB-Strips und Onboard-LEDs jetzt magenta?",
            "AetherRGB — Polychrome-Test: Ergebnis", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ===================== Arctic-RGB-Controller-Test =====================

    private async void OnArcticTestClick(object sender, RoutedEventArgs e)
    {
        var provider = _arcticProvider ?? new ArcticDeviceProvider();
        if (provider != _arcticProvider) provider.Log += (level, msg) => Log("[arctic] " + msg, level);

        await provider.ConnectAsync();
        if (!provider.IsConnected)
        {
            MessageBox.Show(this,
                "Kein Arctic-RGB-Controller gefunden (CH341-USB-Seriell-Adapter mit gültiger IDENTIFY-Antwort). " +
                "Details siehe Log unten.",
                "AetherRGB — Arctic-Test", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var devices = await provider.GetDevicesAsync();
        var device = devices.FirstOrDefault();
        if (device is null)
        {
            MessageBox.Show(this, "Verbunden, aber keine Zonen gemeldet — siehe Log.",
                "AetherRGB — Arctic-Test", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        foreach (var zone in device.Zones)
            await provider.SetZoneColorAsync(device.Id, zone.Index, new RgbColor(255, 0, 255));

        MessageBox.Show(this,
            $"Magenta an alle {device.Zones.Count} Kanäle von „{device.Name}“ gesendet. Leuchten die LED-Strips jetzt magenta?",
            "AetherRGB — Arctic-Test: Ergebnis", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ===================== AMD-Wraith-Prism-Test =====================

    private async void OnAmdWraithPrismTestClick(object sender, RoutedEventArgs e)
    {
        var provider = _amdWraithPrismProvider ?? new WraithPrismDeviceProvider();
        if (provider != _amdWraithPrismProvider) provider.Log += (level, msg) => Log("[amdwraithprism] " + msg, level);

        await provider.ConnectAsync();
        if (!provider.IsConnected)
        {
            MessageBox.Show(this,
                "Kein AMD Wraith Prism am USB gefunden. Details siehe Log unten.",
                "AetherRGB — Wraith-Prism-Test", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var devices = await provider.GetDevicesAsync();
        var device = devices.FirstOrDefault();
        if (device is null)
        {
            MessageBox.Show(this, "Verbunden, aber keine Zonen gemeldet — siehe Log.",
                "AetherRGB — Wraith-Prism-Test", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        foreach (var zone in device.Zones)
            await provider.SetZoneColorAsync(device.Id, zone.Index, new RgbColor(255, 0, 255));

        MessageBox.Show(this,
            $"Magenta an alle {device.Zones.Count} Zone(n) von „{device.Name}“ gesendet. Leuchten Logo, Lüfter-LED und Ring jetzt magenta?",
            "AetherRGB — Wraith-Prism-Test: Ergebnis", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ===================== MSI-Monitor-Test =====================

    private async void OnMsiMonitorTestClick(object sender, RoutedEventArgs e)
    {
        var provider = _msiMonitorProvider ?? new MsiMonitorDeviceProvider();
        if (provider != _msiMonitorProvider) provider.Log += (level, msg) => Log("[msimonitor] " + msg, level);

        await provider.ConnectAsync();
        if (!provider.IsConnected)
        {
            MessageBox.Show(this,
                "Kein MSI-Gaming-Monitor am USB gefunden. Details siehe Log unten.",
                "AetherRGB — MSI-Monitor-Test", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var devices = await provider.GetDevicesAsync();
        var device = devices.FirstOrDefault();
        if (device is null)
        {
            MessageBox.Show(this, "Verbunden, aber keine Zonen gemeldet — siehe Log.",
                "AetherRGB — MSI-Monitor-Test", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        await provider.SetZoneColorAsync(device.Id, 0, new RgbColor(255, 0, 255));

        MessageBox.Show(this,
            $"Magenta an alle {device.Zones[0].LedCount} LED(s) von „{device.Name}“ gesendet. Leuchtet die Rückseite jetzt magenta?",
            "AetherRGB — MSI-Monitor-Test: Ergebnis", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ===================== ASUS-Legacy-USB-Test =====================

    private async void OnAsusLegacyUsbTestClick(object sender, RoutedEventArgs e)
    {
        var provider = _asusLegacyUsbProvider ?? new AsusLegacyUsbDeviceProvider();
        if (provider != _asusLegacyUsbProvider) provider.Log += (level, msg) => Log("[asuslegacyusb] " + msg, level);

        await provider.ConnectAsync();
        if (!provider.IsConnected)
        {
            MessageBox.Show(this,
                "Kein Strix-Claw-/Sagaris-/Cerberus-Gerät am USB gefunden. Details siehe Log unten.",
                "AetherRGB — ASUS-Legacy-Test", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var devices = await provider.GetDevicesAsync();
        if (devices.Count == 0)
        {
            MessageBox.Show(this, "Verbunden, aber keine Zonen gemeldet — siehe Log.",
                "AetherRGB — ASUS-Legacy-Test", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        foreach (var device in devices)
            foreach (var zone in device.Zones)
                await provider.SetZoneColorAsync(device.Id, zone.Index, new RgbColor(255, 0, 255));

        MessageBox.Show(this,
            $"Magenta an {devices.Count} Gerät(e) gesendet ({string.Join(", ", devices.Select(d => d.Name))}). " +
            "Strix Claw zeigt dabei nur An/Aus bzw. Helligkeit, keine echte Farbe.",
            "AetherRGB — ASUS-Legacy-Test: Ergebnis", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ===================== ASUS-Aura-Core-Test =====================

    private async void OnAsusAuraCoreTestClick(object sender, RoutedEventArgs e)
    {
        var provider = _asusAuraCoreProvider ?? new AuraCoreDeviceProvider();
        if (provider != _asusAuraCoreProvider) provider.Log += (level, msg) => Log("[asusauracore] " + msg, level);

        await provider.ConnectAsync();
        if (!provider.IsConnected)
        {
            MessageBox.Show(this,
                "Kein ASUS-Aura-Core-Gerät gefunden. Details siehe Log unten.",
                "AetherRGB — Aura-Core-Test", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var devices = await provider.GetDevicesAsync();
        var device = devices.FirstOrDefault();
        if (device is null)
        {
            MessageBox.Show(this, "Verbunden, aber keine Zonen gemeldet — siehe Log.",
                "AetherRGB — Aura-Core-Test", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        await provider.SetZoneColorAsync(device.Id, 0, new RgbColor(255, 0, 255));

        MessageBox.Show(this,
            $"Magenta an alle {device.Zones[0].LedCount} LED(s) von „{device.Name}“ gesendet. Leuchtet das Gerät jetzt magenta?",
            "AetherRGB — Aura-Core-Test: Ergebnis", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ===================== ASUS-Aura-USB-Test =====================

    private async void OnAsusAuraUsbTestClick(object sender, RoutedEventArgs e)
    {
        var provider = _asusAuraUsbProvider ?? new AuraUsbDeviceProvider
        {
            AddressableLedCountOverride = int.TryParse(AsusAuraUsbLedCountBox.Text.Trim(), out var leds) && leds > 0 ? leds : 30
        };
        if (provider != _asusAuraUsbProvider) provider.Log += (level, msg) => Log("[asusauraUsb] " + msg, level);

        await provider.ConnectAsync();
        if (!provider.IsConnected)
        {
            MessageBox.Show(this,
                "Kein ASUS-Aura-USB-Mainboard-/Addressable-Controller gefunden. Details siehe Log unten.",
                "AetherRGB — Aura-USB-Test", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var devices = await provider.GetDevicesAsync();
        var device = devices.FirstOrDefault();
        if (device is null)
        {
            MessageBox.Show(this, "Verbunden, aber keine Zonen gemeldet — siehe Log.",
                "AetherRGB — Aura-USB-Test", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        foreach (var zone in device.Zones)
            await provider.SetZoneColorAsync(device.Id, zone.Index, new RgbColor(255, 0, 255));

        MessageBox.Show(this,
            $"Magenta an alle {device.Zones.Count} Kanäle von „{device.Name}“ gesendet. Leuchten RGB-Header/ARGB-Strips jetzt magenta?",
            "AetherRGB — Aura-USB-Test: Ergebnis", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ===================== MSI-Mainboard-Test (112-Byte, verifiziertes Protokoll) =====================

    /// <summary>185-Byte-Boards nur direkt ansteuern, wenn nicht gleichzeitig das MSI-SDK-Backend
    /// dieselben Header über MSI Center bedient.</summary>
    private MsiMotherboardDeviceProvider CreateMsiMotherboardProvider() => new()
    {
        Enable185 = _config.MsiMysticLight.Backend != MsiBackend.MysticLightSdk,
        JRainbow1Leds = _config.MsiMotherboard.JRainbow1Leds,
        JRainbow2Leds = _config.MsiMotherboard.JRainbow2Leds,
        MaxFps = _config.MsiMotherboard.MaxFps
    };

    private async void OnMsiMotherboardTestClick(object sender, RoutedEventArgs e)
    {
        var provider = _msiMotherboardProvider ?? CreateMsiMotherboardProvider();
        if (provider != _msiMotherboardProvider) provider.Log += (level, msg) => Log("[msimotherboard] " + msg, level);

        await provider.ConnectAsync();
        if (!provider.IsConnected)
        {
            MessageBox.Show(this,
                "Kein 112-Byte-MSI-Mystic-Light-Controller gefunden. Details siehe Log unten.",
                "AetherRGB — MSI-Mainboard-Test", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var devices = await provider.GetDevicesAsync();
        var device = devices.FirstOrDefault();
        if (device is null)
        {
            MessageBox.Show(this, "Verbunden, aber keine Zonen gemeldet — siehe Log.",
                "AetherRGB — MSI-Mainboard-Test", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        foreach (var zone in device.Zones)
            await provider.SetZoneColorAsync(device.Id, zone.Index, new RgbColor(255, 0, 255));

        MessageBox.Show(this,
            $"Magenta an alle {device.Zones.Count} Zonen von „{device.Name}“ gesendet ({string.Join(", ", device.Zones.Select(z => z.Name))}). Leuchten sie jetzt magenta?",
            "AetherRGB — MSI-Mainboard-Test: Ergebnis", MessageBoxButton.OK, MessageBoxImage.Information);
        if (provider != _msiMotherboardProvider) await provider.DisposeAsync();
    }

    // ===== ASRock Polychrome v2 SMBus (EXPERIMENTELL/UNGETESTET — Chipsatz-Zugriff, Risiko für Hardware-Schäden) =====

    /// <summary>Risikobestätigung vor dem ERSTEN tatsächlichen PawnIO-Verbindungsversuch — wird als
    /// <see cref="AsRockSmbusDeviceProvider.ConfirmRealAccess"/> verdrahtet und greift damit nicht nur
    /// beim Aktivieren der Checkbox, sondern unmittelbar bevor ein echter Treiber-Handle geöffnet wird
    /// (egal ob über den Test-Button oder die normale Geräte-Suche beim Start/Refresh).</summary>
    private bool ConfirmAsRockSmbusRisk()
    {
        // Die Gerätesuche verbindet Provider im Hintergrund; der Dialog muss auf den UI-Thread
        if (!Dispatcher.CheckAccess()) return Dispatcher.Invoke(ConfirmAsRockSmbusRisk);
        var confirm = MessageBox.Show(this,
            "ASRock-Polychrome-v2-SMBus-Zugriff ist EXPERIMENTELL und UNGETESTET — AetherRGB hat dafür " +
            "keine eigene Testhardware. SMBus wird auch von RAM-SPD-EEPROMs und Hardware-Sensoren genutzt; " +
            "ein fehlerhafter Zugriff kann im ungünstigsten Fall das Mainboard beschädigen. Wirklich fortfahren?",
            "AetherRGB — ASRock-SMBus: Risikohinweis vor echtem Treiberzugriff", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        return confirm == MessageBoxResult.Yes;
    }

    /// <summary>Manuelle Dateiauswahl für das chipsatz-spezifische PawnIO-Modul (z. B.
    /// SmbusI801.bin/SmbusPIIX4.bin) — AetherRGB lädt diese Datei bewusst NICHT selbst aus dem
    /// Internet nach; der Nutzer muss sie selbst von pawnio.eu/GitHub beziehen.</summary>
    private void OnAsRockSmbusModuleBrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "PawnIO-Chipsatz-Modul auswählen (z. B. SmbusI801.bin oder SmbusPIIX4.bin)",
            Filter = "PawnIO-Module|*.bin|Alle Dateien|*.*"
        };
        if (dialog.ShowDialog(this) == true)
            AsRockSmbusModulePathBox.Text = dialog.FileName;
    }

    private async void OnAsRockSmbusTestClick(object sender, RoutedEventArgs e)
    {
        var provider = _asRockSmbusProvider ?? new AsRockSmbusDeviceProvider(AsRockSmbusModulePathBox.Text.Trim())
        {
            ConfirmRealAccess = ConfirmAsRockSmbusRisk
        };
        if (provider != _asRockSmbusProvider) provider.Log += (level, msg) => Log("[asrocksmbus] " + msg, level);

        await provider.ConnectAsync();
        if (!provider.IsConnected)
        {
            MessageBox.Show(this,
                "Kein ASRock-Polychrome-v2-SMBus-Controller erreichbar (oder Risikobestätigung abgelehnt) — " +
                "Details siehe Log unten.",
                "AetherRGB — ASRock-SMBus-Test", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var devices = await provider.GetDevicesAsync();
        var device = devices.FirstOrDefault();
        if (device is null)
        {
            MessageBox.Show(this, "Verbunden, aber keine Zonen gemeldet — siehe Log.",
                "AetherRGB — ASRock-SMBus-Test", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        foreach (var zone in device.Zones)
            await provider.SetZoneColorAsync(device.Id, zone.Index, new RgbColor(255, 0, 255));

        MessageBox.Show(this,
            $"Magenta an alle {device.Zones.Count} Zonen von „{device.Name}“ gesendet. Leuchten die Polychrome-Header jetzt magenta?",
            "AetherRGB — ASRock-SMBus-Test: Ergebnis", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ===================== ENE-RGB-Arbeitsspeicher (AMD-Chipsatz-SMBus) =====================

    private EneDramDeviceProvider CreateEneDramProvider() => new()
    {
        EnsureDriver = InpOutDriverLoader.EnsureDriver,
        SplitSharedAddresses = _config.EneDram.SplitSharedAddresses,
        MaxFps = _config.EneDram.MaxFps
    };

    private async void OnEneDramTestClick(object sender, RoutedEventArgs e)
    {
        // Ein laufender Provider hält den Direct-Modus — für den Test denselben verwenden statt einen zweiten.
        bool temporary = _eneDramProvider is null;
        var provider = _eneDramProvider ?? new EneDramDeviceProvider
        {
            EnsureDriver = InpOutDriverLoader.EnsureDriver,
            SplitSharedAddresses = EneDramSplitCheck.IsChecked == true
        };
        if (temporary) provider.Log += (level, msg) => Log("[enedram] " + msg, level);

        try
        {
            if (!provider.IsConnected) await provider.ConnectAsync();
            var devices = await provider.GetDevicesAsync();
            if (devices.Count == 0)
            {
                MessageBox.Show(this, "Kein RGB-Arbeitsspeicher mit ENE-Controller gefunden — Details siehe Log unten.",
                    "AetherRGB — Arbeitsspeicher-Test", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            var palette = new[] { new RgbColor(255, 0, 0), new RgbColor(0, 0, 255), new RgbColor(0, 255, 0), new RgbColor(255, 255, 0) };
            for (int i = 0; i < devices.Count; i++)
                await provider.SetZoneColorAsync(devices[i].Id, 0, palette[i % palette.Length]);

            MessageBox.Show(this,
                string.Join("\n", devices.Select((d, i) => $"{d.Name}: {new[] { "rot", "blau", "grün", "gelb" }[i % 4]}")) +
                "\n\nZeigt jeder Riegel seine Farbe?",
                "AetherRGB — Arbeitsspeicher-Test: Ergebnis", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally
        {
            if (temporary) await provider.DisposeAsync();
        }
    }

    // ===================== FanBus-Test (TTL-Serial-Lüfter-/LED-Hub) =====================

    private async void OnFanBusTestClick(object sender, RoutedEventArgs e)
    {
        var comPort = FanBusComPortBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(comPort))
        {
            MessageBox.Show(this, "Bitte zuerst den COM-Port eintragen (siehe Geräte-Manager).",
                "AetherRGB — FanBus-Test", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var provider = _fanBusProvider ?? new FanBusDeviceProvider { ComPort = comPort };
        if (provider != _fanBusProvider) provider.Log += (level, msg) => Log("[fanbus] " + msg, level);

        await provider.ConnectAsync();
        if (!provider.IsConnected)
        {
            MessageBox.Show(this,
                $"Port {comPort} konnte nicht geöffnet werden. Details siehe Log unten.",
                "AetherRGB — FanBus-Test", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var devices = await provider.GetDevicesAsync();
        if (devices.Count == 0)
        {
            MessageBox.Show(this, "Verbunden, aber kein FanBus-Hub gefunden — siehe Log.",
                "AetherRGB — FanBus-Test", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        foreach (var device in devices)
            foreach (var zone in device.Zones)
                await provider.SetZoneColorAsync(device.Id, zone.Index, new RgbColor(255, 0, 255));

        MessageBox.Show(this,
            $"Magenta an {devices.Count} FanBus-Gerät(e) gesendet. Leuchten die LEDs jetzt magenta?",
            "AetherRGB — FanBus-Test: Ergebnis", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ===================== WLED aus der Effekte-Seite =====================

    /// <summary>Übernimmt WLED-Geräte (manuell per IP oder per Netzwerksuche gefunden) in die Konfiguration
    /// und baut die Provider neu auf, damit sie sofort in der Geräteliste zum Platzieren erscheinen.</summary>
    private async Task AddWledDevicesAsync(IReadOnlyList<(string Name, string Host)> devices)
    {
        int added = 0;
        foreach (var (name, host) in devices)
        {
            if (_config.WledInstances.Any(w => string.Equals(w.Host, host, StringComparison.OrdinalIgnoreCase))) continue;
            _config.WledInstances.Add(new WledInstanceConfig { Name = name, Host = host });
            _wledRows.Add(new WledRow { Name = name, Host = host });
            added++;
        }
        if (added == 0) return;

        _config.Save();
        WledList.ItemsSource = null;
        WledList.ItemsSource = _wledRows;
        Log($"{added} WLED-Gerät(e) hinzugefügt. Provider werden neu aufgebaut …");
        await RebuildProvidersAndReconnectAsync();
    }

    // ===================== Reparieren / Update =====================

    private void OnRepairClick(object sender, RoutedEventArgs e)
    {
        var result = _repair.Repair();
        Log("Reparatur abgeschlossen:");
        foreach (var step in result.StepsPerformed) Log("  • " + step);
        foreach (var warning in result.Warnings) Log("  ⚠ " + warning, LogLevel.Warning);
        MessageBox.Show(this, "Reparatur abgeschlossen. Details siehe Log unten.\nEin Neustart der App wird empfohlen.",
            "AetherRGB — Reparieren", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void OnCheckUpdateClick(object sender, RoutedEventArgs e)
    {
        var currentVersion = AppVersion;
        var originalContent = UpdateButton.Content;
        UpdateButton.IsEnabled = false;
        UpdateButton.Content = "Suche …";
        try
        {
            var release = await _updateChecker.CheckForUpdateAsync(currentVersion);
            if (release is null)
            {
                MessageBox.Show(this, $"Du nutzt bereits die neueste Version ({currentVersion}).", "AetherRGB — Update", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // Installiert = Inno Setup hat seinen Uninstaller neben die EXE gelegt. Sonst läuft die
            // portable EXE, und die wird durch die neue portable EXE ersetzt.
            bool installed = IsInstalled;
            var asset = installed ? release.Setup : release.Portable;
            if (asset is null)
            {
                var open = MessageBox.Show(this,
                    $"Version {release.Version} ist verfügbar, enthält aber keine passende Datei ({(installed ? UpdateChecker.SetupAssetName : UpdateChecker.PortableAssetName)}).\nRelease-Seite im Browser öffnen?",
                    "AetherRGB — Update verfügbar", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (open == MessageBoxResult.Yes) OpenUrl(release.ReleaseNotesUrl);
                return;
            }

            var answer = MessageBox.Show(this,
                $"Version {release.Version} ist verfügbar (aktuell: {currentVersion}).\n\n" +
                (installed
                    ? "Installer jetzt herunterladen und starten? AetherRGB wird dafür beendet."
                    : "Neue portable Version jetzt herunterladen? Die EXE wird ersetzt und AetherRGB neu gestartet."),
                "AetherRGB — Update verfügbar", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;

            var progress = new Progress<double>(p => UpdateButton.Content = $"Lade … {p:P0}");
            Log($"Lade {asset.Name} ({asset.Size / 1024.0 / 1024.0:F1} MB) von GitHub …");
            if (asset.Sha256 is null) Log("  ⚠ Release enthält keine SHA-256-Prüfsumme — nur die Dateigröße wird geprüft.", LogLevel.Warning);

            if (installed) await InstallSetupUpdateAsync(asset, release.Version, progress);
            else await ReplacePortableExeAsync(asset, release.Version, progress);
        }
        catch (Exception ex)
        {
            Log("Update fehlgeschlagen: " + ExceptionText.Describe(ex), LogLevel.Error);
            MessageBox.Show(this, "Update fehlgeschlagen:\n\n" + ex.Message, "AetherRGB — Update", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            UpdateButton.Content = originalContent;
            UpdateButton.IsEnabled = true;
        }
    }

    private async Task InstallSetupUpdateAsync(ReleaseAsset asset, string version, IProgress<double> progress)
    {
        var dir = Path.Combine(Path.GetTempPath(), "AetherRGB-Update");
        Directory.CreateDirectory(dir);
        var setupPath = Path.Combine(dir, $"AetherRGB-Setup-x64-{version}.exe");
        await _updateChecker.DownloadAsync(asset, setupPath, progress);
        Log("Download fertig, starte Installer: " + setupPath);

        try
        {
            // Normaler Assistent statt /SILENT: Inno Setup übernimmt den bisherigen Installationsordner,
            // fragt nach Adminrechten und bietet am Ende "AetherRGB jetzt starten" an.
            Process.Start(new ProcessStartInfo(setupPath) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Log("Installer-Start abgebrochen. Er liegt unter: " + setupPath, LogLevel.Warning);
            return;
        }
        ExitFromTray();
    }

    private async Task ReplacePortableExeAsync(ReleaseAsset asset, string version, IProgress<double> progress)
    {
        var exePath = Environment.ProcessPath ?? throw new InvalidOperationException("Pfad der laufenden EXE unbekannt.");
        var newPath = exePath + ".new";
        try
        {
            await _updateChecker.DownloadAsync(asset, newPath, progress);
        }
        catch (UnauthorizedAccessException)
        {
            // Ordner der portablen EXE ist schreibgeschützt — dann wenigstens in Downloads ablegen.
            var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            var fallback = Path.Combine(downloads, $"AetherRGB-Portable-x64-{version}.exe");
            await _updateChecker.DownloadAsync(asset, fallback, progress);
            Log("Kein Schreibzugriff auf den EXE-Ordner — neue Version liegt unter: " + fallback, LogLevel.Warning);
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{fallback}\"") { UseShellExecute = true });
            return;
        }

        // Windows erlaubt, eine laufende EXE umzubenennen (nicht zu löschen). Die alte Datei räumt
        // der nächste Start in CleanupOldPortableExe() weg.
        var oldPath = exePath + ".old";
        File.Delete(oldPath);
        File.Move(exePath, oldPath);
        try
        {
            File.Move(newPath, exePath);
        }
        catch
        {
            File.Move(oldPath, exePath);
            throw;
        }

        Log($"Version {version} installiert, starte neu …");
        Process.Start(new ProcessStartInfo(exePath, RestartArguments()) { UseShellExecute = true });
        ExitFromTray();
    }

    /// <summary>Entfernt die nach einem portablen Update übrig gebliebene <c>.old</c>-EXE.</summary>
    private static void CleanupOldPortableExe()
    {
        if (Environment.ProcessPath is not { } exePath) return;
        // Der alte Prozess beendet sich evtl. gerade erst — kurz warten und notfalls beim nächsten Start.
        _ = Task.Run(async () =>
        {
            for (int i = 0; i < 10 && File.Exists(exePath + ".old"); i++)
            {
                try { File.Delete(exePath + ".old"); }
                catch { await Task.Delay(1000); }
            }
        });
    }

    private static void OpenUrl(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    // ===================== Log-Leiste =====================

    /// <summary>Hängt eine Zeile an die Log-Leiste an. Darf von jedem Thread aufgerufen werden.</summary>
    private void Log(string message, LogLevel level = LogLevel.Info)
    {
        var entry = new LogEntry { Time = DateTime.Now, Level = level, Message = message };
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => AddLogEntry(entry));
            return;
        }
        AddLogEntry(entry);
    }

    private void AddLogEntry(LogEntry entry)
    {
        // Nur mitscrollen, wenn man unten steht — sonst springt die Ansicht beim Zurücklesen weg.
        bool atEnd = LogScroll.VerticalOffset >= LogScroll.ScrollableHeight - 2;
        _log.Add(entry);
        Count(entry, +1);
        while (_log.Count > MaxLogEntries)
        {
            Count(_log[0], -1);
            _log.RemoveAt(0);
        }
        if (atEnd) LogScroll.ScrollToEnd();

        LogCountText.Text = $"{_log.Count} Zeilen" + (_logErrors > 0 ? $" · {_logErrors} Fehler" : "") + (_logWarnings > 0 ? $" · {_logWarnings} Warn." : "");

        void Count(LogEntry e, int delta)
        {
            if (e.Level == LogLevel.Error) _logErrors += delta;
            else if (e.Level == LogLevel.Warning) _logWarnings += delta;
        }
    }

    /// <summary>Umgebung und Konfiguration beim Start — damit ein gespeichertes Log ohne Rückfragen
    /// zeigt, womit die App lief. Das HA-Token wird bewusst nie geloggt.</summary>
    private void LogStartupInfo()
    {
        Log($"AetherRGB {AppVersion} gestartet ({(IsInstalled ? "installiert" : "portabel")}): {Environment.ProcessPath}");
        Log($"System: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture}), {RuntimeInformation.FrameworkDescription}, " +
            $"Prozess {(Environment.Is64BitProcess ? "64" : "32")}-Bit, " +
            $"{(MsiBoardDetector.IsElevated() ? "mit" : "ohne")} Administratorrechte, Sprache {System.Globalization.CultureInfo.CurrentUICulture.Name}", LogLevel.Debug);
        Log("Datenordner: " + Path.GetDirectoryName(AppConfig.DefaultPath), LogLevel.Debug);
        Log(_msiBoard is null
            ? "Mainboard: kein MSI-Board erkannt."
            : $"Mainboard: {_msiBoard.Manufacturer} {_msiBoard.Product} — MSI-Steuerweg: {_config.MsiMysticLight.Backend}", LogLevel.Debug);
        Log("Konfiguration: " + string.Join("; ", new[]
        {
            _config.OpenRgb.Enabled ? $"OpenRGB {_config.OpenRgb.Host}:{_config.OpenRgb.Port}" : "OpenRGB aus",
            _config.WledInstances.Count > 0 ? $"WLED {string.Join(", ", _config.WledInstances.Select(w => $"{w.Name} ({w.Host})"))}" : "kein WLED",
            _config.HomeAssistant.Enabled
                ? $"Home Assistant {_config.HomeAssistant.BaseUrl} (Token {(string.IsNullOrWhiteSpace(_config.HomeAssistant.LongLivedToken) ? "fehlt" : "gesetzt")})"
                : "Home Assistant aus",
            $"MSI {_config.MsiMysticLight.Backend}" + (_config.MsiMysticLight.Backend == MsiBackend.MysticLightSdk
                ? $" (DLL: {MsiMysticLightSdkDeviceProvider.FindSdkDll(_config.MsiMysticLight.SdkDllPath) ?? "nicht gefunden"})" : ""),
            _config.LocalApi.Enabled ? $"lokale API Port {_config.LocalApi.Port}" : "lokale API aus",
            _config.RazerChroma.Enabled ? "Razer Chroma an" : "Razer Chroma aus"
        }), LogLevel.Debug);
        Log($"Effekt-Fenster: {_scenes.Scenes.Count}, platzierte Zonen: {_scenes.Scenes.Sum(sc => sc.Items.Count)}, " +
            $"eigene LED-Anordnungen: {_shapes.Shapes.Count}", LogLevel.Debug);
    }

    private void LogDevices(IReadOnlyList<RgbDevice> devices)
    {
        Log($"{devices.Count} Gerät(e) gefunden.", devices.Count > 0 ? LogLevel.Info : LogLevel.Warning);
        foreach (var d in devices)
            Log($"  • {d.Name} [{d.Id}, {d.Vendor}{(d.IsOnline ? "" : ", offline")}] — " +
                string.Join(", ", d.Zones.Select(z => $"Zone {z.Index} „{z.Name}“: {z.LedCount} LEDs")), LogLevel.Debug);
    }

    private void OnLogSaveClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Log speichern",
            FileName = $"AetherRGB-Log-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
            DefaultExt = ".txt",
            Filter = "Textdatei (*.txt)|*.txt|Alle Dateien (*.*)|*.*",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var text = new StringBuilder()
                .AppendLine($"AetherRGB {AppVersion} — Log gespeichert am {DateTime.Now:yyyy-MM-dd HH:mm:ss}")
                .AppendLine(new string('-', 80));
            foreach (var entry in _log) text.AppendLine(entry.ToString());
            File.WriteAllText(dialog.FileName, text.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            Log("Log gespeichert: " + dialog.FileName);
        }
        catch (Exception ex)
        {
            Log("Log konnte nicht gespeichert werden: " + ExceptionText.Describe(ex), LogLevel.Error);
            MessageBox.Show(this, "Log konnte nicht gespeichert werden:\n\n" + ex.Message, "AetherRGB — Log", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _hotkeys?.Dispose();
        _gameProfileWatcher?.Dispose();
        // Beim Beenden den jetzigen Stand ins aktive Profil schreiben — sonst zeigt die Profilverwaltung bis zum
        // nächsten Wechsel den alten Stand an.
        if (_profiles is { RememberChanges: true, Active: { } activeProfile })
        {
            try { _profiles.Capture(activeProfile, _scenes); _profiles.Save(); }
            catch { /* beim Beenden nicht mehr meldbar; scenes.json hat den Stand ohnehin */ }
        }
        _customEffects.Dispose();
        _engine.Dispose();
        _screenStatusTimer.Stop();
        _screenCapture?.Dispose();
        _sensorPanels?.Dispose();
        _cooling?.Dispose();
        _aetherMouse?.Dispose(); // meldet der Maus sofort Eco statt erst nach dem 5-s-Watchdog
        _ = _api?.StopAsync();
        _chromaBridge?.Dispose();
        _ = _chromaRest?.StopAsync();
        _ = _registry.DisposeAsync();
        base.OnClosed(e);
    }
}
