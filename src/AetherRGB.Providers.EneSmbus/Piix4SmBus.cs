// SPDX-License-Identifier: GPL-3.0-or-later
//
// SMBus-Host-Treiber für den AMD-FCH-SMBus-Controller (PCI 1022:790B, PIIX4-kompatibel).
// Register-Offsets, Transaktionsgrößen, Ablauf von piix4_access() und das Warten auf
// (SMBHSTSTS & 0x03) == 0x02 in piix4_transaction() sind 1:1 portiert aus OpenRGB:
//   i2c_smbus/MacOS/i2c_smbus_piix4.cpp / .h   (Adam Honse alias CalcProgrammer1 u. a., GPL-2.0-or-later,
//                                               "Logic adapted from piix4_access()/piix4_transaction()
//                                                in i2c-piix4.c" aus dem Linux-Kernel)
// Die frühere Windows-Variante derselben Datei (inpoutx64 statt macOS-Portzugriff) ist in OpenRGB
// inzwischen durch PawnIO ersetzt; die Registerlogik ist identisch.
//
// Am Zielrechner (MSI MPG B550 Gaming Plus) am 2026-12-20 gegen echte Hardware geprüft: Port 0x0B00,
// SPD 0x52/0x53, ENE-RGB-Controller der G.Skill-Riegel auf 0x70 (siehe EneDramDeviceProvider).
namespace AetherRGB.Providers.EneSmbus;

public sealed class Piix4SmBus : IDisposable
{
    /// <summary>Basis-Port des primären FCH-SMBus (Port 0, an dem DIMMs hängen). 0x0B20 ist der
    /// Hilfsport — dort war am Zielrechner nichts angeschlossen.</summary>
    public const ushort PrimaryBase = 0x0B00;

    /// <summary>Gleicher Mutex-Name wie in OpenRGB, HWiNFO, AIDA64 u. a. — wer ihn respektiert, kommt
    /// AetherRGB auf dem Bus nicht in die Quere.</summary>
    public const string GlobalMutexName = @"Global\Access_SMBUS.HTP.Method";

    private const int SmbHstSts = 0, SmbHstCnt = 2, SmbHstCmd = 3, SmbHstAdd = 4, SmbHstDat0 = 5, SmbHstDat1 = 6, SmbBlkDat = 7;
    private const byte Piix4Byte = 0x04, Piix4ByteData = 0x08, Piix4WordData = 0x0C, Piix4BlockData = 0x14;
    public const int BlockMax = 32;

    // Rückgabecodes (wie -errno in OpenRGB, nur als eigene Konstanten)
    public const int Ok = 0, ErrBusy = -16, ErrTimeout = -110, ErrIo = -5, ErrNack = -6, ErrInvalid = -22;

    private readonly IPortIo _io;
    private readonly ushort _base;
    private readonly Mutex _mutex;

    public Piix4SmBus(IPortIo io, ushort baseAddress = PrimaryBase)
    {
        _io = io;
        _base = baseAddress;
        _mutex = new Mutex(false, GlobalMutexName);
    }

    /// <summary>Ist an der Basisadresse überhaupt ein SMBus-Host? (Ein nicht belegter I/O-Bereich
    /// liest sich als 0xFF.)</summary>
    public bool IsPresent() => !(In(SmbHstSts) == 0xFF && In(SmbHstCnt) == 0xFF);

    /// <summary>Hält den systemweiten SMBus-Mutex für eine zusammenhängende Folge von Transaktionen
    /// (z. B. ENE-Registerzeiger setzen + Wert lesen). Wirft <see cref="TimeoutException"/>, wenn ein
    /// anderes Programm den Bus länger blockiert.</summary>
    public IDisposable Lock(int timeoutMs = 500)
    {
        try
        {
            if (!_mutex.WaitOne(timeoutMs))
                throw new TimeoutException("SMBus ist von einem anderen Programm belegt (Mutex " + GlobalMutexName + ").");
        }
        catch (AbandonedMutexException)
        {
            // Vorbesitzer ist abgestürzt — der Mutex gehört jetzt uns, Bus ist frei.
        }
        return new Releaser(_mutex);
    }

    private sealed class Releaser(Mutex m) : IDisposable
    {
        private Mutex? _m = m;
        public void Dispose() { _m?.ReleaseMutex(); _m = null; }
    }

    // ===== i2c_smbus-API (Aufrufer hält Lock()) =====

    /// <summary>I2C_SMBUS_BYTE lesen (ohne Befehlsbyte) — so prüft OpenRGB, ob auf 0x77 noch nicht
    /// umadressierte ENE-DRAM-Controller sitzen.</summary>
    public int ReadByte(byte addr)
    {
        int r = Prepare(addr, read: true);
        if (r < 0) return r;
        r = Execute(Piix4Byte);
        return r < 0 ? r : In(SmbHstDat0);
    }

    public int ReadByteData(byte addr, byte command)
    {
        int r = Prepare(addr, read: true);
        if (r < 0) return r;
        Out(SmbHstCmd, command);
        r = Execute(Piix4ByteData);
        return r < 0 ? r : In(SmbHstDat0);
    }

    public int WriteByteData(byte addr, byte command, byte value)
    {
        int r = Prepare(addr, read: false);
        if (r < 0) return r;
        Out(SmbHstCmd, command);
        Out(SmbHstDat0, value);
        return Execute(Piix4ByteData);
    }

    public int WriteWordData(byte addr, byte command, ushort value)
    {
        int r = Prepare(addr, read: false);
        if (r < 0) return r;
        Out(SmbHstCmd, command);
        Out(SmbHstDat0, (byte)(value & 0xFF));
        Out(SmbHstDat1, (byte)(value >> 8));
        return Execute(Piix4WordData);
    }

    public int WriteBlockData(byte addr, byte command, ReadOnlySpan<byte> data)
    {
        if (data.Length == 0 || data.Length > BlockMax) return ErrInvalid;
        int r = Prepare(addr, read: false);
        if (r < 0) return r;
        Out(SmbHstCmd, command);
        Out(SmbHstDat0, (byte)data.Length);
        In(SmbHstCnt); // setzt den Index des Block-Puffers zurück
        foreach (var b in data) Out(SmbBlkDat, b);
        return Execute(Piix4BlockData);
    }

    // ===== piix4_access / piix4_transaction =====

    /// <summary>Host bereit machen und Adresse setzen (Anfang von piix4_access).</summary>
    private int Prepare(byte addr, bool read)
    {
        int status = In(SmbHstSts);
        if (status != 0x00)
        {
            Out(SmbHstSts, (byte)status);
            if (In(SmbHstSts) != 0x00) return ErrBusy;
        }
        Out(SmbHstAdd, (byte)((addr << 1) | (read ? 1 : 0)));
        return Ok;
    }

    private int Execute(byte size)
    {
        Out(SmbHstCnt, (byte)(size & 0x1C));
        Out(SmbHstCnt, (byte)(In(SmbHstCnt) | 0x40)); // Start (Bit 6)

        // Auf "Host Completion" (Bit 1) bei nicht mehr gesetztem "Host Busy" (Bit 0) warten —
        // aktiv, mit 500 ms Obergrenze, wie in OpenRGB (ohne delay_timer).
        long deadline = Environment.TickCount64 + 500;
        int status;
        do status = In(SmbHstSts);
        while ((status & 0x03) != 0x02 && Environment.TickCount64 < deadline);
        status = In(SmbHstSts);

        int result = Ok;
        if ((status & 0x01) != 0) result = ErrTimeout;
        if ((status & 0x10) != 0) result = ErrIo;   // Failed
        if ((status & 0x08) != 0) result = ErrIo;   // Bus-Kollision
        if ((status & 0x04) != 0) result = ErrNack; // Gerät antwortet nicht

        status = In(SmbHstSts);
        if (status != 0x00) Out(SmbHstSts, (byte)status);
        return result;
    }

    private byte In(int offset) => _io.In((ushort)(_base + offset));
    private void Out(int offset, byte value) => _io.Out((ushort)(_base + offset), value);

    public void Dispose() => _mutex.Dispose();
}
