// SPDX-License-Identifier: GPL-3.0-or-later
//
// Ablauf (Einstellungen lesen und merken → Per-LED-Modus einschalten → Farbpakete 0x53 → beim Beenden
// die gemerkten Einstellungen zweimal zurückschreiben, save_data = 0) nach OpenRGB
// Controllers/MSIMotherboardController/MSIMotherboard185Controller/MSIMotherboard185Controller.cpp
// (GPL-2.0-or-later, https://gitlab.com/CalcProgrammer1/OpenRGB). Die Einschaltnachricht selbst
// weicht ab, siehe MsiMotherboard185Protocol.
using System.Diagnostics;
using HidSharp;

namespace AetherRGB.Providers.MsiMotherboard;

/// <summary>Per-LED-Direktsteuerung für MSI-Boards der 185-Byte-Generation. Aktuell nur für das am
/// Zielrechner verifizierte MPG B550 GAMING PLUS (PID 0x7C56: 6 Onboard-/PCH-LEDs, 1× JRGB,
/// 2× JRAINBOW). Andere 185-Byte-Boards haben abweichende LED-Zahlen und werden bewusst nicht
/// geöffnet, solange sie nicht getestet sind.</summary>
public sealed class MsiMotherboard185Device : IDisposable
{
    public const int VendorId = 0x1462;

    /// <summary>Verifizierte Boards: PID → (Onboard-LEDs, JRGB-Header).</summary>
    private static readonly Dictionary<int, (int Onboard, int Jrgb, string Name)> Boards = new()
    {
        [0x7C56] = (6, 1, "MPG B550 GAMING PLUS"),
    };

    private readonly object _gate = new();
    private readonly AutoResetEvent _wake = new(false);
    private HidStream? _stream;
    private byte[]? _original;
    private byte[]? _enable;
    private Thread? _worker;
    private volatile bool _stop;

    // Aktuelle Farben je Bereich (RGB-Tripel), unter _gate geschrieben
    private byte[] _onboard = Array.Empty<byte>();
    private byte[] _jrgb = Array.Empty<byte>();
    private byte[] _jr1 = Array.Empty<byte>();
    private byte[] _jr2 = Array.Empty<byte>();
    private bool _dirty;

    public string? BoardName { get; private set; }
    public int OnboardLeds { get; private set; }
    public int JrgbLeds { get; private set; }
    public int JRainbow1Leds { get; private set; }
    public int JRainbow2Leds { get; private set; }
    public bool SinglePacket { get; private set; }

    /// <summary>Höchstens so viele Bilder pro Sekunde.</summary>
    public int MaxFps { get; set; } = 30;

    /// <summary>Wird von außen gesetzt, um Fehler/Hinweise zu protokollieren.</summary>
    public Action<string>? Diag { get; set; }

    /// <summary>Öffnet das Board. <paramref name="jr1Override"/>/<paramref name="jr2Override"/> &gt; 0
    /// ersetzen die im Board hinterlegte LED-Anzahl der JRAINBOW-Header.</summary>
    public bool TryOpen(int jr1Override = 0, int jr2Override = 0)
    {
        foreach (var (pid, board) in Boards)
        {
            foreach (var device in DeviceList.Local.GetHidDevices(VendorId, pid))
            {
                int featLen;
                try { featLen = device.GetMaxFeatureReportLength(); }
                catch { continue; }
                if (featLen < MsiMotherboard185Protocol.ReportLength) continue;

                if (!device.TryOpen(out var stream)) { Diag?.Invoke($"{device.DevicePath}: Öffnen fehlgeschlagen"); continue; }
                try
                {
                    var settings = new byte[featLen];
                    settings[0] = MsiMotherboard185Protocol.SettingsReportId;
                    stream.GetFeature(settings);

                    int jr1 = jr1Override > 0 ? jr1Override : MsiMotherboard185Protocol.StoredLedCount(settings, MsiMotherboard185Protocol.OffJRainbow1);
                    int jr2 = jr2Override > 0 ? jr2Override : MsiMotherboard185Protocol.StoredLedCount(settings, MsiMotherboard185Protocol.OffJRainbow2);
                    jr1 = Math.Clamp(jr1 == 0 ? 1 : jr1, 1, MsiMotherboard185Protocol.JRainbow1Max);
                    jr2 = Math.Clamp(jr2 == 0 ? 1 : jr2, 1, MsiMotherboard185Protocol.JRainbow2Max);

                    var original = new byte[MsiMotherboard185Protocol.ReportLength];
                    Array.Copy(settings, original, MsiMotherboard185Protocol.SettingsLength);
                    original[MsiMotherboard185Protocol.OffSave] = 0;

                    lock (_gate)
                    {
                        _stream = stream;
                        _original = original;
                        BoardName = board.Name;
                        OnboardLeds = board.Onboard;
                        JrgbLeds = board.Jrgb;
                        JRainbow1Leds = jr1;
                        JRainbow2Leds = jr2;
                        SinglePacket = MsiMotherboard185Protocol.FitsSinglePacket(board.Onboard, board.Jrgb, jr1, jr2);
                        _enable = MsiMotherboard185Protocol.BuildEnable(SinglePacket, jr1, jr2);
                        _onboard = new byte[board.Onboard * 3];
                        _jrgb = new byte[board.Jrgb * 3];
                        _jr1 = new byte[jr1 * 3];
                        _jr2 = new byte[jr2 * 3];
                    }
                    Diag?.Invoke($"{board.Name} (PID 0x{pid:X4}) geöffnet: JRAINBOW1 {jr1} LEDs, JRAINBOW2 {jr2} LEDs, {(SinglePacket ? "ein Paket" : "getrennte Pakete")}.");

                    _stop = false;
                    _worker = new Thread(SendLoop) { IsBackground = true, Name = "MSI185 send" };
                    _worker.Start();
                    return true;
                }
                catch (Exception ex)
                {
                    Diag?.Invoke($"{device.DevicePath}: Einstellungen lesen fehlgeschlagen: {ex.Message}");
                    stream.Dispose();
                }
            }
        }
        return false;
    }

    public bool IsOpen => _stream is not null;

    public enum Area { Onboard, Jrgb, JRainbow1, JRainbow2 }

    public void SetColors(Area area, IReadOnlyList<(byte R, byte G, byte B)> colors)
    {
        lock (_gate)
        {
            var target = area switch
            {
                Area.Onboard => _onboard,
                Area.Jrgb => _jrgb,
                Area.JRainbow1 => _jr1,
                _ => _jr2,
            };
            int n = target.Length / 3;
            if (n == 0 || colors.Count == 0) return;
            for (int i = 0; i < n; i++)
            {
                // Weniger Farben als LEDs: letzte Farbe wiederholen (eine Farbe = ganze Zone)
                var c = colors[Math.Min(i, colors.Count - 1)];
                target[i * 3] = c.R; target[i * 3 + 1] = c.G; target[i * 3 + 2] = c.B;
            }
            _dirty = true;
        }
        _wake.Set();
    }

    private void SendLoop()
    {
        var refresh = Stopwatch.StartNew();
        bool enabled = false;
        long lastFrame = 0;
        var clock = Stopwatch.StartNew();
        int failures = 0;

        while (!_stop)
        {
            _wake.WaitOne(500);
            if (_stop) break;

            int minGap = 1000 / Math.Clamp(MaxFps, 1, 60);
            long wait = minGap - (clock.ElapsedMilliseconds - lastFrame);
            if (wait > 0) Thread.Sleep((int)wait);
            if (_stop) break;

            byte[][] packets;
            bool resendEnable = !enabled || refresh.ElapsedMilliseconds > 2000;
            lock (_gate)
            {
                if (!_dirty && !resendEnable) continue;
                _dirty = false;
                packets = BuildFramesLocked();
            }

            try
            {
                var s = _stream;
                if (s is null) break;
                if (resendEnable)
                {
                    // Erneut senden, falls MSI Center oder ein Neustart des Controllers den Modus zurückgesetzt hat
                    s.SetFeature(_enable!);
                    enabled = true;
                    refresh.Restart();
                }
                foreach (var p in packets)
                {
                    s.SetFeature(p);
                    if (!SinglePacket) Thread.Sleep(10);
                }
                lastFrame = clock.ElapsedMilliseconds;
                failures = 0;
            }
            catch (Exception ex)
            {
                enabled = false;
                if (++failures == 1 || failures % 50 == 0)
                    Diag?.Invoke($"Senden fehlgeschlagen ({failures}×): {ex.Message}");
                Thread.Sleep(Math.Min(2000, 100 * failures));
            }
        }
    }

    private byte[][] BuildFramesLocked()
    {
        if (SinglePacket)
        {
            var rgb = new byte[_onboard.Length + _jrgb.Length + _jr1.Length + _jr2.Length];
            int o = 0;
            foreach (var part in new[] { _onboard, _jrgb, _jr1, _jr2 }) { part.CopyTo(rgb, o); o += part.Length; }
            return new[] { MsiMotherboard185Protocol.BuildPerLed(0x06, 0x00, rgb) };
        }
        var onboardAndJrgb = new byte[_onboard.Length + _jrgb.Length];
        _onboard.CopyTo(onboardAndJrgb, 0);
        _jrgb.CopyTo(onboardAndJrgb, _onboard.Length);
        return new[]
        {
            MsiMotherboard185Protocol.BuildPerLed(0x04, 0x00, _jr1),
            MsiMotherboard185Protocol.BuildPerLed(0x04, 0x01, _jr2),
            MsiMotherboard185Protocol.BuildPerLed(0x06, 0x00, onboardAndJrgb),
        };
    }

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        bool exited = _worker is null || _worker.Join(2000);
        lock (_gate)
        {
            if (_stream is not null && _original is not null)
            {
                // Gespeicherten Zustand wiederherstellen (wie OpenRGB zweimal, nie ins Flash)
                try { _stream.SetFeature(_original); Thread.Sleep(20); _stream.SetFeature(_original); }
                catch (Exception ex) { Diag?.Invoke($"Wiederherstellen fehlgeschlagen: {ex.Message}"); }
            }
            _stream?.Dispose();
            _stream = null;
        }
        if (exited) _wake.Dispose();
    }
}
