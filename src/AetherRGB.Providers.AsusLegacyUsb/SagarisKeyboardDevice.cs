using AetherRGB.Core.Devices;
using HidSharp;

namespace AetherRGB.Providers.AsusLegacyUsb;

/// <summary>ASUS Sagaris GK1100 (Tastatur) — keine einzeln ansteuerbaren Tasten, sondern eine
/// geräteweite 7-Farben-Palette plus ein Modus-Wert (Static/Spiral/Custom/...). Byte-Layout 1:1 aus
/// dem offiziellen, quelloffenen OpenRGB-Treiber übernommen (Controllers/AsusLegacyUSBController/
/// AsusSagarisKeyboardController, Mola19, GPL-2.0-or-later). Anders als Strix Claw/Cerberus nutzt
/// dieses Gerät plain Output-/Input-Reports statt Feature-Reports.
///
/// Die Farben sind nur 4-Bit pro Kanal (0-15) — AetherRGB-Farben werden beim Senden entsprechend
/// grob gerundet, das ist eine Hardware-Grenze, kein Rundungsfehler im Code.</summary>
public sealed class SagarisKeyboardDevice : IDisposable
{
    public const int VendorId = 0x0B05;
    public const int ProductId = 0x1835;
    public const int ColorCount = 7;
    private const int PacketSize = 65;
    private const byte ModeCustom = 3;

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
            log?.Invoke($"Sagaris GK1100: Öffnen fehlgeschlagen: {ex.Message}");
            return false;
        }
    }

    private void SetColor(byte index, byte red4Bit, byte green4Bit, byte blue4Bit)
    {
        if (_stream is null) return;
        var buf = new byte[PacketSize];
        buf[0] = 0x06; buf[1] = 0x0B; buf[2] = 0x04; buf[3] = 0x00; buf[4] = index; buf[5] = red4Bit; buf[6] = green4Bit; buf[7] = blue4Bit;
        try { _stream.Write(buf); } catch { }
    }

    private void SetMode(byte mode, byte brightness, byte speed, byte colorIndex)
    {
        if (_stream is null) return;
        var buf = new byte[PacketSize];
        buf[0] = 0x06; buf[1] = 0x0B; buf[2] = 0x01; buf[3] = mode; buf[4] = brightness; buf[5] = speed; buf[6] = colorIndex;
        try
        {
            _stream.Write(buf);
            var response = new byte[PacketSize];
            _stream.ReadTimeout = 20;
            try { _stream.Read(response); } catch (TimeoutException) { }
        }
        catch { }
    }

    /// <summary>Schreibt bis zu 7 Paletten-Farben und schaltet in den Custom-Modus (fixe Farben,
    /// kein geräteseitiger Effekt) — maximale Helligkeit, da AetherRGBs Effekt-Engine Helligkeit
    /// bereits selbst in die Farbe einrechnet.</summary>
    public void SetPalette(IReadOnlyList<RgbColor> colors)
    {
        int count = Math.Min(colors.Count, ColorCount);
        for (byte i = 0; i < count; i++)
        {
            var c = colors[i];
            SetColor(i, (byte)(c.R / 16), (byte)(c.G / 16), (byte)(c.B / 16));
        }
        SetMode(ModeCustom, 3, 2, 0);
    }

    public void Dispose()
    {
        _stream?.Dispose();
        _stream = null;
    }
}
