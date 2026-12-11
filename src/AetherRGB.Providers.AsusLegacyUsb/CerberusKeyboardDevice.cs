using AetherRGB.Core.Devices;
using HidSharp;

namespace AetherRGB.Providers.AsusLegacyUsb;

/// <summary>ASUS Cerberus Mech (Tastatur) — 105 einzeln ansteuerbare Tasten. Byte-Layout und die
/// Zuordnung Index→physische Tasten-ID sind 1:1 aus dem offiziellen, quelloffenen OpenRGB-Treiber
/// übernommen (Controllers/AsusLegacyUSBController/AsusCerberusKeyboardController, Mola19,
/// GPL-2.0-or-later). AetherRGB kennt keine Tastatur-Matrix/Tastennamen, deshalb wird nur die
/// Reihenfolge der Geräte-IDs übernommen — physische Taste pro Index ist für Effekte ohnehin
/// irrelevant, nur "immer dieselbe LED am selben Index" zählt.</summary>
public sealed class CerberusKeyboardDevice : IDisposable
{
    public const int VendorId = 0x195D;
    public const int ProductId = 0x2047;
    public const int KeyCount = 105;

    /// <summary>Physische Tasten-ID je Index, exakt in der Reihenfolge aus dem Originaltreiber.</summary>
    public static readonly byte[] KeyIds =
    {
        0x0B, 0x0E, 0x09, 0x11, 0x79, 0x06,
        0x0F, 0x13, 0x7C,
        0x16, 0x17, 0x08, 0x0A, 0x0C, 0x4B,
        0x1E, 0x1F, 0x10, 0x12, 0x14,
        0x19, 0x27, 0x18, 0x1A, 0x1C,
        0x1B, 0x26, 0x20, 0x22, 0x24,
        0x2E, 0x21, 0x23, 0x25, 0x5B,
        0x07, 0x2F, 0x29, 0x2B, 0x2D,
        0x33, 0x37, 0x28, 0x2A, 0x2C,
        0x39, 0x3F, 0x30, 0x32, 0x34,
        0x3E, 0x47, 0x38, 0x3A, 0x3C, 0x4D,
        0x56, 0x46, 0x40, 0x42, 0x45, 0x7D,
        0x57, 0x36, 0x41, 0x43, 0x3D,
        0x53, 0x51, 0x31, 0x44, 0x7A,
        0x55, 0x54, 0x04, 0x4F,
        0x66, 0x5E, 0x75,
        0x48, 0x76, 0x77, 0x73, 0x5D,
        0x00, 0x6E, 0x6F, 0x65,
        0x5C, 0x58, 0x59, 0x5A, 0x63,
        0x64, 0x60, 0x61, 0x62,
        0x6C, 0x68, 0x69, 0x6A, 0x6B,
        0x6D, 0x70, 0x72
    };

    private HidStream? _stream;

    public bool TryOpen(Action<string>? log = null)
    {
        var device = DeviceList.Local.GetHidDevices(VendorId, ProductId).FirstOrDefault();
        if (device is null) return false;
        try
        {
            if (!device.TryOpen(out var stream)) return false;
            _stream = stream;
            SetProfile(1); // Originaltreiber: Gerät hat 6 Profile, ohne Rücklesemöglichkeit wird immer Profil 1 benutzt.
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"Cerberus Mech: Öffnen fehlgeschlagen: {ex.Message}");
            return false;
        }
    }

    public void SetProfile(byte profile)
    {
        if (_stream is null) return;
        var buf = new byte[8];
        buf[0] = 0x07; buf[1] = 0x03; buf[2] = profile;
        try { _stream.SetFeature(buf); } catch { }
    }

    private void SetPerKeyColor(byte keyId, byte r, byte g, byte b)
    {
        if (_stream is null) return;
        var buf = new byte[8];
        buf[0] = 0x07; buf[1] = 0x0D; buf[2] = 0x01; buf[3] = keyId; buf[4] = r; buf[5] = g; buf[6] = b;
        try { _stream.SetFeature(buf); } catch { }
    }

    /// <summary>Setzt alle 105 Tasten und schließt mit dem vom Original benötigten Terminator-Paket
    /// (Tasten-ID 255) ab, ohne das die Übertragung laut Originaltreiber nicht korrekt endet.</summary>
    public void SetAllKeys(IReadOnlyList<RgbColor> colors)
    {
        int count = Math.Min(colors.Count, KeyIds.Length);
        for (int i = 0; i < count; i++)
            SetPerKeyColor(KeyIds[i], colors[i].R, colors[i].G, colors[i].B);
        SetPerKeyColor(255, 0, 0, 0);
    }

    public void Dispose()
    {
        _stream?.Dispose();
        _stream = null;
    }
}
