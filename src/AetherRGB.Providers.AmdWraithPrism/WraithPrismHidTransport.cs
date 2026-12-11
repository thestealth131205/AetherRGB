using HidSharp;

namespace AetherRGB.Providers.AmdWraithPrism;

/// <summary>Rohe HID-Transportschicht für den AMD Wraith Prism (Cooler-Master-Kühler mit 65-Byte-
/// Reports auf einem herstellerspezifischen Interface, Usage-Page 0xFF00). Kennt selbst keine
/// Farblogik, nur Bytes.</summary>
public sealed class WraithPrismHidTransport : IDisposable
{
    public const int WraithPrismVendorId = 0x2516;
    public const int WraithPrismProductId = 0x0051;

    private HidStream? _stream;
    public HidDevice? Device { get; private set; }

    public bool TryOpen(Action<string>? log = null)
    {
        var candidates = DeviceList.Local.GetHidDevices(WraithPrismVendorId, WraithPrismProductId).ToList();
        if (candidates.Count == 0)
        {
            log?.Invoke($"Kein USB-HID-Gerät mit VID=0x{WraithPrismVendorId:X4} PID=0x{WraithPrismProductId:X4} gefunden.");
            return false;
        }

        // Der Wraith Prism meldet mehrere HID-Interfaces; das RGB-Interface erwartet laut Originaltreiber
        // 65-Byte-Output-Reports (inkl. führendem Report-ID-Byte 0x00) — das Interface mit genau dieser
        // Report-Länge ist das richtige, die übrigen sind Tastatur-/Systemsteuerungs-Interfaces.
        foreach (var device in candidates.OrderByDescending(d => d.GetMaxOutputReportLength() == 65 ? 1 : 0))
        {
            try
            {
                if (!device.TryOpen(out var stream)) continue;
                Device = device;
                _stream = stream;
                log?.Invoke($"Verbunden: VID=0x{device.VendorID:X4} PID=0x{device.ProductID:X4} " +
                            $"Produkt='{device.GetProductName()}' MaxOutputReportLength={device.GetMaxOutputReportLength()}");
                return true;
            }
            catch (Exception ex)
            {
                log?.Invoke($"Öffnen von Pfad {device.DevicePath} fehlgeschlagen: {ex.Message}");
            }
        }

        return false;
    }

    /// <summary>Schreibt einen 65-Byte-Report und liest die 64-Byte-Antwort — der Originaltreiber
    /// erwartet nach jedem Write immer einen Read, auch wenn die Antwort selbst ignoriert wird.</summary>
    public bool WriteAndRead(byte[] report65, Action<string>? log = null)
    {
        if (_stream is null) return false;
        try
        {
            _stream.Write(report65);
            var response = new byte[64];
            _stream.Read(response);
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"Schreiben/Lesen fehlgeschlagen: {ex.Message}");
            return false;
        }
    }

    public void Dispose()
    {
        _stream?.Dispose();
        _stream = null;
    }
}
