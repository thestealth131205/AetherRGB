using AetherRGB.Core.Devices;
using AetherRGB.Core.Diagnostics;
using HidSharp;

namespace AetherRGB.Providers.ZuoyaX51;

/// <summary>Zuoya X51 als AetherRGB-Gerät. Zwei Aufgaben in einem:
///  1. Geräte-Provider: jede der 87 Tasten ist eine LED (Zone „Tasten“), AetherRGB-Effekte laufen direkt
///     auf der Tastatur (die Tastatur wird dafür in ihren Einzeltasten-Modus geschaltet).
///  2. Tastatur-Verwaltung (Ersatz für die Original-Software X51.exe): Profile, Lichtmodi, Tastenfarben,
///     Tastenbelegung und Makros übertragen – siehe <see cref="ApplyAllAsync"/>.</summary>
public sealed class ZuoyaX51DeviceProvider : IDeviceProvider, IProviderLog
{
    public string ProviderId => "zuoyax51";
    public bool IsConnected { get; private set; }
    public string StatusText { get; private set; } = "Nicht verbunden";
    public event Action<LogLevel, string>? Log;
    public event Action? StatusChanged;

    public ZuoyaStore Store { get; }

    /// <summary>Höchstens so viele Bilder pro Sekunde an die Tastatur (ein Bild = 1 USB-Paket).</summary>
    public int MaxFps { get; set; } = 20;

    private HidStream? _cmd;
    private HidStream? _data;
    private bool _customModeOn;
    private DateTime _lastFrame = DateTime.MinValue;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public ZuoyaX51DeviceProvider(ZuoyaStore? store = null)
    {
        Store = store ?? ZuoyaStore.LoadOrCreate();
    }

    // ===================== Verbindung =====================

    public Task ConnectAsync(CancellationToken ct = default)
    {
        Close();
        int seen = 0;
        try
        {
            foreach (var d in DeviceList.Local.GetHidDevices(ZuoyaX51Protocol.VendorId, ZuoyaX51Protocol.ProductId))
            {
                seen++;
                int len = d.GetMaxFeatureReportLength();
                if (len == ZuoyaX51Protocol.CmdLength && _cmd is null && d.TryOpen(out var c)) _cmd = c;
                else if (len == ZuoyaX51Protocol.DataLength && _data is null && d.TryOpen(out var s)) _data = s;
            }
        }
        catch (Exception ex)
        {
            Log?.Invoke(LogLevel.Warning, $"Zuoya X51: Suche fehlgeschlagen: {ex.Message}");
        }
        IsConnected = _cmd is not null && _data is not null;
        StatusText = IsConnected
            ? $"Verbunden ({seen} USB-Schnittstellen)"
            : seen == 0
                ? "Keine Zuoya X51 gefunden (VID 258A / PID 0016)"
                : $"Tastatur gefunden, aber Steuer-Schnittstelle nicht frei ({seen} Schnittstellen) – läuft die Original-Software noch?";
        Log?.Invoke(IsConnected ? LogLevel.Info : LogLevel.Warning, "Zuoya X51: " + StatusText);
        if (!IsConnected) Close();
        _customModeOn = false;
        StatusChanged?.Invoke();
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<RgbDevice>> GetDevicesAsync(CancellationToken ct = default)
    {
        if (!IsConnected) return Task.FromResult<IReadOnlyList<RgbDevice>>(Array.Empty<RgbDevice>());
        var dev = new RgbDevice
        {
            Id = $"{ProviderId}:keyboard",
            Name = "Zuoya X51 Tastatur",
            Vendor = DeviceVendor.Generic,
            Zones = new[] { new LedZone { Index = 0, Name = "Tasten", LedCount = ZuoyaX51Layout.Keys.Length } },
            IsOnline = true
        };
        return Task.FromResult<IReadOnlyList<RgbDevice>>(new[] { dev });
    }

    // ===================== Live-Farben (AetherRGB-Effekte) =====================

    public Task SetZoneColorAsync(string deviceId, int zoneIndex, RgbColor color, CancellationToken ct = default)
        => SetZoneColorsAsync(deviceId, zoneIndex, Enumerable.Repeat(color, ZuoyaX51Layout.Keys.Length).ToArray(), ct);

    /// <summary>Farben in der Reihenfolge von <see cref="ZuoyaX51Layout.Keys"/> (links oben nach rechts unten).</summary>
    public async Task SetZoneColorsAsync(string deviceId, int zoneIndex, IReadOnlyList<RgbColor> colors, CancellationToken ct = default)
    {
        if (!IsConnected || colors.Count == 0) return;
        if ((DateTime.UtcNow - _lastFrame).TotalMilliseconds < 1000.0 / Math.Max(1, MaxFps)) return;
        _lastFrame = DateTime.UtcNow;
        await _lock.WaitAsync(ct);
        try
        {
            int group = Store.ActiveProfile.Group;
            if (!_customModeOn)
            {
                await WriteModeCoreAsync(Store.ActiveProfile, ZuoyaX51Protocol.CustomMode, ct);
                _customModeOn = true;
            }
            var groups = EmptyGroups();
            for (int i = 0; i < colors.Count && i < ZuoyaX51Layout.Keys.Length; i++)
            {
                var k = ZuoyaX51Layout.Keys[i];
                if (k.Led < ZuoyaX51Protocol.Leds) groups[group][k.Led] = (colors[i].R, colors[i].G, colors[i].B);
            }
            foreach (var p in ZuoyaX51Protocol.LedPackets(groups, onlyGroup: group)) Send(_data!, p);
        }
        catch (Exception ex) { Fail(ex); }
        finally { _lock.Release(); }
    }

    // ===================== Tastatur-Verwaltung =====================

    /// <summary>Aktives Profil komplett übertragen: Makros, Tastenbelegung, Farbpalette, Tastenfarben, Lichtmodus.</summary>
    public async Task<bool> ApplyAllAsync(CancellationToken ct = default)
    {
        return await RunAsync("Profil übertragen", async () =>
        {
            var p = Store.ActiveProfile;
            await UnlockAsync(ct);

            var slots = Store.Macros.Take(ZuoyaX51Protocol.MacroSlots).Select(m => m.Encode()).ToList();
            if (slots.Count == 0) slots.Add(new byte[ZuoyaX51Protocol.MacroSlot]);
            foreach (var pkt in ZuoyaX51Protocol.MacroPages(slots)) { Send(_data!, pkt); await Task.Delay(30, ct); }

            // Belegung lesen, nur geänderte Einträge ersetzen, zurückschreiben (wie SyncKB=1 im Original)
            var map = ZuoyaX51Protocol.KeymapFromBytes(await QueryAsync(ZuoyaX51Protocol.ReadKeymap(), 0x84, ct));
            if (Store.FactoryKeymap is null) { Store.FactoryKeymap = (uint[])map.Clone(); Store.Save(); }
            foreach (var key in ZuoyaX51Layout.Keys)
            {
                uint? code = Store.CodeFor(key);
                map[key.Matrix] = code ?? Store.FactoryKeymap[key.Matrix];
            }
            Send(_data!, ZuoyaX51Protocol.WriteKeymap(map));
            await Task.Delay(30, ct);

            await WriteLightingCoreAsync(p, ct);
            _customModeOn = p.Mode == ZuoyaX51Protocol.CustomMode;
        }, ct);
    }

    /// <summary>Nur Licht (Palette, Tastenfarben, Modus) übertragen – schneller als <see cref="ApplyAllAsync"/>.</summary>
    public async Task<bool> ApplyLightingAsync(CancellationToken ct = default)
    {
        return await RunAsync("Licht übertragen", async () =>
        {
            await UnlockAsync(ct);
            await WriteLightingCoreAsync(Store.ActiveProfile, ct);
            _customModeOn = Store.ActiveProfile.Mode == ZuoyaX51Protocol.CustomMode;
        }, ct);
    }

    /// <summary>Tastenbelegung aus der Tastatur lesen (Werksbelegung für „Standard“ merken).</summary>
    public async Task<bool> ReadKeymapAsync(CancellationToken ct = default)
    {
        return await RunAsync("Belegung lesen", async () =>
        {
            var map = ZuoyaX51Protocol.KeymapFromBytes(await QueryAsync(ZuoyaX51Protocol.ReadKeymap(), 0x84, ct));
            Store.FactoryKeymap = map;
            Store.Save();
        }, ct);
    }

    /// <summary>Profil nach Name aktivieren und übertragen.</summary>
    public Task<bool> SwitchProfileAsync(string name, CancellationToken ct = default)
    {
        int i = Store.Profiles.FindIndex(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (i < 0) return Task.FromResult(false);
        Store.Active = i;
        Store.Save();
        return ApplyAllAsync(ct);
    }

    private async Task<bool> RunAsync(string what, Func<Task> action, CancellationToken ct)
    {
        if (!IsConnected) await ConnectAsync(ct);
        if (!IsConnected) return false;
        await _lock.WaitAsync(ct);
        try
        {
            await action();
            Log?.Invoke(LogLevel.Info, $"Zuoya X51: {what} – fertig.");
            return true;
        }
        catch (Exception ex) { Fail(ex); return false; }
        finally { _lock.Release(); }
    }

    // ===================== Interne USB-Schritte =====================

    private async Task UnlockAsync(CancellationToken ct)
    {
        if (!Store.SendUnlock) return;
        Send(_cmd!, ZuoyaX51Protocol.Unlock());
        await Task.Delay(20, ct);
    }

    private async Task WriteLightingCoreAsync(ZuoyaProfile p, CancellationToken ct)
    {
        Send(_data!, ZuoyaX51Protocol.PalettePacket(p.Palette.Select(ZuoyaX51Protocol.ParseColor).ToList()));
        await Task.Delay(40, ct);

        var groups = EmptyGroups();
        for (int g = 0; g < ZuoyaX51Protocol.Groups; g++)
            foreach (var (keyId, hex) in p.KeyColors[g])
            {
                var k = ZuoyaX51Layout.Keys.FirstOrDefault(x => x.Id == keyId);
                if (k is not null && k.Led < ZuoyaX51Protocol.Leds) groups[g][k.Led] = ZuoyaX51Protocol.ParseColor(hex);
            }
        foreach (var pkt in ZuoyaX51Protocol.LedPackets(groups)) { Send(_data!, pkt); await Task.Delay(40, ct); }

        await WriteModeCoreAsync(p, p.Mode, ct);
    }

    private async Task WriteModeCoreAsync(ZuoyaProfile p, int mode, CancellationToken ct)
    {
        if (Store.SendUnlock) { Send(_cmd!, ZuoyaX51Protocol.Unlock()); await Task.Delay(20, ct); }
        var all = await QueryAsync(ZuoyaX51Protocol.ReadSettings(), 0x83, ct);
        var settings = all.AsSpan(0, ZuoyaX51Protocol.SettingsLength).ToArray();
        ZuoyaX51Protocol.ApplyProfile(settings, mode, p.Group,
            p.Effects.Take(14).Select(e => (e.Speed, e.Brightness, e.ColorIndex, e.Colorful, e.Reverse)).ToList());
        Send(_data!, ZuoyaX51Protocol.WriteSettings(settings));
        await Task.Delay(30, ct);
    }

    private async Task<byte[]> QueryAsync(byte[] cmd, byte expect, CancellationToken ct)
    {
        Send(_cmd!, cmd);
        await Task.Delay(10, ct);
        var buf = new byte[ZuoyaX51Protocol.DataLength];
        for (int i = 0; ; i++)
        {
            buf[0] = 0x06;
            try { _data!.GetFeature(buf); break; }
            catch when (i < 2) { await Task.Delay(100, ct); }
        }
        if (buf[1] != expect) throw new InvalidOperationException($"Unerwartete Antwort 0x{buf[1]:X2} (erwartet 0x{expect:X2}).");
        return buf[8..];
    }

    private static (byte R, byte G, byte B)[][] EmptyGroups()
    {
        var g = new (byte, byte, byte)[ZuoyaX51Protocol.Groups][];
        for (int i = 0; i < g.Length; i++) g[i] = new (byte, byte, byte)[ZuoyaX51Protocol.Leds];
        return g;
    }

    private static void Send(HidStream s, byte[] report)
    {
        for (int i = 0; ; i++)
        {
            try { s.SetFeature(report); return; }
            catch when (i < 2) { Thread.Sleep(100); }
        }
    }

    private void Fail(Exception ex)
    {
        Log?.Invoke(LogLevel.Error, $"Zuoya X51: {ex.Message}");
        IsConnected = false;
        StatusText = "Verbindung verloren: " + ex.Message;
        Close();
        StatusChanged?.Invoke();
    }

    private void Close()
    {
        _cmd?.Dispose(); _cmd = null;
        _data?.Dispose(); _data = null;
    }

    public ValueTask DisposeAsync()
    {
        Close();
        return ValueTask.CompletedTask;
    }
}
