// SPDX-License-Identifier: GPL-3.0-or-later
//
// Vendor-/Produkt-IDs und Interface-Auswahl 1:1 aus dem offiziellen, quelloffenen OpenRGB-Treiber
// übernommen:
//   Controllers/RedragonController/RedragonControllerDetect.cpp   (Adam Honse)
// (GPL-2.0-or-later, https://github.com/CalcProgrammer1/OpenRGB) — Übernahme zulässig, da AetherRGB
// seit dem Lizenzwechsel auf GPL-3.0-or-later steht (siehe CLAUDE.md/LICENSE).
using System.ComponentModel;
using System.Runtime.InteropServices;
using HidSharp;

namespace AetherRGB.Providers.Redragon;

/// <summary>Rohe HID-Transportschicht für Redragon-Mäuse — findet den USB-HID-Controller und
/// schreibt Feature-Reports. Kennt selbst keine Farblogik, nur Bytes.
///
/// Die Original-Implementierung spricht gezielt Interface 2 mit Usage-Page 0xFFA0 an (das
/// herstellerspezifische RGB-/Makro-Interface, getrennt vom Standard-Maus-Interface). HidSharp bietet
/// unter Windows keinen direkten Zugriff auf die USB-Interface-Nummer — stattdessen wird, wie bei den
/// anderen Mehr-Interface-Geräten in diesem Repo (siehe <c>WraithPrismHidTransport</c>), über die vom
/// Gerät gemeldete Feature-Report-Länge disambiguiert: Nur das richtige Interface meldet die vom
/// Originaltreiber erwartete <see cref="RedragonHidProtocol.ReportSize"/>.</summary>
public sealed class RedragonHidTransport : IDisposable
{
    public const int RedragonVendorId = 0x04D9;

    /// <summary>Produkt-IDs aller von OpenRGB unterstützten Redragon-Mausmodelle (Name → PID), zur
    /// Diagnose und als Standard-Suchmenge, wenn kein manueller Produkt-ID-Override gesetzt ist.</summary>
    public static readonly IReadOnlyDictionary<string, int> KnownProductIds = new Dictionary<string, int>
    {
        ["M711 Cobra"] = 0xFC30,
        ["M602 Griffin"] = 0xFC38,
        ["M715 Dagger"] = 0xFC39,
        ["M716 Inquisitor"] = 0xFC3A,
        ["M921 Azzinoth"] = 0xFC40,
        ["M908 Impact"] = 0xFC4D,
        ["M901-K-2 Perdition"] = 0xFC5E,
        ["M801 Sniper"] = 0xFC58,
        ["M808 Storm"] = 0xFC5F,
        ["M711-FPS-1 Cobra FPS"] = 0xFC62,
        ["M987 Reaping"] = 0xFC69,
        ["M810 Taipan"] = 0xFA7E,
    };

    private HidStream? _stream;
    public HidDevice? Device { get; private set; }

    /// <summary>0 = Standard-Vendor-ID 0x04D9 verwenden.</summary>
    public int VendorIdOverride { get; set; }

    /// <summary>0 = alle <see cref="KnownProductIds"/> durchprobieren statt einer festen Produkt-ID.</summary>
    public int ProductIdOverride { get; set; }

    public bool TryOpen(Action<string>? log = null)
    {
        int vendorId = VendorIdOverride > 0 ? VendorIdOverride : RedragonVendorId;
        var candidates = DeviceList.Local.GetHidDevices(vendorID: vendorId).ToList();
        if (ProductIdOverride > 0)
            candidates = candidates.Where(d => d.ProductID == ProductIdOverride).ToList();
        else
            candidates = candidates.Where(d => KnownProductIds.Values.Contains(d.ProductID)).ToList();

        if (candidates.Count == 0)
        {
            log?.Invoke($"Kein bekanntes Redragon-HID-Gerät unter Vendor-ID 0x{vendorId:X4} gefunden" +
                        (ProductIdOverride > 0 ? $" (Produkt-ID-Filter 0x{ProductIdOverride:X4})." : "."));
            return false;
        }

        // Das herstellerspezifische RGB-Interface (Original: Interface 2, Usage-Page 0xFFA0) meldet
        // als einziges der mehreren HID-Interfaces einer Maus genau RedragonHidProtocol.ReportSize
        // (16 Byte) als Feature-Report-Länge — die übrigen sind Standard-Maus-/Tastatur-Interfaces.
        var ordered = candidates.OrderByDescending(d => d.GetMaxFeatureReportLength() == RedragonHidProtocol.ReportSize ? 1 : 0);

        foreach (var device in ordered)
        {
            try
            {
                if (!device.TryOpen(out var stream)) continue;
                Device = device;
                _stream = stream;
                log?.Invoke($"Verbunden: VID=0x{device.VendorID:X4} PID=0x{device.ProductID:X4} " +
                            $"Produkt='{device.GetProductName()}' MaxFeatureReportLength={device.GetMaxFeatureReportLength()}");
                return true;
            }
            catch (Exception ex)
            {
                log?.Invoke($"Öffnen von VID=0x{device.VendorID:X4} PID=0x{device.ProductID:X4} fehlgeschlagen: {ex.Message}");
            }
        }

        return false;
    }

    /// <summary>Listet alle unter der Vendor-ID sichtbaren HID-Geräte roh auf — zum Abgleich, welches
    /// Interface tatsächlich das RGB-Interface ist (Diagnose auf echter Hardware).</summary>
    public static IReadOnlyList<string> DumpDiscoveredDevices(int vendorId = RedragonVendorId)
    {
        return DeviceList.Local.GetHidDevices(vendorID: vendorId)
            .Select(d => $"VID=0x{d.VendorID:X4} PID=0x{d.ProductID:X4} Product='{d.GetProductName()}' " +
                         $"Path={d.DevicePath} MaxFeature={d.GetMaxFeatureReportLength()} MaxOutput={d.GetMaxOutputReportLength()}")
            .ToList();
    }

    public bool WriteFeatureReport(byte[] report, Action<string>? log = null)
    {
        if (_stream is null) return false;
        try
        {
            _stream.SetFeature(report);
            return true;
        }
        catch (Exception ex)
        {
            int win32Error = ExtractWin32Error(ex);
            string decoded = DecodeWin32Error(win32Error);
            log?.Invoke($"SetFeature({report.Length} Byte) fehlgeschlagen: {ex.Message} [Win32-Fehler {win32Error}: {decoded}]");
            return false;
        }
    }

    /// <summary>Ermittelt den echten Win32-Fehlercode zu einer fehlgeschlagenen HidSharp-Operation.
    ///
    /// <see cref="Marshal.GetLastWin32Error"/> ist thread-lokal und wird vom nächsten P/Invoke-Aufruf
    /// überschrieben. Bis die Exception bei uns im catch-Block ankommt, sind bereits etliche weitere
    /// P/Invokes gelaufen (Exception-Konstruktion, Stacktrace-Aufbau, GC) — deshalb zuerst in
    /// <see cref="Exception.HResult"/> nachsehen: .NET bettet einen Win32-Fehlercode dort nach dem
    /// Standardschema <c>HRESULT_FROM_WIN32</c> ein, bevor weitere P/Invokes ihn überschreiben können.</summary>
    private static int ExtractWin32Error(Exception ex)
    {
        const int Facility_Win32 = unchecked((int)0x80070000);
        if ((ex.HResult & unchecked((int)0xFFFF0000)) == Facility_Win32)
            return ex.HResult & 0xFFFF;

        return Marshal.GetLastWin32Error();
    }

    private static string DecodeWin32Error(int code)
    {
        if (code == 0) return "kein Win32-Fehlercode gefunden — Ablehnung kam vermutlich aus einer reinen Prüfung vor dem Systemaufruf, nicht vom Gerät/Treiber";
        try { return new Win32Exception(code).Message; }
        catch { return "unbekannt"; }
    }

    public void Dispose()
    {
        _stream?.Dispose();
        _stream = null;
    }
}
