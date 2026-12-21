// SPDX-License-Identifier: GPL-3.0-or-later
//
// RGB-Arbeitsspeicher mit ENE-Controller (u. a. G.Skill Trident Z RGB/Neo) direkt am AMD-Chipsatz-SMBus —
// ohne OpenRGB, ohne PawnIO, ohne Hersteller-Software.
//
// Erkennung/Umadressierung (Abschnitt "Remap" + Adressliste) 1:1 aus OpenRGB
//   Controllers/ENESMBusController/ENESMBusControllerDetect.cpp, DetectENESMBusDRAMControllers()
//   (Adam Honse alias CalcProgrammer1, GPL-2.0-or-later):
//   Nicht umadressierte Controller antworten alle auf 0x77; je Slot wird ENE_REG_SLOT_INDEX und danach
//   ENE_REG_I2C_ADDRESS (neue Adresse << 1) geschrieben — nur der Controller in diesem Slot übernimmt sie.
//
// Ergänzung (am Zielrechner 2026-12-20 gegen echte Hardware geprüft): MSI Center legt beide G.Skill-
// Riegel auf DIESELBE Adresse 0x70 — dann reagieren beide gleichzeitig und sind nicht einzeln steuerbar.
// Derselbe Slot-Mechanismus funktioniert auch von 0x70 aus: Slot 3 + neue Adresse 0x71 → genau ein Riegel
// zieht um (Nutzer sah danach "einer rot, einer blau"). Das Umadressieren ist flüchtig (bis zum nächsten
// Kaltstart), es wird nichts im Controller gespeichert (kein ENE_SAVE_VAL). Die SPD-EEPROMs (0x50–0x57)
// werden nur gelesen (Byte 0, um belegte Slots zu erkennen), nie beschrieben.
using AetherRGB.Core.Devices;
using AetherRGB.Core.Diagnostics;
using Microsoft.Win32;

namespace AetherRGB.Providers.EneSmbus;

public sealed class EneDramDeviceProvider : IDeviceProvider, IProviderLog
{
    public string ProviderId => "enedram";
    public bool IsConnected { get; private set; }
    public event Action<LogLevel, string>? Log;

    /// <summary>Richtet den Port-Treiber ein, falls er noch nicht läuft (App: über die in
    /// LibreHardwareMonitorLib eingebettete inpoutx64.dll).</summary>
    public Func<bool>? EnsureDriver { get; init; }

    /// <summary>Riegel, die sich eine Adresse teilen, auf eigene Adressen verteilen (flüchtig bis zum
    /// Kaltstart). Aus = alle Riegel auf einer Adresse zeigen dieselben Farben.</summary>
    public bool SplitSharedAddresses { get; init; } = true;

    /// <summary>Obergrenze für Farb-Updates pro Sekunde und Riegel (ein Update = 16 SMBus-Transaktionen
    /// bei 8 LEDs, ca. 5–10 ms).</summary>
    public int MaxFps { get; set; } = 30;

    /// <summary>Adressliste ene_ram_addresses aus ENESMBusControllerDetect.cpp.</summary>
    private static readonly byte[] RamAddresses =
        { 0x70, 0x71, 0x72, 0x73, 0x74, 0x75, 0x76, 0x77, 0x4F, 0x66, 0x67, 0x39, 0x3A, 0x3B, 0x3C, 0x3D };
    private const byte DefaultAddress = 0x77;
    private const byte SpdBase = 0x50;

    private sealed class Stick
    {
        public required EneSmbusController Controller { get; init; }
        public required string Id { get; init; }
        public required string Name { get; init; }
        public byte[] Colors = Array.Empty<byte>();
        public volatile bool Dirty;
        /// <summary>Hat schon eine Farbe vom Effekt bekommen — erst dann übernimmt AetherRGB den Riegel.</summary>
        public volatile bool Claimed;
        public bool DirectOn;
        public long LastSent;
    }

    private IPortIo? _io;
    private Piix4SmBus? _bus;
    private readonly List<Stick> _sticks = new();
    private Thread? _worker;
    private volatile bool _stopping;
    private readonly AutoResetEvent _wake = new(false);
    private readonly object _gate = new();

    public Task ConnectAsync(CancellationToken ct = default) => Task.Run(Connect, ct);

    private void Connect()
    {
        lock (_gate)
        {
            Shutdown(handBack: true);
            IsConnected = false;

            if (!HasAmdFchSmBus())
            {
                Info(LogLevel.Info, "Kein AMD-Chipsatz-SMBus (PCI 1022:790B) gefunden — ENE-DRAM wird nur auf AMD-Boards unterstützt.");
                return;
            }

            _io = InpOutPortIo.TryOpen(EnsureDriver, out var error);
            if (_io is null) { Info(LogLevel.Warning, error); return; }
            _bus = new Piix4SmBus(_io);

            try
            {
                if (!_bus.IsPresent())
                {
                    Info(LogLevel.Warning, $"An Port 0x{Piix4SmBus.PrimaryBase:X4} antwortet kein SMBus-Host.");
                    Shutdown(handBack: false);
                    return;
                }

                using (_bus.Lock(2000))
                    Detect(_bus);
            }
            catch (Exception ex)
            {
                Info(LogLevel.Error, $"Erkennung fehlgeschlagen: {ExceptionText.Describe(ex)}");
                Shutdown(handBack: false);
                return;
            }

            if (_sticks.Count == 0)
            {
                Info(LogLevel.Info, "Kein RGB-Arbeitsspeicher mit ENE-Controller gefunden.");
                Shutdown(handBack: false);
                return;
            }

            if (System.Diagnostics.Process.GetProcessesByName("Mystic_Light_Service").Length > 0)
                Info(LogLevel.Warning, "MSI Mystic Light läuft und steuert den Arbeitsspeicher evtl. mit — bei Flackern in " +
                                       "MSI Center den RAM aus Mystic Light Sync nehmen.");

            IsConnected = true;
            _stopping = false;
            _worker = new Thread(SendLoop) { IsBackground = true, Name = "AetherRGB ENE DRAM" };
            _worker.Start();
        }
    }

    /// <summary>Aufrufer hält den SMBus-Mutex.</summary>
    private void Detect(Piix4SmBus bus)
    {
        // Belegte DIMM-Slots über die SPD-EEPROMs (nur lesen).
        var slots = Enumerable.Range(0, 8).Where(s => bus.ReadByteData((byte)(SpdBase + s), 0x00) >= 0).ToList();
        Info(LogLevel.Debug, "Belegte DIMM-Slots (SPD): " + (slots.Count == 0 ? "keine gefunden" : string.Join(", ", slots)));

        // Welcher Riegel (DIMM-Slot) auf welcher Adresse sitzt — nur, wo wir es selbst festgelegt haben.
        // Daraus entsteht die Geräte-ID: Die Adresse taugt dafür nicht, sie hängt davon ab, wer die Riegel
        // seit dem Kaltstart umadressiert hat (MSI Center: beide auf 0x70 → Trennen ergibt 0x70/0x71;
        // ohne MSI Center: OpenRGB-Verfahren ab 0x77 ergibt 0x72/0x73). Mit Adress-IDs fielen die Riegel
        // nach einem Kaltstart aus allen Effekt-Fenstern und blieben im Direct-Modus schwarz.
        var slotOf = new Dictionary<byte, int>();

        // --- OpenRGB: Controller auf 0x77 nacheinander umadressieren ---
        // Ergänzung: zuerst die laut SPD belegten Slots, dann (wie im Original) alle übrigen.
        int idx = -1;
        foreach (int slot in slots.Concat(Enumerable.Range(0, 8).Except(slots)))
        {
            if (bus.ReadByte(DefaultAddress) < 0) break;
            int res;
            do
            {
                idx++;
                if (idx >= RamAddresses.Length) break;
                res = bus.ReadByte(RamAddresses[idx]);
            } while (res >= 0);

            if (idx < RamAddresses.Length)
            {
                byte target = RamAddresses[idx];
                EneSmbusController.RegisterWrite(bus, DefaultAddress, EneSmbusController.RegSlotIndex, (byte)slot);
                EneSmbusController.RegisterWrite(bus, DefaultAddress, EneSmbusController.RegI2CAddress, (byte)(target << 1));
                Thread.Sleep(5);
                if (EneSmbusController.Test(bus, target))
                {
                    slotOf[target] = slot;
                    Info(LogLevel.Info, $"Slot {slot}: Controller von 0x77 nach 0x{target:X2} umadressiert.");
                }
            }
        }

        var found = RamAddresses.Where(a => EneSmbusController.Test(bus, a)).ToList();

        // --- Ergänzung: mehrere Riegel auf einer Adresse trennen ---
        if (SplitSharedAddresses && slots.Count > found.Count && found.Count > 0)
        {
            Info(LogLevel.Info, $"{slots.Count} belegte Slots, aber nur {found.Count} ENE-Adresse(n) — Riegel teilen sich eine Adresse, verteile sie.");
            // Absteigend: der Riegel im niedrigsten Slot bleibt auf der bisherigen (niedrigeren) Adresse.
            foreach (var shared in found.ToList())
            {
                foreach (var slot in slots.OrderByDescending(s => s))
                {
                    if (found.Count >= slots.Count) break;
                    byte? free = RamAddresses.Where(a => a != DefaultAddress && !found.Contains(a))
                                             .Cast<byte?>()
                                             .FirstOrDefault(a => bus.ReadByte(a!.Value) < 0 && bus.ReadByteData(a.Value, 0x00) < 0);
                    if (free is null) break;

                    EneSmbusController.RegisterWrite(bus, shared, EneSmbusController.RegSlotIndex, (byte)slot);
                    EneSmbusController.RegisterWrite(bus, shared, EneSmbusController.RegI2CAddress, (byte)(free.Value << 1));
                    Thread.Sleep(5);
                    if (EneSmbusController.Test(bus, free.Value))
                    {
                        Info(LogLevel.Info, $"Slot {slot}: von 0x{shared:X2} nach 0x{free.Value:X2} verlegt.");
                        slotOf[free.Value] = slot;
                        found.Add(free.Value);
                        // Lag nur dieser eine Riegel auf "shared", ist die Adresse jetzt leer.
                        if (!EneSmbusController.Test(bus, shared)) found.Remove(shared);
                    }
                }
            }
            found = RamAddresses.Where(a => EneSmbusController.Test(bus, a)).ToList();
        }

        // Adressen, die schon vorher belegt waren (oder nach dem Trennen übrig blieben): die noch nicht
        // zugeordneten Slots in Adress-Reihenfolge verteilen — beide Umadressier-Verfahren vergeben in
        // aufsteigender Slot-Reihenfolge. Passt die Anzahl nicht, bleibt die Adresse als ID.
        var unknownAddrs = found.Where(a => !slotOf.ContainsKey(a)).ToList();
        var freeSlots = slots.Where(s => !slotOf.ContainsValue(s)).ToList();
        if (unknownAddrs.Count > 0 && unknownAddrs.Count == freeSlots.Count)
            for (int i = 0; i < unknownAddrs.Count; i++) slotOf[unknownAddrs[i]] = freeSlots[i];

        int n = 0;
        foreach (var addr in found.OrderBy(a => slotOf.TryGetValue(a, out var s) ? s : 100 + Array.IndexOf(RamAddresses, a)))
        {
            var ctrl = EneSmbusController.Open(bus, addr, out var name);
            if (ctrl is null)
            {
                Info(LogLevel.Warning, $"ENE-Controller auf 0x{addr:X2} mit unbekanntem Namen '{name}' — übersprungen (wie in OpenRGB).");
                continue;
            }
            n++;
            bool hasSlot = slotOf.TryGetValue(addr, out int slot);
            // Direct-Modus erst mit der ersten Farbe vom Effekt (SendLoop) — ein Riegel, der in keinem
            // Effekt-Fenster liegt, zeigt so weiter seinen eigenen Effekt statt dunkel zu bleiben.
            _sticks.Add(new Stick
            {
                Controller = ctrl,
                Id = hasSlot ? $"{ProviderId}:slot{slot}" : $"{ProviderId}:{addr:X2}",
                Name = hasSlot ? $"Arbeitsspeicher DIMM-Slot {slot + 1} (ENE {name})" : $"Arbeitsspeicher {n} (ENE {name}, 0x{addr:X2})",
                Colors = new byte[ctrl.LedCount * 3]
            });
            Info(LogLevel.Info, $"Arbeitsspeicher {n}: ENE '{name}' auf 0x{addr:X2}" + (hasSlot ? $" (Slot {slot})" : " (Slot unbekannt)") +
                                $", {ctrl.LedCount} LEDs, Farbregister 0x{ctrl.DirectRegister:X4}, ID {_sticks[^1].Id}.");
        }
    }

    public Task<IReadOnlyList<RgbDevice>> GetDevicesAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            IReadOnlyList<RgbDevice> list = !IsConnected ? Array.Empty<RgbDevice>() : _sticks.Select(s => new RgbDevice
            {
                Id = s.Id,
                Name = s.Name,
                Vendor = DeviceVendor.Generic,
                IsOnline = true,
                Zones = new[] { new LedZone { Index = 0, Name = "LEDs", LedCount = s.Controller.LedCount } }
            }).ToList();
            return Task.FromResult(list);
        }
    }

    public Task SetZoneColorAsync(string deviceId, int zoneIndex, RgbColor color, CancellationToken ct = default)
    {
        var stick = Find(deviceId, zoneIndex);
        if (stick is null) return Task.CompletedTask;
        var buf = new byte[stick.Controller.LedCount * 3];
        for (int i = 0; i < stick.Controller.LedCount; i++) { buf[i * 3] = color.R; buf[i * 3 + 1] = color.G; buf[i * 3 + 2] = color.B; }
        Queue(stick, buf);
        return Task.CompletedTask;
    }

    public Task SetZoneColorsAsync(string deviceId, int zoneIndex, IReadOnlyList<RgbColor> colors, CancellationToken ct = default)
    {
        var stick = Find(deviceId, zoneIndex);
        if (stick is null || colors.Count == 0) return Task.CompletedTask;
        var buf = new byte[stick.Controller.LedCount * 3];
        for (int i = 0; i < stick.Controller.LedCount; i++)
        {
            var c = colors[Math.Min(i, colors.Count - 1)];
            buf[i * 3] = c.R; buf[i * 3 + 1] = c.G; buf[i * 3 + 2] = c.B;
        }
        Queue(stick, buf);
        return Task.CompletedTask;
    }

    private Stick? Find(string deviceId, int zoneIndex)
    {
        if (!IsConnected || zoneIndex != 0) return null;
        lock (_gate) return _sticks.FirstOrDefault(s => s.Id == deviceId);
    }

    private void Queue(Stick stick, byte[] rgb)
    {
        lock (stick)
        {
            if (stick.Claimed && stick.Colors.AsSpan().SequenceEqual(rgb)) return;
            stick.Colors = rgb;
            stick.Claimed = true;
            stick.Dirty = true;
        }
        _wake.Set();
    }

    /// <summary>Eigener Thread: SMBus-Transaktionen blockieren einige Millisekunden und sollen die
    /// Effekt-Engine nicht aufhalten. Alle 2 s werden Direct-Modus und Farben erneut gesetzt, falls
    /// andere Software (MSI Center) dazwischengefunkt hat.</summary>
    private void SendLoop()
    {
        var bus = _bus!;
        long lastRefresh = Environment.TickCount64;
        int errors = 0;
        int wait = 100;
        while (!_stopping)
        {
            _wake.WaitOne(wait);
            if (_stopping) break;

            long now = Environment.TickCount64;
            bool refresh = now - lastRefresh >= 2000;
            if (refresh) lastRefresh = now;
            long minInterval = 1000 / Math.Clamp(MaxFps, 1, 60);
            wait = 100;

            foreach (var s in _sticks)
            {
                if (!s.Claimed || !(s.Dirty || refresh)) continue;
                long due = s.LastSent + minInterval - now;
                if (!refresh && due > 0) { wait = (int)Math.Min(wait, due); continue; }

                byte[] colors;
                lock (s) { colors = s.Colors; s.Dirty = false; }
                try
                {
                    using (bus.Lock(200))
                    {
                        // Farben vor dem Umschalten schreiben, damit der Riegel nicht kurz schwarz blitzt.
                        if (!s.Controller.SetAllColorsDirect(colors)) errors++;
                        if (refresh || !s.DirectOn)
                        {
                            if (s.Controller.SetDirect(true)) s.DirectOn = true;
                            else errors++;
                        }
                    }
                }
                catch (TimeoutException) { s.Dirty = true; errors++; }
                catch (Exception ex)
                {
                    errors++;
                    if (errors % 50 == 1) Info(LogLevel.Warning, $"Senden fehlgeschlagen: {ExceptionText.Describe(ex)}");
                }
                s.LastSent = now;
            }

            if (errors >= 100)
            {
                Info(LogLevel.Warning, "Viele SMBus-Fehler beim Senden (andere Software auf dem Bus?).");
                errors = 0;
            }
        }
    }

    private static bool HasAmdFchSmBus()
    {
        try
        {
            using var pci = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\PCI");
            return pci?.GetSubKeyNames().Any(n => n.StartsWith("VEN_1022&DEV_790B", StringComparison.OrdinalIgnoreCase)) == true;
        }
        catch { return false; }
    }

    private void Info(LogLevel level, string msg) => Log?.Invoke(level, msg);

    /// <summary>Thread stoppen; bei <paramref name="handBack"/> Direct-Modus verlassen, damit die Riegel
    /// wieder ihren eigenen Effekt zeigen.</summary>
    private void Shutdown(bool handBack)
    {
        _stopping = true;
        _wake.Set();
        if (_worker is { } w && w != Thread.CurrentThread) w.Join(1000);
        _worker = null;

        if (handBack && _bus is not null && _sticks.Count > 0)
        {
            try
            {
                using (_bus.Lock(500))
                    foreach (var s in _sticks.Where(s => s.Claimed)) s.Controller.SetDirect(false);
            }
            catch { /* best effort */ }
        }
        _sticks.Clear();
        _bus?.Dispose(); _bus = null;
        _io?.Dispose(); _io = null;
        IsConnected = false;
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate) Shutdown(handBack: true);
        return ValueTask.CompletedTask;
    }
}
