using System.Runtime.InteropServices;

namespace AetherRGB.App.Panels;

/// <summary>Stabile Kennung und Klartextnamen für Monitore. Die Windows-Nummer (<c>\\.\DISPLAY7</c>) kann sich ändern,
/// wenn sich ein USB-Display neu initialisiert (Treiber-Reset, Spielstart mit Modus-Wechsel) — der Monitor-Interface-Pfad
/// (<c>\\?\DISPLAY#…#{e6f07b5f-…}</c>) bleibt dagegen derselbe.</summary>
internal static class DisplayDevices
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DisplayDevice lpDisplayDevice, uint dwFlags);

    private const uint EddGetDeviceInterfaceName = 0x1;
    private const int DisplayDeviceActive = 0x1;

    private static DisplayDevice New() => new() { Cb = Marshal.SizeOf<DisplayDevice>() };

    /// <summary>Monitor-Interface-Pfad des aktiven Monitors an diesem Ausgang, oder null.</summary>
    public static string? MonitorId(string deviceName)
    {
        try
        {
            var dd = New();
            for (uint i = 0; EnumDisplayDevices(deviceName, i, ref dd, EddGetDeviceInterfaceName); i++, dd = New())
                if ((dd.StateFlags & DisplayDeviceActive) != 0 && !string.IsNullOrEmpty(dd.DeviceId))
                    return dd.DeviceId;
        }
        catch (Exception) { /* Nur Komfort — ohne Kennung wird über den Gerätenamen zugeordnet. */ }
        return null;
    }

    /// <summary>Name des Grafiktreibers hinter dem Ausgang (z. B. „WinUSBDisplay“ oder „NVIDIA GeForce …“), oder null.</summary>
    public static string? AdapterName(string deviceName)
    {
        try
        {
            var dd = New();
            for (uint i = 0; EnumDisplayDevices(null, i, ref dd, 0); i++, dd = New())
                if (string.Equals(dd.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
                    return string.IsNullOrWhiteSpace(dd.DeviceString) ? null : dd.DeviceString.Trim();
        }
        catch (Exception) { }
        return null;
    }

    /// <summary>Stabiler Schlüssel zum Wiederfinden: Interface-Pfad, sonst der Gerätename.</summary>
    public static string Key(string deviceName) => MonitorId(deviceName) ?? deviceName;
}
