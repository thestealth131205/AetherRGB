using AetherRGB.Core.Devices;
using AetherRGB.Core.Diagnostics;

namespace AetherRGB.Providers.AsRockPolychrome;

/// <summary>Direkter USB/HID-Treiber für ASRock-Polychrome-USB-Mainboards (RGB1/RGB2-Header, bis zu
/// drei adressierbare ARGB-Header, PCH/IO-Cover/PCB-Onboard-LEDs) — ohne laufendes OpenRGB nötig.
///
/// Anders als beim Redragon-Provider ist dieses Protokoll kein Rateversuch: Befehls-Codes, Offsets
/// und das Chunking für den Direct-Modus stammen 1:1 aus dem quelloffenen, gegen echte Hardware
/// verifizierten OpenRGB-Treiber (siehe <see cref="PolychromeHidProtocol"/>). Die Suche ist deshalb
/// standardmäßig aktiv, ganz ohne manuelle Vendor-/Produkt-ID-Eingabe.
///
/// Jede Zone wird einzeln in den Direct-Modus geschaltet und danach ausschließlich über
/// <see cref="PolychromeHidProtocol.BuildWriteAllZonesChunks"/> aktualisiert — das Protokoll verlangt,
/// dass jede Aktualisierung die Farben ALLER Zonen in einem Rutsch mitschickt, deshalb wird hier der
/// zuletzt bekannte Farbstand jeder Zone zwischengespeichert und bei jeder Änderung komplett neu
/// gesendet (gleiches Prinzip wie beim MSI-Direct-HID-Provider für Anschlüsse ohne Einzel-LED-Support,
/// nur dass hier tatsächlich jede LED einzeln ankommt).</summary>
public sealed class PolychromeDeviceProvider : IDeviceProvider, IProviderLog
{
    public string ProviderId => "asrock-polychrome";
    public bool IsConnected { get; private set; }

    public event Action<LogLevel, string>? Log;

    /// <summary>Fester Modus statt Direct-Modus: eine Farbe je Anschluss, nur bei Änderung geschrieben.
    /// Für Boards, deren LED-Firmware im Direct-Modus nur flackert.</summary>
    public bool StaticMode { get; }

    // Der Controller speichert im festen Modus jede Änderung dauerhaft, deshalb selten schreiben.
    private static readonly TimeSpan StaticWriteInterval = TimeSpan.FromSeconds(5);
    // Kurz warten, damit die Zonen desselben Bildes gemeinsam geschrieben werden.
    private static readonly TimeSpan StaticCollectDelay = TimeSpan.FromMilliseconds(100);
    private readonly Dictionary<PolychromeZoneType, RgbColor> _staticSent = new();
    private readonly HashSet<PolychromeZoneType> _staticTouched = new();
    private System.Diagnostics.Stopwatch? _sinceStaticWrite;

    /// <param name="staticMode">null = je nach Mainboard (<see cref="PolychromeDevices.BoardNeedsStaticMode"/>).</param>
    public PolychromeDeviceProvider(bool? staticMode = null) =>
        StaticMode = staticMode ?? PolychromeDevices.BoardNeedsStaticMode();

    private readonly PolychromeHidTransport _transport = new();
    private readonly List<PolychromeZoneInfo> _zones = new();
    private readonly Dictionary<PolychromeZoneType, RgbColor[]> _currentColors = new();
    private string _deviceName = "ASRock Polychrome USB";

    // Hersteller-Software (z. B. "Phantom Gaming Tuning"/Polychrome Sync) oder ein Firmware-Watchdog
    // kann den Direct-Modus wieder verlassen, ohne dass wir das merken — sichtbar als Flackern zwischen
    // unserer Farbe und der eigenen Onboard-Animation des Controllers. Deshalb wird der Moduswechsel
    // nicht nur einmal beim Verbinden gesendet, sondern hier regelmäßig aufgefrischt.
    private readonly System.Diagnostics.Stopwatch _modeAssertStopwatch = System.Diagnostics.Stopwatch.StartNew();
    private static readonly TimeSpan ModeAssertInterval = TimeSpan.FromSeconds(2);

    // Ein Durchlauf aller Zonen dauert auf echter Hardware rund 40 ms. Gesendet wird deshalb im
    // Hintergrund und gebündelt: Die Zonen eines Bildes landen in EINEM Durchlauf, statt je Zone
    // einmal alles zu übertragen und dabei den Effekt-Takt zu blockieren.
    private readonly object _ioLock = new();
    private readonly object _colorLock = new();
    private int _flushQueued;

    public Task ConnectAsync(CancellationToken ct = default)
    {
        _zones.Clear();
        _currentColors.Clear();
        lock (_colorLock)
        {
            _staticSent.Clear();
            _staticTouched.Clear();
        }
        _sinceStaticWrite = null;

        void Diag(string msg) => Log?.Invoke(LogLevel.Debug, $"[polychrome] {msg}");

        IsConnected = _transport.TryOpen(msg => Log?.Invoke(LogLevel.Info, msg));
        if (!IsConnected)
        {
            Log?.Invoke(LogLevel.Debug, "ASRock Polychrome USB: kein passendes Mainboard am USB gefunden " +
                        "(normal, falls kein ASRock-Board mit Polychrome-USB-Chip verbaut ist). " +
                        "Bekannte Geräte unter der ASRock-Vendor-ID: " +
                        string.Join(" | ", PolychromeHidTransport.DumpDiscoveredDevices()));
            return Task.CompletedTask;
        }

        _deviceName = "ASRock Polychrome USB" + (_transport.Device!.ProductID == PolychromeDevices.DeskminiAddressableStripPid
            ? " (Deskmini ARGB-Strip)" : "");

        // LED-Anzahl je Zone lesen (RGB1, RGB2, ARGB1, ARGB2, PCH, IOCover, PCB, Audio/ARGB3 — in
        // dieser Reihenfolge, 0x1E = Zone nicht vorhanden).
        var ledCountResponse = _transport.WriteThenRead(PolychromeHidProtocol.BuildReadHeader(PolychromeHidProtocol.LedCountCfg), Diag);
        var availabilityResponse = _transport.WriteThenRead(PolychromeHidProtocol.BuildReadHeader(PolychromeHidProtocol.HeaderAvailabilityCfg), Diag);
        var rgSwapResponse = _transport.WriteThenRead(PolychromeHidProtocol.BuildReadHeader(PolychromeHidProtocol.RgSwapCfg), Diag);

        if (ledCountResponse is null || availabilityResponse is null)
        {
            Log?.Invoke(LogLevel.Error, "ASRock Polychrome USB: Konfigurationstabellen konnten nicht gelesen werden " +
                        "(keine Antwort vom Controller). Gerät gilt als nicht verbunden.");
            IsConnected = false;
            return Task.CompletedTask;
        }

        byte availabilityBits = availabilityResponse[0x04];
        byte currentRgSwapBits = rgSwapResponse?[0x04] ?? 0;

        // Rohdaten mitloggen: Damit sich klären lässt, ob fehlende Zonen (z. B. ARGB1/ARGB2 trotz
        // aktiv genutzter ARGB-Lüfter) an einem Parsing-Fehler liegen oder tatsächlich vom Controller
        // selbst als nicht belegt gemeldet werden — in letzterem Fall sind diese Header vermutlich
        // nicht an diesen kleinen USB-Chip verdrahtet, sondern an eine andere Steuerung auf dem Board
        // (z. B. direkt über den Super-I/O-Chip), die ASRocks eigene Software über einen separaten,
        // nicht-USB-Weg anspricht. Das würde dieser Provider grundsätzlich nicht erreichen können.
        Log?.Invoke(LogLevel.Debug, "[polychrome] Rohdaten — Verfügbarkeits-Bits: " +
                    Convert.ToString(availabilityBits, 2).PadLeft(8, '0') + " (Bit 0 = RGB1 … Bit 7 = Audio/ARGB3), " +
                    "LED-Anzahl je Zone: " + string.Join(",", Enumerable.Range(0, 8).Select(i => ledCountResponse[0x04 + i])) +
                    " (0x1E = nicht vorhanden)");

        for (int i = 0; i < 8; i++)
        {
            byte ledCount = ledCountResponse[0x04 + i];
            bool available = ((availabilityBits >> i) & 1) != 0;
            if (ledCount == PolychromeHidProtocol.ZoneUnavailable || !available) continue;
            if (ledCount == 0) continue;

            var zoneType = (PolychromeZoneType)i;
            var deviceType = zoneType switch
            {
                PolychromeZoneType.Argb1 or PolychromeZoneType.Argb2 or PolychromeZoneType.Audio => PolychromeDeviceType.Addressable,
                _ => PolychromeDeviceType.Fixed
            };

            // Wie im Original (SetDeviceInfo: "newdev_info.rgswap = (configtable[8] >> zonecnt) & 1"):
            // das vom Controller selbst gemeldete RGSwap-Bit gilt für ALLE Zonentypen, nicht nur für
            // PCH/IOCover/PCB — auch RGB1/RGB2/ARGB1/ARGB2 können es gesetzt haben. Wird das hier auf
            // einen Teil der Zonen beschränkt, vertauscht AetherRGB bei den übrigen Zonen R/G nicht,
            // obwohl der Controller es erwartet — sichtbar als falsche Farben auf genau diesen Headern.
            bool rgSwap = ((currentRgSwapBits >> i) & 1) != 0;

            _zones.Add(new PolychromeZoneInfo(zoneType, ledCount, rgSwap, deviceType));
        }

        if (_zones.Count == 0)
        {
            Log?.Invoke(LogLevel.Warning, "ASRock Polychrome USB gefunden, aber keine Zonen mit LEDs gemeldet " +
                        "(Konfiguration im BIOS ggf. nicht gesetzt).");
            IsConnected = false;
            return Task.CompletedTask;
        }

        // Baseline wie im Original einmal persistieren, danach für den Direct-Modus deaktivieren
        // (verhindert Flackern bei jedem Update) — siehe Klassen-Kommentar.
        // Im festen Modus wird beim Verbinden nichts geschrieben: Die gespeicherten Farben bleiben, bis
        // tatsächlich eine neue kommt.
        if (!StaticMode)
        {
            _transport.WriteThenRead(PolychromeHidProtocol.BuildWriteRgSwap(_zones.Select(z => z.RgSwap).ToArray()), Diag);
            _transport.WriteThenRead(PolychromeHidProtocol.BuildWriteRgSwap(new bool[8]), Diag);
        }

        foreach (var zone in _zones)
        {
            _currentColors[zone.ZoneType] = Enumerable.Repeat(new RgbColor(0, 0, 0), zone.LedCount).ToArray();
            if (StaticMode) continue;
            _transport.WriteThenRead(PolychromeHidProtocol.BuildWriteZone(
                zone.ZoneType, PolychromeHidProtocol.ModeDirect, PolychromeHidProtocol.SpeedDefault,
                new RgbColor(0, 0, 0), zone.RgSwap, allZone: false), Diag);
        }

        _modeAssertStopwatch.Restart();

        Log?.Invoke(LogLevel.Info, $"ASRock Polychrome USB verbunden: {_zones.Count} Zone(n) — " +
                    string.Join(", ", _zones.Select(z => $"{z.DisplayName} ({z.LedCount} LED, {z.DeviceType})")));
        if (_zones.Count == 1)
            Log?.Invoke(LogLevel.Info, "ASRock Polychrome USB: nur 1 Zone gemeldet. Weitere Header " +
                        "(RGB2, ARGB1/2, PCH, IO Cover, PCB) erscheinen nur, wenn das Board sie als " +
                        "belegt meldet — meist eine Frage der BIOS-Einstellung „RGB LED\" bzw. ob dort " +
                        "wirklich ein Gerät angeschlossen ist, nicht ein Fehler in AetherRGB.");
        if (StaticMode)
            Log?.Invoke(LogLevel.Info, "ASRock Polychrome USB: Fester Modus aktiv — eine Farbe je Anschluss, " +
                        $"höchstens alle {StaticWriteInterval.TotalSeconds:0} s. Verläufe und schnelle Effekte " +
                        "sind damit nicht möglich (abschaltbar in den Einstellungen).");
        Log?.Invoke(LogLevel.Info, "ASRock Polychrome USB: Läuft daneben noch ASRocks eigene Software " +
                    "(z. B. „Phantom Gaming Tuning\"/Polychrome Sync, auch als Hintergrunddienst), " +
                    "steuert die auf diesem Rechner denselben Header mit — sie schreibt dann zwischen " +
                    "unseren Farben immer wieder ihre eigene Animation drüber (sichtbares Flackern " +
                    "zwischen unserer Farbe und einem Eigenton des Boards). Dann hilft nur, die ASRock-" +
                    "Software vollständig zu schließen bzw. ihren Dienst zu beenden.");
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<RgbDevice>> GetDevicesAsync(CancellationToken ct = default)
    {
        if (!IsConnected || _zones.Count == 0)
            return Task.FromResult<IReadOnlyList<RgbDevice>>(Array.Empty<RgbDevice>());

        var device = new RgbDevice
        {
            Id = $"{ProviderId}:0",
            Name = _deviceName,
            Vendor = DeviceVendor.AsRockPolychrome,
            Zones = _zones.Select((z, idx) => new LedZone { Index = idx, Name = z.DisplayName, LedCount = z.LedCount }).ToList(),
            IsOnline = true
        };
        return Task.FromResult<IReadOnlyList<RgbDevice>>(new[] { device });
    }

    public Task SetZoneColorAsync(string deviceId, int zoneIndex, RgbColor color, CancellationToken ct = default)
    {
        if (!IsConnected || zoneIndex < 0 || zoneIndex >= _zones.Count) return Task.CompletedTask;
        var zone = _zones[zoneIndex];
        return SetZoneColorsAsync(deviceId, zoneIndex, Enumerable.Repeat(color, zone.LedCount).ToList(), ct);
    }

    public Task SetZoneColorsAsync(string deviceId, int zoneIndex, IReadOnlyList<RgbColor> colors, CancellationToken ct = default)
    {
        if (!IsConnected || zoneIndex < 0 || zoneIndex >= _zones.Count || colors.Count == 0) return Task.CompletedTask;

        var zone = _zones[zoneIndex];
        var buffer = new RgbColor[zone.LedCount];
        for (int i = 0; i < buffer.Length; i++)
            buffer[i] = colors[Math.Min(i, colors.Count - 1)];
        lock (_colorLock)
        {
            _currentColors[zone.ZoneType] = buffer;
            _staticTouched.Add(zone.ZoneType);
        }

        if (StaticMode) QueueStaticWrite();
        else QueueFlush();
        return Task.CompletedTask;
    }

    /// <summary>Stellt höchstens einen weiteren Sende-Durchlauf an; Änderungen, die bis zu dessen Start
    /// eintreffen, nimmt er mit.</summary>
    private void QueueFlush()
    {
        if (Interlocked.Exchange(ref _flushQueued, 1) != 0) return;
        _ = Task.Run(() =>
        {
            lock (_ioLock)
            {
                Interlocked.Exchange(ref _flushQueued, 0);
                if (!IsConnected) return;
                try { FlushAllZones(); }
                catch (Exception ex) { Log?.Invoke(LogLevel.Error, $"ASRock Polychrome USB: Senden fehlgeschlagen: {ex.Message}"); }
            }
        });
    }

    private void QueueStaticWrite()
    {
        if (Interlocked.Exchange(ref _flushQueued, 1) != 0) return;
        _ = Task.Run(async () =>
        {
            var wait = _sinceStaticWrite is { } since ? StaticWriteInterval - since.Elapsed : TimeSpan.Zero;
            await Task.Delay(wait > StaticCollectDelay ? wait : StaticCollectDelay);

            bool again = false;
            lock (_ioLock)
            {
                if (IsConnected)
                {
                    try { WriteStaticZones(); }
                    catch (Exception ex) { Log?.Invoke(LogLevel.Error, $"ASRock Polychrome USB: Senden fehlgeschlagen: {ex.Message}"); }
                }
                Interlocked.Exchange(ref _flushQueued, 0);
                // Während des Schreibens eingetroffene Änderungen nicht verlieren.
                if (IsConnected) again = PendingStaticZones().Count > 0;
            }
            if (again) QueueStaticWrite();
        });
    }

    /// <summary>Zonen, deren Mittelwert-Farbe sich seit dem letzten Schreiben geändert hat.</summary>
    private List<(PolychromeZoneInfo Zone, RgbColor Color)> PendingStaticZones()
    {
        var pending = new List<(PolychromeZoneInfo, RgbColor)>();
        lock (_colorLock)
        {
            foreach (var zone in _zones)
            {
                if (!_staticTouched.Contains(zone.ZoneType)) continue;
                var colors = _currentColors[zone.ZoneType];
                var average = new RgbColor(
                    (byte)colors.Average(c => c.R), (byte)colors.Average(c => c.G), (byte)colors.Average(c => c.B));
                if (!_staticSent.TryGetValue(zone.ZoneType, out var sent) || sent != average)
                    pending.Add((zone, average));
            }
        }
        return pending;
    }

    private void WriteStaticZones()
    {
        void Diag(string msg) => Log?.Invoke(LogLevel.Debug, $"[polychrome] {msg}");

        var pending = PendingStaticZones();
        foreach (var (zone, color) in pending)
        {
            _transport.WriteThenRead(PolychromeHidProtocol.BuildWriteZone(
                zone.ZoneType, PolychromeHidProtocol.ModeStatic, PolychromeHidProtocol.SpeedDefault,
                color, zone.RgSwap, allZone: false), Diag);
            lock (_colorLock) _staticSent[zone.ZoneType] = color;
        }
        if (pending.Count > 0) _sinceStaticWrite = System.Diagnostics.Stopwatch.StartNew();
    }

    /// <summary>Sendet den zwischengespeicherten Farbstand aller Zonen auf einmal — das Protokoll
    /// erlaubt kein Aktualisieren einer einzelnen Zone im Direct-Modus.</summary>
    private void FlushAllZones()
    {
        void Diag(string msg) => Log?.Invoke(LogLevel.Debug, $"[polychrome] {msg}");

        // Direct-Modus regelmäßig neu anfordern (siehe Feldkommentar zu _modeAssertStopwatch) — wird
        // der Modus von außen (Hersteller-Software, Firmware-Watchdog) zurückgesetzt, holt sich
        // AetherRGB ihn spätestens nach ModeAssertInterval wieder zurück, statt dauerhaft zu flackern.
        if (_modeAssertStopwatch.Elapsed >= ModeAssertInterval)
        {
            foreach (var zone in _zones)
                _transport.WriteThenRead(PolychromeHidProtocol.BuildWriteZone(
                    zone.ZoneType, PolychromeHidProtocol.ModeDirect, PolychromeHidProtocol.SpeedDefault,
                    _currentColors[zone.ZoneType].FirstOrDefault(), zone.RgSwap, allZone: false), Diag);
            _modeAssertStopwatch.Restart();
        }

        List<PolychromeHidProtocol.ChannelColors> channels;
        lock (_colorLock)
            channels = _zones
                .Select(z => new PolychromeHidProtocol.ChannelColors(z.RgSwap, z.DeviceType == PolychromeDeviceType.Addressable, _currentColors[z.ZoneType]))
                .ToList();

        foreach (var chunk in PolychromeHidProtocol.BuildWriteAllZonesChunks(channels))
            _transport.WriteThenRead(chunk, Diag);
    }

    /// <summary>Sicherer erster Test: setzt alle Zonen auf eine auffällige Testfarbe (Magenta) und
    /// lässt den Aufrufer (UI) den Nutzer fragen, ob die LEDs tatsächlich reagiert haben.</summary>
    public async Task<bool> RunSafeColorTestAsync(CancellationToken ct = default)
    {
        if (!IsConnected) return false;
        foreach (var zone in _zones)
            await SetZoneColorAsync($"{ProviderId}:0", _zones.IndexOf(zone), new RgbColor(255, 0, 255), ct);
        return true;
    }

    public ValueTask DisposeAsync()
    {
        lock (_ioLock)
        {
            IsConnected = false;
            _transport.Dispose();
        }
        return ValueTask.CompletedTask;
    }
}
