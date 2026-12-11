using HidSharp;

namespace AetherRGB.Providers.AsusAuraCore;

/// <summary>Findet und spricht ein ASUS-Aura-Core-Gerät an (Tastatur oder GA15DH-Notebook-LED-
/// Leiste) — welcher Typ es ist, verrät nur das Gerät selbst über die Antwort auf eine Feature-
/// Report-Abfrage, nicht die Produkt-ID. Erkennung/Handshake 1:1 aus dem offiziellen, quelloffenen
/// OpenRGB-Treiber übernommen (siehe <see cref="AuraCoreProtocol"/>).</summary>
public sealed class AuraCoreDevice : IDisposable
{
    public const int VendorId = 0x0B05;
    public static readonly int[] KnownProductIds = { 0x1854, 0x1866, 0x1869 };

    private HidStream? _stream;
    public AuraCoreProtocol.DeviceDescriptor? Descriptor { get; private set; }
    private bool _directInitialized;

    public bool TryOpen(Action<string>? log = null)
    {
        var candidates = KnownProductIds.SelectMany(pid => DeviceList.Local.GetHidDevices(VendorId, pid)).ToList();
        foreach (var device in candidates)
        {
            try
            {
                if (!device.TryOpen(out var stream)) continue;
                _stream = stream;
                if (IdentifyAndHandshake(log)) return true;
                stream.Dispose();
                _stream = null;
            }
            catch (Exception ex)
            {
                log?.Invoke($"Aura Core: Öffnen von {device.DevicePath} fehlgeschlagen: {ex.Message}");
            }
        }
        return false;
    }

    /// <summary>Probiert erst die Tastatur-Report-ID (0x5D), dann die GA15DH-Report-ID (0x5E) —
    /// welche davon antwortet, bestimmt den Gerätetyp (es gibt keinen anderen Weg, das abzufragen).</summary>
    private bool IdentifyAndHandshake(Action<string>? log)
    {
        if (_stream is null) return false;

        if (TryGetFeature(AuraCoreProtocol.Keyboard.ReportId, AuraCoreProtocol.Keyboard.BufferSize))
        {
            Descriptor = AuraCoreProtocol.Keyboard;
            return true;
        }

        if (TryGetFeature(AuraCoreProtocol.Ga15Dh.ReportId, AuraCoreProtocol.Ga15Dh.BufferSize))
        {
            Descriptor = AuraCoreProtocol.Ga15Dh;
            SendIdString();
            TryGetFeature(Descriptor.ReportId, Descriptor.BufferSize);
            SendQuery();
            TryGetFeature(Descriptor.ReportId, Descriptor.BufferSize);
            return true;
        }

        log?.Invoke("Aura Core: weder Tastatur- (0x5D) noch GA15DH-Report (0x5E) hat geantwortet.");
        return false;
    }

    private bool TryGetFeature(byte reportId, int bufferSize)
    {
        try
        {
            var buf = new byte[bufferSize];
            buf[0] = reportId;
            _stream!.GetFeature(buf);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void SendIdString()
    {
        if (_stream is null || Descriptor is null) return;
        var buf = new byte[Descriptor.BufferSize];
        buf[0] = Descriptor.ReportId;
        var id = System.Text.Encoding.ASCII.GetBytes("ASUS Tech.Inc.\0");
        Array.Copy(id, 0, buf, 1, Math.Min(id.Length, buf.Length - 1));
        TrySetFeature(buf);
    }

    private void SendQuery()
    {
        if (_stream is null || Descriptor is null) return;
        var buf = new byte[Descriptor.BufferSize];
        buf[0] = Descriptor.ReportId;
        buf[1] = 0x05; buf[2] = 0x20; buf[3] = 0x31; buf[4] = 0x00; buf[5] = 0x10;
        TrySetFeature(buf);
    }

    private bool TrySetFeature(byte[] buf)
    {
        try { _stream!.SetFeature(buf); return true; }
        catch { return false; }
    }

    /// <summary>Setzt eine einzelne Zone/LED im geräteseitigen Static-Modus (Tastatur) — jede LED
    /// braucht laut Original einen eigenen Update+Set+Apply-Zyklus.</summary>
    public void SendStaticUpdate(int zoneIndex, byte r, byte g, byte b)
    {
        if (_stream is null || Descriptor is null) return;
        byte zone = (byte)(Descriptor.Type == AuraCoreProtocol.DeviceType.Keyboard ? zoneIndex + 1 : zoneIndex);
        TrySetFeature(AuraCoreProtocol.BuildUpdate(Descriptor, zone, AuraCoreProtocol.ModeStatic, 0xFF, 0, r, g, b));
        TrySetFeature(AuraCoreProtocol.BuildSet(Descriptor));
        TrySetFeature(AuraCoreProtocol.BuildApply(Descriptor));
    }

    /// <summary>Direct-Modus (nur GA15DH) — alle LEDs in einem oder mehreren Paketen auf einmal.</summary>
    public void SendDirectColors(IReadOnlyList<(byte R, byte G, byte B)> colors)
    {
        if (_stream is null || Descriptor is null || !Descriptor.SupportsDirect) return;
        if (!_directInitialized)
        {
            foreach (var packet in AuraCoreProtocol.BuildInitDirect(Descriptor)) TrySetFeature(packet);
            _directInitialized = true;
        }
        foreach (var chunk in AuraCoreProtocol.BuildDirectChunks(Descriptor, colors)) TrySetFeature(chunk);
    }

    public void Dispose()
    {
        _stream?.Dispose();
        _stream = null;
    }
}
