// SPDX-License-Identifier: GPL-3.0-or-later
//
// Geräte-Erkennung (VID 0x1462 + PID-Liste) 1:1 aus
// Controllers/MSIMotherboardController/MSIMotherboardControllerDetect.cpp (OpenRGB, Adam Honse/
// CalcProgrammer1, GPL-2.0-or-later) übernommen — nur die Einträge, die dort OHNE das
// "ENABLE_UNTESTED_MYSTIC_LIGHT"-Compile-Flag aktiv sind (also die vom OpenRGB-Projekt als
// getestet markierten Boards).
using HidSharp;

namespace AetherRGB.Providers.MsiMotherboard;

/// <summary>Öffnet den internen MSI-Mystic-Light-HID-Controller und spricht ausschließlich die
/// 112-Byte-Feature-Report-Generation ("Gen 1") an. Hält den zuletzt vom Gerät gelesenen 112-Byte-
/// Puffer im Speicher und modifiziert beim Setzen einer Zone NUR deren eigene Bytes darin — das ist
/// das vom Original (<c>MSIMotherboard112Controller</c>) übernommene Read-Modify-Write-Muster:
/// ohne vorheriges Lesen würde jedes Schreiben alle anderen, nicht angefassten Zonen mit Nullen
/// überschreiben. Der komplette Lese-Ändern-Schreiben-Zyklus läuft unter <see cref="_syncRoot"/>,
/// damit zwei gleichzeitige <c>SetZoneColor</c>-Aufrufe sich nicht gegenseitig überschreiben.</summary>
public sealed class MsiMotherboard112Device : IDisposable
{
    public const int VendorId = 0x1462;

    /// <summary>Von OpenRGB per <c>REGISTER_HID_DETECTOR_PU</c> ohne "untested"-Flag registrierte
    /// Produkt-IDs. Die MSI_USB_VID_COMMON-Sammel-ID (0x0DB0) ist hier bewusst NICHT enthalten, weil
    /// sie im Original zusätzlich über die HID-Usage-Page unterschieden wird (0x0001 vs. 0xFF00) —
    /// das lässt sich über HidSharps Geräteliste nicht zuverlässig nachbilden, ohne den rohen Report-
    /// Deskriptor zu parsen; lieber eine bekannte, verifizierte PID-Liste als eine geratene Erkennung.</summary>
    public static readonly int[] ProductIds =
    {
        0x1720, 0x7B12, 0x7B16, 0x7B17, 0x7B18, 0x7B50, 0x7B85, 0x7B92, 0x7B93, 0x7C02,
        0x7C34, 0x7C35, 0x7C36, 0x7C37, 0x7C56, 0x7C59, 0x7C60, 0x7C67, 0x7C71, 0x7C73,
        0x7C75, 0x7C76, 0x7C77, 0x7C79, 0x7C80, 0x7C81, 0x7C82, 0x7C83, 0x7C84, 0x7C86,
        0x7C87, 0x7C90, 0x7C91, 0x7C92, 0x7C94, 0x7C95, 0x7C98, 0x7D03, 0x7D04, 0x7D06,
        0x7D07, 0x7D08, 0x7D09, 0x7D13, 0x7D14, 0x7D15, 0x7D17, 0x7D18, 0x7D19, 0x7D20,
        0x7D25, 0x7D27, 0x7D28, 0x7D29, 0x7D30, 0x7D31, 0x7D32, 0x7D33, 0x7D36, 0x7D37,
        0x7D38, 0x7D40, 0x7D41, 0x7D42, 0x7D43, 0x7D46, 0x7D50, 0x7D51, 0x7D52, 0x7D53,
        0x7D54, 0x7D59, 0x7D67, 0x7D69, 0x7D70, 0x7D73, 0x7D74, 0x7D75, 0x7D76, 0x7D77,
        0x7D78, 0x7D86, 0x7D88, 0x7D89, 0x7D90, 0x7D91, 0x7D93, 0x7D96, 0x7D97, 0x7D98,
        0x7D99, 0x7E01, 0x7E03, 0x7E06, 0x7E07, 0x7E09, 0x7E10, 0x7E20, 0x7E30, 0x7E32,
        0x7E34, 0x7E59, 0x7E66, 0x7E70, 0x7E76, 0x7E80, 0x7E81, 0x7E86, 0xB926
    };

    private readonly object _syncRoot = new();
    private HidStream? _stream;
    private byte[]? _buffer;

    public bool IsOpen => _stream is not null;
    public string? ProductName { get; private set; }

    /// <summary>Öffnet das erste gefundene MSI-HID-Gerät aus <see cref="ProductIds"/>, dessen
    /// Feature-Report 0x52 genau 112 Byte lang ist. Boards mit 162-/185-/761-Byte-Paketen (neuere
    /// Mystic-Light-Generationen) lehnt das bewusst ab, statt mit falscher Paketlänge zu schreiben —
    /// siehe Klassenkommentar und CLAUDE.md-Auftrag ("nur die kleinste Generation zuerst").</summary>
    public bool TryOpen(Action<string>? log = null)
    {
        foreach (var pid in ProductIds)
        {
            foreach (var device in DeviceList.Local.GetHidDevices(VendorId, pid))
            {
                try
                {
                    if (!device.TryOpen(out var stream)) continue;

                    var probe = new byte[MsiMotherboard112Protocol.PacketLength];
                    probe[0] = MsiMotherboard112Protocol.ReportId;
                    try
                    {
                        stream.GetFeature(probe);
                    }
                    catch (Exception ex)
                    {
                        // Wirft typischerweise, wenn der Feature-Report des Geräts eine andere feste
                        // Länge hat (z. B. 162/185/761 Byte bei neueren Boards) — kein Fehler, nur
                        // "diese Generation ist hier nicht implementiert".
                        log?.Invoke($"MSI Mainboard: Gerät {device.DevicePath} antwortet nicht mit 112-Byte-Report (vermutlich neuere Mystic-Light-Generation, hier nicht unterstützt): {ex.Message}");
                        stream.Dispose();
                        continue;
                    }

                    _stream = stream;
                    _buffer = probe;
                    ProductName = device.GetProductName();
                    log?.Invoke($"MSI Mainboard: 112-Byte-Mystic-Light-Controller verbunden (VID=0x{device.VendorID:X4} PID=0x{device.ProductID:X4}, Produkt='{ProductName}').");
                    return true;
                }
                catch (Exception ex)
                {
                    log?.Invoke($"MSI Mainboard: Öffnen von {device.DevicePath} fehlgeschlagen: {ex.Message}");
                }
            }
        }
        return false;
    }

    /// <summary>Read-Modify-Write für eine einzelne Zone: nutzt den beim letzten Lesen/Schreiben im
    /// Speicher gehaltenen 112-Byte-Puffer (der initial per <see cref="TryOpen"/> frisch vom Gerät
    /// gelesen wurde), ändert nur die Bytes dieser Zone und schreibt den GESAMTEN Puffer zurück —
    /// alle anderen Zonen bleiben dabei exakt so erhalten, wie sie zuletzt vom Gerät bzw. von einem
    /// vorherigen Aufruf gesetzt wurden. Durch den Lock ist das auch bei gleichzeitigen Aufrufen für
    /// verschiedene Zonen sicher (kein Lost-Update zwischen zwei Lese-Ändern-Schreiben-Zyklen).</summary>
    public bool SetZoneColor(MsiZone112 zone, byte r, byte g, byte b)
    {
        lock (_syncRoot)
        {
            if (_stream is null || _buffer is null) return false;

            MsiMotherboard112Protocol.SetZoneStaticColor(_buffer, zone, r, g, b);
            return SendLocked();
        }
    }

    /// <summary>Wie <see cref="SetZoneColor"/>, aber für die "Onboard LEDs"-Sammelzone mit bis zu 7
    /// einzeln ansteuerbaren Teilzonen — setzt alle übergebenen Teilzonen im selben Lese-Ändern-
    /// Schreiben-Zyklus und schickt erst danach EINEN Feature-Report (statt sieben), analog zum
    /// Original, das den Puffer ebenfalls erst komplett aufbaut und dann in einem Report sendet.</summary>
    public bool SetOnBoardLedColors(IReadOnlyList<(byte R, byte G, byte B)> colors)
    {
        lock (_syncRoot)
        {
            if (_stream is null || _buffer is null) return false;

            int count = Math.Min(colors.Count, MsiMotherboard112Protocol.OnBoardLeds.Length);
            for (int i = 0; i < count; i++)
            {
                var c = colors[i];
                MsiMotherboard112Protocol.SetZoneStaticColor(_buffer, MsiMotherboard112Protocol.OnBoardLeds[i], c.R, c.G, c.B);
            }
            return SendLocked();
        }
    }

    /// <summary>Schreibt den aktuellen Puffer zurück ans Gerät. Muss unter <see cref="_syncRoot"/>
    /// aufgerufen werden — kein öffentlicher Einstiegspunkt ohne Lock, damit kein Aufrufer versehentlich
    /// am Read-Modify-Write-Zyklus vorbei direkt schreibt.</summary>
    private bool SendLocked()
    {
        try
        {
            // save_data (letztes Byte) bleibt 0 — AetherRGB sendet pro Frame, ein Flash-Schreiben bei
            // jedem Frame wäre unnötiger Flash-Verschleiß und ist für Live-Effekte auch nicht nötig.
            _buffer![^1] = 0x00;
            _stream!.SetFeature(_buffer);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        lock (_syncRoot)
        {
            _stream?.Dispose();
            _stream = null;
            _buffer = null;
        }
    }
}
