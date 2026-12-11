namespace AetherRGB.Providers.AsusAuraCore;

/// <summary>Befehls-/Zonen-Codes für ASUS Aura Core — 1:1 aus dem offiziellen, quelloffenen
/// OpenRGB-Treiber übernommen (Controllers/AsusAuraCoreController/AsusAuraCoreController, Adam Honse
/// alias CalcProgrammer1, GPL-2.0-or-later).</summary>
public static class AuraCoreProtocol
{
    public enum DeviceType { Unknown, Keyboard, Ga15Dh }

    public const byte CommandUpdate = 0xB3;
    public const byte CommandSet = 0xB5;
    public const byte CommandApply = 0xB4;
    public const byte CommandBrightness = 0xBA;
    public const byte CommandDirect = 0xBC;

    public const byte ModeStatic = 0;
    public const byte ModeDirect = 255;

    public sealed record DeviceDescriptor(DeviceType Type, int BufferSize, byte ReportId, int LedCount, int MaxLedsPerMessage, bool SupportsDirect);

    public static readonly DeviceDescriptor Keyboard = new(DeviceType.Keyboard, 17, 0x5D, 4, 4, false);
    public static readonly DeviceDescriptor Ga15Dh = new(DeviceType.Ga15Dh, 64, 0x5E, 20, 16, true);

    /// <summary>Baut das Update-Paket für eine einzelne LED/Zone (Keyboard-Modus — je LED ein
    /// eigener Aufruf, gefolgt von <see cref="BuildSet"/> + <see cref="BuildApply"/>). Bei der
    /// Tastatur zählen Zonen ab 1, nicht ab 0 — das übernimmt der Aufrufer.</summary>
    public static byte[] BuildUpdate(DeviceDescriptor device, byte zone, byte mode, byte speed, byte direction, byte r, byte g, byte b)
    {
        var buf = new byte[device.BufferSize];
        buf[0] = device.ReportId;
        buf[1] = CommandUpdate;
        buf[2] = zone;
        buf[3] = mode;
        buf[4] = r;
        buf[5] = g;
        buf[6] = b;
        buf[7] = speed;
        buf[8] = direction;
        return buf;
    }

    public static byte[] BuildSet(DeviceDescriptor device)
    {
        var buf = new byte[device.BufferSize];
        buf[0] = device.ReportId;
        buf[1] = CommandSet;
        return buf;
    }

    public static byte[] BuildApply(DeviceDescriptor device)
    {
        var buf = new byte[device.BufferSize];
        buf[0] = device.ReportId;
        buf[1] = CommandApply;
        return buf;
    }

    /// <summary>Erstes von zwei Init-Paketen für den Direct-Modus (nur GA15DH) — muss einmalig vor
    /// dem ersten <see cref="BuildDirectChunk"/> gesendet werden.</summary>
    public static IEnumerable<byte[]> BuildInitDirect(DeviceDescriptor device)
    {
        var header = new byte[device.BufferSize];
        header[0] = device.ReportId;
        header[1] = CommandDirect;
        header[2] = 0xD0;
        yield return header;

        int remaining = device.LedCount;
        byte msgNum = 0;
        while (remaining > 0)
        {
            var buf = new byte[device.BufferSize];
            buf[0] = device.ReportId;
            buf[1] = CommandDirect;
            buf[2] = 0xD0;
            buf[3] = 0x01;
            buf[4] = 0x02;
            buf[5] = 0x00;
            buf[6] = msgNum++;
            buf[7] = (byte)Math.Min(remaining, device.MaxLedsPerMessage);
            buf[8] = 0x00;
            yield return buf;
            remaining -= device.MaxLedsPerMessage;
        }
    }

    /// <summary>Teilt alle LED-Farben in so viele Pakete auf, wie <see cref="DeviceDescriptor.MaxLedsPerMessage"/>
    /// erlaubt — das Gerät nimmt pro Feature-Report nur eine begrenzte Anzahl LEDs entgegen.</summary>
    public static IEnumerable<byte[]> BuildDirectChunks(DeviceDescriptor device, IReadOnlyList<(byte R, byte G, byte B)> colors)
    {
        int remaining = device.LedCount;
        int colorIndex = 0;
        byte msgNum = 0;

        while (remaining > 0)
        {
            var buf = new byte[device.BufferSize];
            buf[0] = device.ReportId;
            buf[1] = CommandDirect;
            buf[2] = 0xD0;
            buf[3] = 0x01;
            buf[4] = 0x02;
            buf[5] = 0x00;
            buf[6] = msgNum++;
            int setCount = Math.Min(remaining, device.MaxLedsPerMessage);
            buf[7] = (byte)setCount;
            buf[8] = 0x00;

            int msgIndex = 9;
            int sent = 0;
            while (msgIndex < buf.Length && remaining > 0 && sent < device.MaxLedsPerMessage)
            {
                if (colorIndex < colors.Count)
                {
                    buf[msgIndex++] = colors[colorIndex].R;
                    buf[msgIndex++] = colors[colorIndex].G;
                    buf[msgIndex++] = colors[colorIndex].B;
                }
                else
                {
                    msgIndex += 3;
                }
                remaining--;
                colorIndex++;
                sent++;
            }
            yield return buf;
        }
    }
}
