using HidSharp;

namespace AetherRGB.Providers.MsiMonitor;

/// <summary>Rohe HID-Transportschicht für MSI-Gaming-Monitore (RGB-Beleuchtung auf der Rückseite) —
/// findet das Gerät über VID/PID und reicht Feature-Reports (Farbdaten) sowie kurze Output-/Input-
/// Reports (Versionsabfrage) durch. Kennt selbst keine Farblogik, nur Bytes.</summary>
public sealed class MsiMonitorHidTransport : IDisposable
{
    public const int MsiVendorId = 0x1462;
    public const int MsiProductId = 0x3FA4;

    private HidStream? _stream;
    public HidDevice? Device { get; private set; }

    public bool TryOpen(Action<string>? log = null)
    {
        var candidates = DeviceList.Local.GetHidDevices(MsiVendorId, MsiProductId).ToList();
        if (candidates.Count == 0)
        {
            log?.Invoke($"Kein USB-HID-Gerät mit VID=0x{MsiVendorId:X4} PID=0x{MsiProductId:X4} gefunden.");
            return false;
        }

        foreach (var device in candidates)
        {
            try
            {
                if (!device.TryOpen(out var stream)) continue;
                Device = device;
                _stream = stream;
                log?.Invoke($"Verbunden: VID=0x{device.VendorID:X4} PID=0x{device.ProductID:X4} Produkt='{device.GetProductName()}'");
                return true;
            }
            catch (Exception ex)
            {
                log?.Invoke($"Öffnen von Pfad {device.DevicePath} fehlgeschlagen: {ex.Message}");
            }
        }
        return false;
    }

    /// <summary>Feature-Report senden (Farbdaten) — der Originaltreiber lässt dem Gerät danach
    /// bewusst 5ms Zeit, weil das MCU den Report für etliche ms hält, bevor es wieder antwortet.</summary>
    public bool SendFeatureReport(byte[] report, Action<string>? log = null)
    {
        if (_stream is null) return false;
        try
        {
            _stream.SetFeature(report);
            Thread.Sleep(5);
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"SetFeature ({report.Length} Byte) fehlgeschlagen: {ex.Message}");
            return false;
        }
    }

    /// <summary>Fragt die Layout-Version ab (Byte 3 der Antwort, 0 = unbekannt/keine Antwort) — damit
    /// lässt sich entscheiden, ob das Gerät das neue 0x72- oder das ältere 0x71-Puffer-Layout spricht.</summary>
    public byte QueryLayoutVersion(Action<string>? log = null)
    {
        if (_stream is null) return 0;
        try
        {
            var request = new byte[64];
            request[0] = 0x01;
            request[1] = 0xB0;
            _stream.Write(request);

            var reply = new byte[64];
            _stream.Read(reply);
            if (reply[1] != 0x5A) return 0;
            return reply[3];
        }
        catch (Exception ex)
        {
            log?.Invoke($"Versionsabfrage fehlgeschlagen: {ex.Message}");
            return 0;
        }
    }

    public void Dispose()
    {
        _stream?.Dispose();
        _stream = null;
    }
}
