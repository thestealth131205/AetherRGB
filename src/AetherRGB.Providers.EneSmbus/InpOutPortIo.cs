// SPDX-License-Identifier: GPL-3.0-or-later
//
// Byte-Port-Zugriff über den inpoutx64-Kernel-Treiber (Highresolution Enterprises, frei verwendbar).
// AetherRGB installiert dafür KEINE Zusatzsoftware: Der Treiber steckt bereits in der mitgelieferten
// LibreHardwareMonitorLib (eingebettete inpoutx64.dll, die den Treiber beim ersten Aufruf von
// IsInpOutDriverOpen() selbst einrichtet) — derselbe Weg, den die Kühlungsfunktion schon nutzt.
// Die App reicht dafür über EnsureDriver einen Rückruf herein (siehe MainWindow), damit dieses
// Projekt keine Abhängigkeit auf LibreHardwareMonitorLib braucht.
//
// IOCTL-Codes und Puffer-Layout aus dem inpout32/inpoutx64-Quelltext (hwinterfacedrv.h / DllMain.cpp):
//   IOCTL_READ_PORT_UCHAR  = CTL_CODE(40000, 0x801, METHOD_BUFFERED, FILE_ANY_ACCESS)  in: USHORT port, out: UCHAR
//   IOCTL_WRITE_PORT_UCHAR = CTL_CODE(40000, 0x802, METHOD_BUFFERED, FILE_ANY_ACCESS)  in: USHORT port + UCHAR value
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AetherRGB.Providers.EneSmbus;

/// <summary>Minimaler I/O-Port-Zugriff — getrennt von <see cref="Piix4SmBus"/>, damit sich der
/// SMBus-Treiber in Tests gegen einen simulierten Bus prüfen lässt.</summary>
public interface IPortIo : IDisposable
{
    byte In(ushort port);
    void Out(ushort port, byte value);
}

public sealed class InpOutPortIo : IPortIo
{
    private const uint IoctlReadPortUchar = 0x9C402004;
    private const uint IoctlWritePortUchar = 0x9C402008;
    private const string DevicePath = @"\\.\inpoutx64";

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] inBuffer, int inSize,
        byte[]? outBuffer, int outSize, out int returned, IntPtr overlapped);

    private readonly SafeFileHandle _handle;
    private readonly byte[] _readBuf = new byte[2];
    private readonly byte[] _writeBuf = new byte[3];

    private InpOutPortIo(SafeFileHandle handle) => _handle = handle;

    /// <summary>Öffnet den laufenden inpoutx64-Treiber. Läuft er nicht, wird einmal
    /// <paramref name="ensureDriver"/> aufgerufen (richtet ihn über die mitgelieferte DLL ein) und erneut
    /// versucht. Liefert <c>null</c> mit Begründung in <paramref name="error"/>.</summary>
    public static InpOutPortIo? TryOpen(Func<bool>? ensureDriver, out string error)
    {
        var handle = Open();
        int win32 = handle.IsInvalid ? Marshal.GetLastWin32Error() : 0;
        string ensureError = "";
        if (handle.IsInvalid && win32 != 5 && ensureDriver is not null)
        {
            handle.Dispose();
            bool ok;
            try { ok = ensureDriver(); }
            catch (Exception ex) { ok = false; ensureError = $" Einrichten über die mitgelieferte DLL fehlgeschlagen: {ex.Message}"; }
            handle = Open();
            win32 = handle.IsInvalid ? Marshal.GetLastWin32Error() : 0;
            if (!ok && ensureError.Length == 0) ensureError = " Einrichten über die mitgelieferte DLL fehlgeschlagen.";
        }

        if (handle.IsInvalid)
        {
            handle.Dispose();
            error = (win32 == 5
                ? "Zugriff auf den Port-Treiber verweigert — AetherRGB braucht für SMBus-Zugriff Adminrechte."
                : $"Port-Treiber inpoutx64 nicht verfügbar (Win32-Fehler {win32}).") + ensureError;
            return null;
        }

        error = "";
        return new InpOutPortIo(handle);
    }

    private static SafeFileHandle Open() =>
        CreateFile(DevicePath, 0xC0000000 /* GENERIC_READ|GENERIC_WRITE */, 3 /* SHARE_READ|WRITE */,
            IntPtr.Zero, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero);

    public byte In(ushort port)
    {
        lock (_readBuf)
        {
            _readBuf[0] = (byte)port;
            _readBuf[1] = (byte)(port >> 8);
            if (!DeviceIoControl(_handle, IoctlReadPortUchar, _readBuf, 2, _readBuf, 1, out _, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return _readBuf[0];
        }
    }

    public void Out(ushort port, byte value)
    {
        lock (_writeBuf)
        {
            _writeBuf[0] = (byte)port;
            _writeBuf[1] = (byte)(port >> 8);
            _writeBuf[2] = value;
            if (!DeviceIoControl(_handle, IoctlWritePortUchar, _writeBuf, 3, null, 0, out _, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    public void Dispose() => _handle.Dispose();
}
