using AetherRGB.Core.Devices;

namespace AetherRGB.Providers.Arctic;

/// <summary>Baut die rohen seriellen Pakete für den Arctic-4-Kanal-RGB-Controller. Header, Befehls-
/// Codes, Payload-Layout und die beiden Prüfsummen sind 1:1 aus dem offiziellen, quelloffenen
/// OpenRGB-Treiber übernommen (Controllers/ArcticController/ArcticController.cpp +
/// RGBController_Arctic.cpp, Armin Wolf alias Wer-Wolf, 09 Jan 2023, GPL-2.0-or-later) — kein
/// Rateversuch, das Protokoll ist dort bereits gegen echte Hardware verifiziert.</summary>
public static class ArcticProtocol
{
    public const int ChannelCount = 4;

    private const byte CommandSetRgb = 0x00;
    private const byte CommandIdentify = 0x5C;

    private static readonly byte[] Header = { 0x01, 0x02, 0x03, 0xFF, 0x05, 0xFF, 0x02, 0x03 };
    private static readonly byte[] IdentifyPayload = { 0x01, 0xFE, 0x01, 0xFE };

    private const int ResponseLength = 15;
    private const int ResponseCommandOffset = 0;
    private const int ResponseDataOffset = 1;
    private const int ResponseDataLength = 12;
    private const int ResponseXorChecksumOffset = 13;
    private const int ResponseAddChecksumOffset = 14;

    private static byte[] BuildCommandBuffer(byte command, int payloadLength)
    {
        var buffer = new byte[Header.Length + 1 + payloadLength];
        Array.Copy(Header, buffer, Header.Length);
        buffer[Header.Length] = command;
        return buffer;
    }

    /// <summary>Baut das SET_RGB-Paket für alle vier Kanäle — Werte werden wie im Original auf 254
    /// begrenzt (nicht 255), weil der Controller 0xFF offenbar als Sonderwert im Header verwendet.</summary>
    public static byte[] BuildSetChannelsCommand(IReadOnlyList<RgbColor> colors)
    {
        var buffer = BuildCommandBuffer(CommandSetRgb, colors.Count * 3);
        int payloadOffset = Header.Length + 1;
        for (int channel = 0; channel < colors.Count; channel++)
        {
            int offset = payloadOffset + channel * 3;
            buffer[offset + 0] = Math.Min((byte)254, colors[channel].R);
            buffer[offset + 1] = Math.Min((byte)254, colors[channel].G);
            buffer[offset + 2] = Math.Min((byte)254, colors[channel].B);
        }
        return buffer;
    }

    public static byte[] BuildIdentifyCommand()
    {
        var buffer = BuildCommandBuffer(CommandIdentify, IdentifyPayload.Length);
        Array.Copy(IdentifyPayload, 0, buffer, Header.Length + 1, IdentifyPayload.Length);
        return buffer;
    }

    private static byte XorChecksum(byte[] data, int offset, int length)
    {
        byte sum = 0;
        for (int i = 0; i < length; i++) sum ^= data[offset + i];
        return sum;
    }

    private static byte AddChecksum(byte[] data, int offset, int length)
    {
        byte sum = 0;
        for (int i = 0; i < length; i++) sum = (byte)(sum + data[offset + i]);
        return sum;
    }

    /// <summary>Prüft, ob eine IDENTIFY-Antwort tatsächlich von einem Arctic-Controller stammt
    /// (Befehls-Echo + beide Prüfsummen müssen stimmen) — das unterscheidet das Gerät von anderen
    /// CH341-basierten USB-Seriell-Adaptern, die denselben VID/PID verwenden.</summary>
    public static bool IsValidIdentifyResponse(byte[] response)
    {
        if (response.Length != ResponseLength) return false;
        if (response[ResponseCommandOffset] != CommandIdentify) return false;
        if (response[ResponseXorChecksumOffset] != XorChecksum(response, ResponseDataOffset, ResponseDataLength)) return false;
        if (response[ResponseAddChecksumOffset] != AddChecksum(response, ResponseDataOffset, ResponseDataLength)) return false;
        return true;
    }
}
