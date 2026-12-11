using System.IO.Ports;
using System.Management;
using System.Text.RegularExpressions;

namespace AetherRGB.Providers.Arctic;

/// <summary>Findet und öffnet den COM-Port eines Arctic-RGB-Controllers — das Gerät hängt über
/// einen CH341-USB-Seriell-Adapter (VID 0x1A86, PID 0x7523) am System, nicht als HID-Gerät.
///
/// Attribution: Byte-Layout und Befehls-Codes für die eigentliche Kommunikation (siehe
/// <see cref="ArcticProtocol"/>) sind 1:1 aus dem offiziellen, quelloffenen OpenRGB-Treiber
/// übernommen (Controllers/ArcticController/ArcticController.cpp, Armin Wolf alias Wer-Wolf,
/// GPL-2.0-or-later). Die Port-Erkennung hier ist eine eigenständige Neuimplementierung über WMI
/// statt der SetupAPI-Aufrufe im Original — funktional gleichwertig (VID/PID → COM-Port), aber
/// nicht Zeile für Zeile übernommen, weil WMI unter .NET der deutlich einfachere Weg ist.</summary>
public sealed class ArcticSerialTransport : IDisposable
{
    public const int Ch341VendorId = 0x1A86;
    public const int Ch341ProductId = 0x7523;

    public SerialPort? Port { get; private set; }
    public string? PortName { get; private set; }

    /// <summary>Sucht alle COM-Ports, die von einem USB-Gerät mit der angegebenen Vendor-/Produkt-ID
    /// belegt werden — das Arctic-Gerät selbst meldet sich erst nach <see cref="ArcticProtocol.TryIdentify"/>
    /// als tatsächlich vorhanden, da der CH341-Chip auch von vielen anderen Geräten verwendet wird.</summary>
    public static IReadOnlyList<string> FindCandidatePorts(int vendorId = Ch341VendorId, int productId = Ch341ProductId)
    {
        var ports = new List<string>();
        if (!OperatingSystem.IsWindows()) return ports;

        string vidPid = $"VID_{vendorId:X4}&PID_{productId:X4}";
        using var searcher = new ManagementObjectSearcher(
            "SELECT DeviceID, Caption FROM Win32_PnPEntity WHERE DeviceID LIKE '%USB%'");
        foreach (ManagementObject device in searcher.Get())
        {
            var deviceId = device["DeviceID"] as string ?? "";
            if (!deviceId.Contains(vidPid, StringComparison.OrdinalIgnoreCase)) continue;

            var caption = device["Caption"] as string ?? "";
            var match = Regex.Match(caption, @"\(COM(\d+)\)");
            if (match.Success)
                ports.Add($"COM{match.Groups[1].Value}");
        }
        return ports;
    }

    /// <summary>Öffnet den Port mit den vom Gerät erwarteten Einstellungen (250000 Baud, 2 Stop-Bits,
    /// kein Paritätsbit) und setzt DTR — ohne DTR reagiert der Controller laut Originaltreiber nicht.</summary>
    public bool TryOpen(string portName, Action<string>? log = null)
    {
        try
        {
            Port = new SerialPort(portName, 250000, Parity.None, 8, StopBits.Two)
            {
                ReadTimeout = 500,
                WriteTimeout = 500
            };
            Port.Open();
            Port.DtrEnable = true;
            PortName = portName;
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"Arctic: Port {portName} konnte nicht geöffnet werden: {ex.Message}");
            Port = null;
            return false;
        }
    }

    public void Dispose()
    {
        if (Port is { IsOpen: true }) Port.DtrEnable = false;
        Port?.Dispose();
        Port = null;
    }
}
