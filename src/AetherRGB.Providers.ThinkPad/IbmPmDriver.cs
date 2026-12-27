// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AetherRGB.Providers.ThinkPad;

/// <summary>Zugriff auf die Tastaturbeleuchtung über den Lenovo-Treiber <c>\\.\IBMPmDrv</c> (Dienst IBMPMSVC).
/// Die Schnittstelle ist von Lenovo nicht dokumentiert; IOCTL-Codes und Bits stammen aus
/// pspatel321/auto-backlight-for-thinkpad (Backlight.cs). Lesen ist auf einem ThinkPad T490s geprüft.</summary>
internal sealed class IbmPmDriver : IDisposable
{
    private const uint IoctlGet = 0x222680;
    private const uint IoctlSet = 0x222684;
    private const uint ReadyMask = 0x00050000;
    private const uint CustomMask = 0x00200000;
    private const uint CustomWriteBit = 0x100;

    private readonly SafeFileHandle _handle;

    private IbmPmDriver(SafeFileHandle handle) => _handle = handle;

    /// <summary>null, wenn es den Treiber nicht gibt (kein ThinkPad).</summary>
    public static IbmPmDriver? TryOpen()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var handle = CreateFileW(@"\\.\IBMPmDrv", 0x80000000 /* GENERIC_READ */, 1 /* FILE_SHARE_READ */,
            IntPtr.Zero, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero);
        if (!handle.IsInvalid) return new IbmPmDriver(handle);
        handle.Dispose();
        return null;
    }

    /// <summary>Aktuelle Stufe und höchste Stufe; false, wenn das Gerät keine Tastaturbeleuchtung meldet.</summary>
    public bool TryRead(out int level, out int maxLevel)
    {
        uint state = Call(IoctlGet, 0);
        level = (int)(state & 0xF);
        maxLevel = (int)((state >> 8) & 0xF);
        return (state & ReadyMask) == ReadyMask && maxLevel > 0;
    }

    public void Write(int level)
    {
        uint state = Call(IoctlGet, 0);
        if ((state & ReadyMask) != ReadyMask)
            throw new InvalidOperationException($"Tastaturbeleuchtung nicht bereit (Status 0x{state:X8}).");
        uint argument = ((state & CustomMask) != 0 ? CustomWriteBit : 0) | (state & 0xF0) | (uint)level;
        uint result = Call(IoctlSet, argument);
        if (result != 0)
            throw new InvalidOperationException($"Setzen der Tastaturbeleuchtung abgelehnt (Ergebnis 0x{result:X8}).");
    }

    private uint Call(uint code, uint input)
    {
        if (!DeviceIoControl(_handle, code, ref input, sizeof(uint), out uint output, sizeof(uint), out _, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return output;
    }

    public void Dispose() => _handle.Dispose();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref uint input, int inputSize,
        out uint output, int outputSize, out int returned, IntPtr overlapped);
}
