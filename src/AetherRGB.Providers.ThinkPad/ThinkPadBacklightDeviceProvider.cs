// SPDX-License-Identifier: GPL-3.0-or-later
using AetherRGB.Core.Devices;
using AetherRGB.Core.Diagnostics;

namespace AetherRGB.Providers.ThinkPad;

/// <summary>Tastaturbeleuchtung eines ThinkPads als Gerät mit einer LED. Sie ist einfarbig mit wenigen Stufen:
/// Aus der Effektfarbe zählt nur die Helligkeit (hellster Farbkanal). Geschrieben wird nur bei einem
/// Stufenwechsel und höchstens alle <see cref="MinWriteInterval"/>, weil jeder Befehl an den Embedded
/// Controller geht. Beim Freigeben wird die vorherige Stufe wiederhergestellt.</summary>
public sealed class ThinkPadBacklightDeviceProvider : IDeviceProvider, IProviderLog
{
    private static readonly TimeSpan MinWriteInterval = TimeSpan.FromMilliseconds(150);
    /// <summary>So oft wird bei unveränderter Zielstufe nachgesehen, ob die Hardware noch dort steht
    /// (Fn+Leertaste, Standby).</summary>
    private static readonly TimeSpan VerifyInterval = TimeSpan.FromSeconds(2);
    /// <summary>Abstand um die Stufengrenzen, damit Effekte an der Grenze nicht flackern.</summary>
    private const int Hysteresis = 8;

    private readonly object _sync = new();
    private IbmPmDriver? _driver;
    private Timer? _retry;
    private int _maxLevel;
    private int _target;
    private int _current;
    private int? _restoreLevel;
    private DateTime _lastWrite;
    private DateTime _lastVerify;
    private bool _failed;

    public event Action<LogLevel, string>? Log;

    public string ProviderId => "thinkpad";

    public bool IsConnected { get; private set; }

    public Task ConnectAsync(CancellationToken ct = default)
    {
        lock (_sync)
        {
            try
            {
                _driver ??= IbmPmDriver.TryOpen();
                if (_driver is null)
                {
                    Log?.Invoke(LogLevel.Debug, @"Treiber \\.\IBMPmDrv nicht vorhanden (kein ThinkPad oder Lenovo-Energieverwaltung fehlt).");
                    return Task.CompletedTask;
                }
                IsConnected = _driver.TryRead(out _current, out _maxLevel);
                _target = _current;
                _failed = false;
                Log?.Invoke(LogLevel.Debug, IsConnected
                    ? $"Tastaturbeleuchtung gefunden: Stufe {_current} von {_maxLevel}."
                    : "Treiber vorhanden, meldet aber keine Tastaturbeleuchtung.");
            }
            catch (Exception ex)
            {
                IsConnected = false;
                Log?.Invoke(LogLevel.Warning, ExceptionText.Describe(ex));
            }
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<RgbDevice>> GetDevicesAsync(CancellationToken ct = default)
    {
        if (!IsConnected)
            return Task.FromResult<IReadOnlyList<RgbDevice>>(Array.Empty<RgbDevice>());
        var device = new RgbDevice
        {
            Id = "thinkpad:keyboard",
            Name = "ThinkPad-Tastaturbeleuchtung",
            Vendor = DeviceVendor.Generic,
            Zones = new[] { new LedZone { Index = 0, Name = "Tastatur", LedCount = 1 } },
            IsOnline = true,
        };
        return Task.FromResult<IReadOnlyList<RgbDevice>>(new[] { device });
    }

    public Task SetZoneColorAsync(string deviceId, int zoneIndex, RgbColor color, CancellationToken ct = default)
    {
        lock (_sync)
        {
            _target = LevelFor(Math.Max(color.R, Math.Max(color.G, color.B)));
            Apply();
        }
        return Task.CompletedTask;
    }

    public Task SetZoneColorsAsync(string deviceId, int zoneIndex, IReadOnlyList<RgbColor> colors, CancellationToken ct = default) =>
        colors.Count > 0 ? SetZoneColorAsync(deviceId, zoneIndex, colors[0], ct) : Task.CompletedTask;

    /// <summary>Teilt 0–255 in gleich große Bereiche, einen je Stufe (bei 2 Stufen: aus, schwach, hell).</summary>
    private int LevelFor(int brightness)
    {
        int steps = _maxLevel + 1;
        int low = _target * 256 / steps - Hysteresis;
        int high = (_target + 1) * 256 / steps + Hysteresis;
        if (brightness >= low && brightness < high && brightness > 0) return _target;
        return Math.Clamp(brightness * steps / 256, 0, _maxLevel);
    }

    private void Apply()
    {
        if (_driver is null || !IsConnected || _failed) return;
        var now = DateTime.UtcNow;
        try
        {
            if (_target == _current)
            {
                if (_restoreLevel is null || now - _lastVerify < VerifyInterval) return;
                _lastVerify = now;
                if (!_driver.TryRead(out _current, out _) || _target == _current) return;
            }

            var wait = _lastWrite + MinWriteInterval - now;
            if (wait > TimeSpan.Zero)
            {
                // Eine einmalig gesetzte Farbe darf nicht verloren gehen: nach Ablauf der Sperrzeit nachholen
                _retry ??= new Timer(_ => { lock (_sync) Apply(); });
                _retry.Change(wait + TimeSpan.FromMilliseconds(5), Timeout.InfiniteTimeSpan);
                return;
            }

            _restoreLevel ??= _current;
            _driver.Write(_target);
            _current = _target;
            _lastWrite = _lastVerify = now;
        }
        catch (Exception ex)
        {
            // Nur einmal melden, sonst läuft das Log bei jedem Effekt-Takt voll; „Geräte suchen“ versucht es neu
            _failed = true;
            IsConnected = false;
            Log?.Invoke(LogLevel.Error, ExceptionText.Describe(ex));
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            _retry?.Dispose();
            _retry = null;
            if (_driver is not null && _restoreLevel is { } level)
            {
                try { _driver.Write(level); }
                catch (Exception ex) { Log?.Invoke(LogLevel.Debug, "Wiederherstellen: " + ExceptionText.Describe(ex)); }
            }
            _driver?.Dispose();
            _driver = null;
            _restoreLevel = null;
            IsConnected = false;
        }
        return ValueTask.CompletedTask;
    }
}
