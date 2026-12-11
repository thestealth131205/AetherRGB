using HidSharp;

namespace AetherRGB.Providers.AsusLegacyUsb;

/// <summary>ASUS ROG Strix Claw (Maus) — hat keine echte RGB-Zone, nur eine Logo-LED (nur
/// Helligkeit, keine Farbe) und eine Scrollrad-LED (nur an/aus). Byte-Layout 1:1 aus dem
/// offiziellen, quelloffenen OpenRGB-Treiber übernommen (Controllers/AsusLegacyUSBController/
/// AsusStrixClawController, Mola19, GPL-2.0-or-later).</summary>
public sealed class StrixClawDevice : IDisposable
{
    public const int VendorId = 0x195D;
    public const int ProductId = 0x1016;

    private HidStream? _stream;

    public bool TryOpen(Action<string>? log = null)
    {
        var device = DeviceList.Local.GetHidDevices(VendorId, ProductId).FirstOrDefault();
        if (device is null) return false;
        try
        {
            if (!device.TryOpen(out var stream)) return false;
            _stream = stream;
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"Strix Claw: Öffnen fehlgeschlagen: {ex.Message}");
            return false;
        }
    }

    /// <summary>An/Aus — das Gerät kennt keine Farbe für die Scrollrad-LED, nur ob sie leuchtet.</summary>
    public void SetScrollWheelLed(bool on)
    {
        if (_stream is null) return;
        var buf = new byte[9];
        buf[0] = 0x07; buf[1] = 0x07; buf[2] = 0x01; buf[3] = on ? (byte)1 : (byte)0;
        try { _stream.SetFeature(buf); } catch { /* bestmöglich, Gerät antwortet nicht immer sauber */ }
    }

    /// <summary>Nur Helligkeit (0-255), keine Farbe — die Logo-LED leuchtet immer weiß.</summary>
    public void SetLogoBrightness(byte brightness)
    {
        if (_stream is null) return;
        var buf = new byte[9];
        buf[0] = 0x07; buf[1] = 0x0A; buf[2] = 0x01; buf[3] = 0x00; buf[4] = brightness;
        try { _stream.SetFeature(buf); } catch { }
    }

    public void Dispose()
    {
        _stream?.Dispose();
        _stream = null;
    }
}
