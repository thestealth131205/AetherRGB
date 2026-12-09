using HidSharp;

namespace AetherRGB.Providers.Nollie;

/// <summary>Rohe HID-Transportschicht für Nollie-ARGB-Hubs — findet das passende USB-HID-Gerät
/// anhand der bekannten Vendor-/Produkt-ID-Tabelle (<see cref="NollieDevices.All"/>) und schreibt
/// Output-Reports. Kennt selbst keine Farblogik, nur Bytes.</summary>
public sealed class NollieHidTransport : IDisposable
{
    private HidStream? _stream;
    public HidDevice? Device { get; private set; }
    public NollieDeviceSpec? Spec { get; private set; }

    public bool TryOpen(Action<string>? log = null)
    {
        var allHidDevices = DeviceList.Local.GetHidDevices().ToList();

        foreach (var spec in NollieDevices.All)
        {
            var candidates = allHidDevices.Where(d => d.VendorID == spec.Vid && d.ProductID == spec.Pid).ToList();
            if (candidates.Count == 0) continue;

            // OS2.1-Verbundgeräte melden die RGB-Steuerung nur auf einem bestimmten HID-Interface
            // (eingebettet im Windows-Gerätepfad als "&MI_xx") — andere Interfaces desselben Geräts
            // sind z. B. nur für Tastendruck-/Status-Daten da und nehmen keine Farben an.
            if (spec.RequiredInterfaceNumber is int wantedInterface)
            {
                var filtered = candidates.Where(d => ParseInterfaceNumber(d.DevicePath) == wantedInterface).ToList();
                if (filtered.Count > 0) candidates = filtered;
            }

            foreach (var device in candidates)
            {
                try
                {
                    if (!device.TryOpen(out var stream)) continue;
                    Device = device;
                    Spec = spec;
                    _stream = stream;
                    log?.Invoke($"Nollie-ARGB-Hub gefunden: {spec.DisplayName} (VID=0x{spec.Vid:X4} PID=0x{spec.Pid:X4}, " +
                                $"{spec.Channels} Kanäle à {spec.DefaultLedsPerChannel} LEDs) — Pfad={device.DevicePath}");
                    return true;
                }
                catch (Exception ex)
                {
                    log?.Invoke($"Öffnen von VID=0x{device.VendorID:X4} PID=0x{device.ProductID:X4} fehlgeschlagen: {ex.Message}");
                }
            }
        }

        return false;
    }

    /// <summary>Liest die Interface-Nummer aus dem Windows-Gerätepfad (z. B. "...&MI_02&...") —
    /// dasselbe Feld, das hidapi unter Windows als <c>interface_number</c> liefert.</summary>
    private static int? ParseInterfaceNumber(string? devicePath)
    {
        if (string.IsNullOrEmpty(devicePath)) return null;
        int idx = devicePath.IndexOf("mi_", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        var digits = new string(devicePath.Skip(idx + 3).TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var n) ? n : null;
    }

    /// <summary>Listet alle bekannten Nollie-Vendor-IDs roh auf — zur Diagnose, falls die Suche
    /// kein Gerät findet (z. B. um zu prüfen, ob Windows den Hub überhaupt als HID-Gerät sieht).</summary>
    public static IReadOnlyList<string> DumpDiscoveredDevices()
    {
        var vendorIds = NollieDevices.All.Select(s => s.Vid).Distinct().ToList();
        return DeviceList.Local.GetHidDevices()
            .Where(d => vendorIds.Contains(d.VendorID))
            .Select(d => $"VID=0x{d.VendorID:X4} PID=0x{d.ProductID:X4} Product='{d.GetProductName()}' " +
                         $"Path={d.DevicePath} MaxOutput={d.GetMaxOutputReportLength()}")
            .ToList();
    }

    public bool WriteOutputReport(byte[] report, Action<string>? log = null)
    {
        if (_stream is null) return false;
        try
        {
            _stream.Write(report);
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"Schreiben an den Nollie-Hub fehlgeschlagen ({report.Length} Byte): {ex.Message}");
            return false;
        }
    }

    public void Dispose()
    {
        _stream?.Dispose();
        _stream = null;
    }
}
