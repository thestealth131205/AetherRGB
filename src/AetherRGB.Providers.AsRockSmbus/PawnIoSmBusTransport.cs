// SPDX-License-Identifier: GPL-3.0-or-later
//
// PawnIO-Anbindung (P/Invoke auf PawnIOLib.dll) — Funktionssignaturen 1:1 aus dem offiziellen
// PawnIOLib-Header übernommen:
//   PawnIOLib/include/PawnIOLib.h                      (namazso, https://github.com/namazso/PawnIO,
//                                                        LGPL-2.1-or-later für PawnIOLib selbst)
//   PawnIO_csharp_test/PawnIO_csharp_test/PawnIO.cs     (namazso, offizielles C#-Beispiel — DllImport-
//                                                        Namen/Signaturen/Calling-Convention von dort
//                                                        übernommen, insbesondere dass die Laufzeit-DLL
//                                                        "PawnIOLib.dll" heißt, NICHT "pawnio.dll")
// Das `ioctl_identity`/`ioctl_smbus_xfer`-Byte-Layout (Eingabe-/Ausgabe-Felder, PCI-Identitäts-
// Entschlüsselung aus dem gepackten out[2]-Wert) sowie die PCI-Identitätsprüfung (IF_MOBO_SMBUS/
// ASROCK_SUB_VEN) sind 1:1 aus dem offiziellen, quelloffenen OpenRGB-Treiber übernommen:
//   i2c_smbus/Windows/i2c_smbus_pawnio.cpp / .h         (Stephen Horvath alias Steve-Tech, 04/21 May 2025)
//   i2c_smbus/i2c_smbus.cpp / .h                        (Adam Honse alias CalcProgrammer1, 08 Aug 2018)
//   Controllers/ASRockSMBusController/ASRockSMBusControllerDetect.cpp (Adam Honse, 14 Dec 2019)
//   pci_ids/pci_ids.h                                   (IF_MOBO_SMBUS-Device-Liste, ASROCK_SUB_VEN)
// (alle GPL-2.0-or-later, https://github.com/CalcProgrammer1/OpenRGB) — Übernahme zulässig, da
// AetherRGB seit dem Lizenzwechsel auf GPL-3.0-or-later steht (siehe CLAUDE.md/LICENSE).
//
// WICHTIG — UNGETESTET, zusätzlich zur generellen SMBus-Warnung in AsRockSmbusDeviceProvider/
// AsRockPolychromeV2SmBusProtocol: Anders als die USB-HID-Controller in AetherRGB, die Zeile für
// Zeile gegen echten, verifizierten OpenRGB-Code geprüft wurden, ist diese Datei NICHT gegen echte
// Hardware getestet — AetherRGB hat keine eigene Testhardware, und ein nativer Kernel-Treiber-Pfad
// (PawnIO) lässt sich nicht ohne echtes Windows+Board sinnvoll simulieren. Diese Klasse bleibt also
// "soweit nach bestem Wissen aus den Originalquellen portiert, aber unverifiziert", bis jemand mit
// echter ASRock-Polychrome-v2-Hardware das verifiziert (siehe CLAUDE.md).
//
// PawnIO selbst installiert AetherRGB NICHT mit (separate Installation von https://pawnio.eu nötig,
// PawnIOLib.dll muss zur Laufzeit auffindbar sein — z. B. im PATH oder System32). Das chipsatz-
// spezifische PawnIO-Modul (z. B. SmbusI801.bin für Intel-SMBus-Controller oder SmbusPIIX4.bin für
// AMD-FCH-SMBus-Controller, aus den offiziellen PawnIO-Modulen/OpenRGB-Assets) lädt AetherRGB
// AUSSCHLIESSLICH von einem vom Nutzer manuell ausgewählten Dateipfad (siehe AsRockSmbusConfig.
// ModulePath / MainWindow-Einstellungen) — kein automatischer Download, kein Nachladen beim Start.
using System.Runtime.InteropServices;
using AetherRGB.Core.Diagnostics;

namespace AetherRGB.Providers.AsRockSmbus;

/// <summary>Transport, der echten SMBus-Zugriff über den PawnIO-Kernel-Treiber liefert — siehe
/// Datei-Kopfkommentar für Quellenlage/Attribution. Eine PCI-Identitätsprüfung (<c>ioctl_identity</c>)
/// MUSS vor jedem tatsächlichen SMBus-Zugriff erfolgreich gewesen sein (<see cref="TryOpen"/>) — erst
/// danach gibt <see cref="IsOpen"/> <c>true</c> zurück. Das schützt (so gut wie ohne echte Hardware
/// möglich) davor, versehentlich am falschen SMBus-Controller zu schreiben.</summary>
public sealed class PawnIoSmBusTransport : ISmBusTransport
{
    // ===== PawnIOLib.dll-Bindings — Namen/Signaturen 1:1 aus PawnIO_csharp_test/PawnIO.cs =====
    // PreserveSig = false: ein fehlschlagender HRESULT wird automatisch zur .NET-Exception (COM-
    // Interop-Standardverhalten) — dadurch reicht try/catch statt manueller HRESULT-Prüfung.

    [DllImport("PawnIOLib.dll", PreserveSig = false)]
    private static extern void pawnio_version(out uint version);

    [DllImport("PawnIOLib.dll", PreserveSig = false)]
    private static extern void pawnio_open(out IntPtr handle);

    [DllImport("PawnIOLib.dll", PreserveSig = false)]
    private static extern void pawnio_load(IntPtr handle, byte[] blob, IntPtr size);

    [DllImport("PawnIOLib.dll", CharSet = CharSet.Ansi, PreserveSig = false)]
    private static extern void pawnio_execute(
        IntPtr handle, string name, long[] in_array, IntPtr in_size, long[] out_array, IntPtr out_size, out IntPtr return_size);

    [DllImport("PawnIOLib.dll", PreserveSig = false)]
    private static extern void pawnio_close(IntPtr handle);

    // ===== i2c_smbus.h-Konstanten (Adam Honse, i2c_smbus/i2c_smbus.h) =====
    private const long I2C_SMBUS_READ = 1;
    private const long I2C_SMBUS_WRITE = 0;
    private const long I2C_SMBUS_QUICK = 0;
    private const long I2C_SMBUS_BLOCK_DATA = 5;
    private const int I2C_SMBUS_BLOCK_MAX = 32;

    // ===== pci_ids.h-Konstanten (IF_MOBO_SMBUS-Device-Liste, ASROCK_SUB_VEN) =====
    private const int AMD_VEN = 0x1022;
    private const int AMD_FCH_SMBUS_DEV = 0x790B;
    private const int INTEL_VEN = 0x8086;
    private static readonly int[] IntelMoboSmBusDevices =
    {
        0x3A30, // INTEL_ICH10_SMBUS_DEV
        0xA123, // INTEL_SUNRISE_POINT_H_SMBUS_DEV
        0x2085, // INTEL_SKYLAKEX_PCU_SMBUS_DEV
        0xA2A3, // INTEL_KABY_LAKE_H_SMBUS_DEV
        0xA323, // INTEL_CANNON_LAKE_H_SMBUS_DEV
        0x06A3, // INTEL_COMET_LAKE_H_SMBUS_DEV
        0xA3A3, // INTEL_COMET_LAKE_V_SMBUS_DEV
        0x43A3, // INTEL_TIGER_LAKE_SMBUS_DEV
        0x7AA3, // INTEL_ALDER_LAKE_SMBUS_DEV
        0x7A23, // INTEL_RAPTOR_LAKE_SMBUS_DEV
        0x7F23, // INTEL_ARROW_LAKE_SMBUS_DEV
    };
    private const int ASROCK_SUB_VEN = 0x1849;

    /// <summary>Pfad zur vom Nutzer manuell ausgewählten, chipsatz-spezifischen PawnIO-Modul-Datei
    /// (z. B. <c>SmbusI801.bin</c> für Intel- oder <c>SmbusPIIX4.bin</c> für AMD-Mainboard-SMBus-
    /// Controller) — AetherRGB lädt diese Datei NICHT automatisch aus dem Internet nach, siehe
    /// Datei-Kopfkommentar.</summary>
    public string ModulePath { get; set; } = "";

    private IntPtr _handle;

    public bool IsOpen { get; private set; }

    public bool TryOpen(Action<string>? log = null)
    {
        void Diag(string msg) => log?.Invoke(msg);

        CloseHandleIfOpen();
        IsOpen = false;

        if (string.IsNullOrWhiteSpace(ModulePath))
        {
            Diag("Kein PawnIO-Chipsatz-Modul ausgewählt (Einstellungen → ASRock Polychrome v2 SMBus → " +
                 "Modul-Datei) — ohne diese .bin-Datei (z. B. SmbusI801.bin für Intel- oder SmbusPIIX4.bin " +
                 "für AMD-Mainboard-SMBus-Controller, aus den offiziellen PawnIO-Modulen) ist kein SMBus-" +
                 "Zugriff möglich. AetherRGB lädt diese Datei bewusst NICHT automatisch herunter.");
            return false;
        }

        if (!File.Exists(ModulePath))
        {
            Diag($"PawnIO-Modul nicht gefunden: {ModulePath}");
            return false;
        }

        byte[] blob;
        try
        {
            blob = File.ReadAllBytes(ModulePath);
        }
        catch (Exception ex)
        {
            Diag($"PawnIO-Modul konnte nicht gelesen werden: {ExceptionText.Describe(ex)}");
            return false;
        }

        try
        {
            pawnio_open(out _handle);
        }
        catch (DllNotFoundException)
        {
            Diag("PawnIOLib.dll konnte nicht geladen werden — PawnIO (https://pawnio.eu) ist vermutlich " +
                 "nicht installiert oder nicht im PATH/System32. AetherRGB bringt diesen Treiber nicht mit.");
            return false;
        }
        catch (Exception ex)
        {
            Diag($"PawnIO-Treiber konnte nicht geöffnet werden (fehlen Adminrechte?): {ExceptionText.Describe(ex)}");
            return false;
        }

        try
        {
            pawnio_load(_handle, blob, (IntPtr)blob.Length);
        }
        catch (Exception ex)
        {
            Diag($"PawnIO-Modul '{Path.GetFileName(ModulePath)}' konnte nicht geladen werden (passt es zum " +
                 $"Chipsatz dieses Mainboards?): {ExceptionText.Describe(ex)}");
            CloseHandleIfOpen();
            return false;
        }

        if (!TryVerifyIdentity(Diag))
        {
            CloseHandleIfOpen();
            return false;
        }

        IsOpen = true;
        return true;
    }

    /// <summary>Entspricht dem <c>ioctl_identity</c>-Aufruf in <c>i2c_smbus_pawnio::i2c_smbus_pawnio</c>
    /// (Konstruktor) — liest PCI-Vendor-/Geräte-/Subsystem-IDs des vom geladenen Modul gefundenen
    /// SMBus-Controllers und vergleicht sie gegen die ASRock-/Mainboard-SMBus-Signatur aus
    /// <c>ASRockSMBusControllerDetect.cpp</c> (<c>IF_MOBO_SMBUS</c> + <c>ASROCK_SUB_VEN</c>). Nur bei
    /// Erfolg gilt der Bus als korrekt identifiziert — PFLICHT vor jedem Schreibzugriff.</summary>
    private bool TryVerifyIdentity(Action<string> diag)
    {
        try
        {
            var inArr = new long[] { 0 };
            var outArr = new long[3];
            pawnio_execute(_handle, "ioctl_identity", inArr, (IntPtr)inArr.Length, outArr, (IntPtr)outArr.Length, out _);

            // out[2]: Bit 0-15 = pci_vendor, Bit 16-31 = pci_device, Bit 32-47 = pci_subsystem_vendor,
            // Bit 48-63 = pci_subsystem_device — exakt wie i2c_smbus_pawnio.cpp es entpackt.
            ulong packed = unchecked((ulong)outArr[2]);
            int pciVendor = (int)(packed & 0xFFFF);
            int pciDevice = (int)((packed >> 16) & 0xFFFF);
            int pciSubVendor = (int)((packed >> 32) & 0xFFFF);
            int pciSubDevice = (int)((packed >> 48) & 0xFFFF);

            string moduleName = DecodeModuleName(outArr[0]);
            diag($"PawnIO-Identität: Modul '{moduleName}', PCI {pciVendor:X4}:{pciDevice:X4}, " +
                 $"Subsystem {pciSubVendor:X4}:{pciSubDevice:X4}.");

            if (!IsKnownMoboSmBusController(pciVendor, pciDevice))
            {
                diag($"PawnIO-Identitätsprüfung fehlgeschlagen: PCI {pciVendor:X4}:{pciDevice:X4} ist kein " +
                     "bekannter Mainboard-SMBus-Controller (IF_MOBO_SMBUS) — Zugriff abgebrochen, um nicht " +
                     "versehentlich am falschen Bus zu schreiben.");
                return false;
            }

            if (pciSubVendor != ASROCK_SUB_VEN)
            {
                diag($"PawnIO-Identitätsprüfung fehlgeschlagen: Subsystem-Vendor {pciSubVendor:X4} ist nicht " +
                     $"ASRock (erwartet {ASROCK_SUB_VEN:X4}) — Zugriff abgebrochen, vermutlich kein ASRock-Board.");
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            diag($"PawnIO-Identitätsprüfung (ioctl_identity) fehlgeschlagen: {ExceptionText.Describe(ex)}");
            return false;
        }
    }

    /// <summary>Entspricht <c>IF_MOBO_SMBUS</c> aus <c>pci_ids.h</c> — akzeptiert zusätzlich Vendor 0
    /// bzw. Vendor/Device 0xFFFF/0xFFFF, weil manche PawnIO-Module keine PCI-ID zurückliefern.</summary>
    private static bool IsKnownMoboSmBusController(int vendor, int device)
    {
        if (vendor == 0) return true;
        if (vendor == 0xFFFF && device == 0xFFFF) return true;
        if (vendor == AMD_VEN && device == AMD_FCH_SMBUS_DEV) return true;
        if (vendor == INTEL_VEN && Array.IndexOf(IntelMoboSmBusDevices, device) >= 0) return true;
        return false;
    }

    private static string DecodeModuleName(long packedName)
    {
        ulong v = unchecked((ulong)packedName);
        var chars = new char[8];
        for (int i = 0; i < 8; i++)
            chars[i] = (char)((v >> (i * 8)) & 0xFF);
        return new string(chars).TrimEnd('\0');
    }

    public bool WriteQuick(byte deviceAddress)
    {
        if (!IsOpen) throw new InvalidOperationException("PawnIO-Transport ist nicht geöffnet.");
        try
        {
            var inArr = PackIn(deviceAddress, I2C_SMBUS_WRITE, 0, I2C_SMBUS_QUICK, ReadOnlySpan<byte>.Empty);
            var outArr = new long[5];
            pawnio_execute(_handle, "ioctl_smbus_xfer", inArr, (IntPtr)inArr.Length, outArr, (IntPtr)outArr.Length, out _);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public int ReadBlockData(byte deviceAddress, byte register, byte[] buffer)
    {
        if (!IsOpen) throw new InvalidOperationException("PawnIO-Transport ist nicht geöffnet.");
        try
        {
            var inArr = PackIn(deviceAddress, I2C_SMBUS_READ, register, I2C_SMBUS_BLOCK_DATA, ReadOnlySpan<byte>.Empty);
            var outArr = new long[5];
            pawnio_execute(_handle, "ioctl_smbus_xfer", inArr, (IntPtr)inArr.Length, outArr, (IntPtr)outArr.Length, out _);

            var data = UnpackData(outArr);
            int length = data[0];
            if (length > buffer.Length) length = buffer.Length;
            if (length > I2C_SMBUS_BLOCK_MAX) length = I2C_SMBUS_BLOCK_MAX;
            Array.Copy(data, 1, buffer, 0, length);
            return length;
        }
        catch
        {
            return -1;
        }
    }

    public int WriteBlockData(byte deviceAddress, byte register, ReadOnlySpan<byte> data)
    {
        if (!IsOpen) throw new InvalidOperationException("PawnIO-Transport ist nicht geöffnet.");
        try
        {
            int length = Math.Min(data.Length, I2C_SMBUS_BLOCK_MAX);
            var block = new byte[1 + I2C_SMBUS_BLOCK_MAX];
            block[0] = (byte)length;
            data[..length].CopyTo(block.AsSpan(1));

            var inArr = PackIn(deviceAddress, I2C_SMBUS_WRITE, register, I2C_SMBUS_BLOCK_DATA, block);
            var outArr = new long[5];
            pawnio_execute(_handle, "ioctl_smbus_xfer", inArr, (IntPtr)inArr.Length, outArr, (IntPtr)outArr.Length, out _);
            return length;
        }
        catch
        {
            return -1;
        }
    }

    /// <summary>Packt addr/read_write/command/size + die bis zu 40-Byte-<c>i2c_smbus_data</c>-Union
    /// (<c>block[0]</c> = Länge, <c>block[1..]</c> = Nutzdaten) in das 9-Long-Eingabe-Array von
    /// <c>ioctl_smbus_xfer</c> — exakt das Layout aus <c>i2c_smbus_pawnio::i2c_smbus_xfer</c>
    /// (<c>memcpy(&amp;in[4], data, sizeof(i2c_smbus_data))</c>).</summary>
    private static long[] PackIn(byte addr, long readWrite, byte command, long size, ReadOnlySpan<byte> blockData)
    {
        Span<byte> data = stackalloc byte[40];
        data.Clear();
        blockData[..Math.Min(blockData.Length, data.Length)].CopyTo(data);

        var result = new long[9];
        result[0] = addr;
        result[1] = readWrite;
        result[2] = command;
        result[3] = size;
        for (int i = 0; i < 5; i++)
            result[4 + i] = BitConverter.ToInt64(data.Slice(i * 8, 8));
        return result;
    }

    /// <summary>Entpackt das 5-Long-Ausgabe-Array von <c>ioctl_smbus_xfer</c> zurück in die 40-Byte-
    /// <c>i2c_smbus_data</c>-Union (Gegenstück zu <see cref="PackIn"/>).</summary>
    private static byte[] UnpackData(long[] outArr)
    {
        var data = new byte[40];
        for (int i = 0; i < 5; i++)
            BitConverter.GetBytes(outArr[i]).CopyTo(data, i * 8);
        return data;
    }

    private void CloseHandleIfOpen()
    {
        if (_handle != IntPtr.Zero)
        {
            try { pawnio_close(_handle); } catch { /* best effort beim Schließen */ }
            _handle = IntPtr.Zero;
        }
        IsOpen = false;
    }

    public void Dispose() => CloseHandleIfOpen();
}
