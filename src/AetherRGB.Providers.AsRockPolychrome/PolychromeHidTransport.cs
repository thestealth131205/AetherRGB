using HidSharp;

namespace AetherRGB.Providers.AsRockPolychrome;

/// <summary>Rohe HID-Transportschicht für den ASRock-Polychrome-USB-Controller — findet das Gerät
/// anhand der bekannten Vendor-/Produkt-ID-Tabelle (<see cref="PolychromeDevices"/>) und schreibt/liest
/// Output-Reports. Kennt selbst keine Farblogik, nur Bytes.
///
/// Der Original-Treiber liest nach jedem einzelnen geschriebenen Paket eine Antwort
/// (<c>hid_write(...); hid_read(...)</c>) — nachgebildet über <see cref="WriteThenRead"/>. Für die
/// reinen Farbpakete im Direct-Modus wird der Inhalt der Antwort nie ausgewertet, nur abgeholt, damit
/// der Controller intern nicht aus dem Takt kommt.</summary>
public sealed class PolychromeHidTransport : IDisposable
{
    private HidStream? _stream;
    public HidDevice? Device { get; private set; }

    /// <summary>Vom geöffneten Gerät gemeldete Output-Report-Länge. 0, solange kein Gerät offen ist.</summary>
    public int OutputReportLength { get; private set; }

    public bool TryOpen(Action<string>? log = null)
    {
        var allHidDevices = DeviceList.Local.GetHidDevices(vendorID: PolychromeDevices.AsRockVid).ToList();
        var candidates = allHidDevices.Where(d => PolychromeDevices.KnownProductIds.Contains(d.ProductID)).ToList();

        if (candidates.Count == 0)
        {
            log?.Invoke($"Kein USB-HID-Gerät unter der ASRock-Vendor-ID 0x{PolychromeDevices.AsRockVid:X4} " +
                        "mit bekannter Polychrome-Produkt-ID gefunden.");
            return false;
        }

        foreach (var device in candidates)
        {
            try
            {
                if (!device.TryOpen(out var stream)) continue;
                Device = device;
                _stream = stream;
                OutputReportLength = device.GetMaxOutputReportLength();
                _stream.ReadTimeout = 300;
                log?.Invoke($"ASRock Polychrome USB gefunden: VID=0x{device.VendorID:X4} PID=0x{device.ProductID:X4} " +
                            $"Produkt='{device.GetProductName()}' MaxOutputReportLength={OutputReportLength}");
                return true;
            }
            catch (Exception ex)
            {
                log?.Invoke($"Öffnen von VID=0x{device.VendorID:X4} PID=0x{device.ProductID:X4} fehlgeschlagen: {ex.Message}");
            }
        }

        return false;
    }

    /// <summary>Listet alle unter der ASRock-Vendor-ID sichtbaren HID-Geräte roh auf — zur Diagnose,
    /// falls die Suche kein Gerät findet.</summary>
    public static IReadOnlyList<string> DumpDiscoveredDevices()
    {
        return DeviceList.Local.GetHidDevices(vendorID: PolychromeDevices.AsRockVid)
            .Select(d => $"VID=0x{d.VendorID:X4} PID=0x{d.ProductID:X4} Product='{d.GetProductName()}' " +
                         $"Path={d.DevicePath} MaxOutput={d.GetMaxOutputReportLength()}")
            .ToList();
    }

    /// <summary>Schreibt ein Paket und liest anschließend die Antwort (mit kurzem Timeout) — wie der
    /// Original-Treiber es nach jedem einzelnen Paket tut. Der Rückgabewert ist nur bei
    /// Konfigurationsabfragen (Zonen-/LED-Tabellen) relevant; beim Senden von Farben wird er verworfen.
    /// Ein Timeout beim Lesen gilt nicht als Fehler — es zählt nur, ob das Schreiben geklappt hat.</summary>
    public byte[]? WriteThenRead(byte[] packet, Action<string>? log = null)
    {
        if (_stream is null) return null;
        try
        {
            _stream.Write(packet);
        }
        catch (Exception ex)
        {
            log?.Invoke($"Schreiben an den Polychrome-Controller fehlgeschlagen ({packet.Length} Byte, " +
                        $"Befehl 0x{(packet.Length > 1 ? packet[1] : 0):X2}): {ex.Message}");
            return null;
        }

        try
        {
            var response = new byte[Math.Max(OutputReportLength, 64)];
            int read = _stream.Read(response);

            // HidSharp liefert vorne immer das Report-ID-Byte mit (0x00, der Controller nutzt keine
            // Report-IDs). hidapi unter Windows — worauf die Offsets des OpenRGB-Treibers beruhen —
            // schneidet es ab. Ohne diesen Schnitt sitzen alle Konfigurationstabellen um ein Byte
            // verschoben: Auf dem B550 Phantom Gaming 4 wurde so nur "RGB1 mit 2 LEDs" erkannt
            // (das Echo des Tabellen-Index) statt RGB1, RGB2 und beider ARGB-Header.
            return read > 1 ? response[1..] : null;
        }
        catch (TimeoutException)
        {
            return null;
        }
        catch (Exception ex)
        {
            log?.Invoke($"Lesen der Antwort vom Polychrome-Controller fehlgeschlagen: {ex.Message}");
            return null;
        }
    }

    public void Dispose()
    {
        _stream?.Dispose();
        _stream = null;
    }
}
