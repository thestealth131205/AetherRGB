// SPDX-License-Identifier: GPL-3.0-or-later
//
// Attribution: Framing/Ablauf 1:1 aus FanBusInterface.cpp (OpenRGB, Adam Honse, GPL-2.0-or-later)
// übernommen — siehe FanBusProtocol.cs. Diese Klasse ist die eigentliche Transportschicht
// (System.IO.Ports statt des plattformeigenen <c>serial_port</c>-Wrappers aus OpenRGB).
using System.IO.Ports;

namespace AetherRGB.Providers.FanBus;

/// <summary>Öffnet einen COM-Port und spricht das FanBus-Protokoll — ein Gerät kann je nach
/// Verdrahtung halb-duplex (TX/RX auf derselben Leitung, eigene Schreibzugriffe kommen als Echo
/// zurück) oder voll-duplex antworten; welcher Fall vorliegt, wird einmalig beim Öffnen erkannt
/// (<see cref="DetectHalfDuplex"/>), 1:1 wie im Original (<c>FanBusInterface</c>-Konstruktor).</summary>
public sealed class FanBusSerialTransport : IDisposable
{
    private SerialPort? _port;
    private bool _halfDuplex;
    private readonly List<byte> _queue = new();

    public bool IsOpen => _port is { IsOpen: true };
    public string? PortName { get; private set; }

    /// <summary>Öffnet den Port, spült alte Empfangsdaten (wie im Original) und erkennt Halb-/
    /// Vollduplex über ein einzelnes 0xFF-Byte.</summary>
    public bool TryOpen(string portName, Action<string>? log = null)
    {
        try
        {
            _port = new SerialPort(portName, FanBusProtocol.BaudRate, Parity.None, 8, StopBits.One)
            {
                ReadTimeout = 200,
                WriteTimeout = 200
            };
            _port.Open();
            PortName = portName;

            FlushReceiveBuffer();
            _halfDuplex = DetectHalfDuplex();
            log?.Invoke($"FanBus: Port {portName} geöffnet ({(_halfDuplex ? "Halb-" : "Voll-")}duplex erkannt).");
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"FanBus: Port {portName} konnte nicht geöffnet werden: {ex.Message}");
            _port = null;
            return false;
        }
    }

    /// <summary>Entspricht dem Flush-Teil im <c>FanBusInterface</c>-Konstruktor (liest leer, bis
    /// nichts mehr ankommt) — ohne das könnten Reste einer vorherigen Sitzung die erste echte
    /// Antwort verfälschen.</summary>
    private void FlushReceiveBuffer()
    {
        if (_port is null) return;
        try
        {
            _port.ReadTimeout = 20;
            var buf = new byte[6];
            while (_port.Read(buf, 0, buf.Length) > 0) { }
        }
        catch (TimeoutException) { /* erwarteter Abbruch, sobald nichts mehr ankommt */ }
        finally
        {
            if (_port is not null) _port.ReadTimeout = 200;
        }
    }

    private bool DetectHalfDuplex()
    {
        if (_port is null) return false;
        try
        {
            _port.Write(new byte[] { 0xFF }, 0, 1);
            Thread.Sleep(10);
            _port.ReadTimeout = 50;
            var buf = new byte[1];
            return _port.Read(buf, 0, 1) > 0;
        }
        catch (TimeoutException)
        {
            return false;
        }
        finally
        {
            if (_port is not null) _port.ReadTimeout = 200;
        }
    }

    /// <summary>Entspricht <c>FanBusInterface::read</c>: schickt einen 5-Byte-Leserahmen und liest
    /// je nach erkanntem Duplex-Modus 6 Byte (Echo + Antwort, letztes Byte zählt) oder 1 Byte
    /// (direkte Antwort). Gibt -1 zurück, wenn keine (vollständige) Antwort ankam — z. B. weil an
    /// dieser Geräteadresse gar nichts angeschlossen ist.</summary>
    public int Read(byte devAddr, byte intAddr)
    {
        if (_port is null) return -1;
        try
        {
            var frame = FanBusProtocol.BuildReadFrame(devAddr, intAddr);
            _port.Write(frame, 0, frame.Length);
            Thread.Sleep(10);

            if (_halfDuplex)
            {
                var buf = new byte[6];
                return ReadExact(buf, 6) ? buf[5] : -1;
            }

            var single = new byte[1];
            return ReadExact(single, 1) ? single[0] : -1;
        }
        catch (TimeoutException)
        {
            return -1;
        }
    }

    private bool ReadExact(byte[] buffer, int count)
    {
        int read = 0;
        try
        {
            while (read < count)
                read += _port!.Read(buffer, read, count - read);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    /// <summary>Entspricht <c>FanBusInterface::write</c> — ein einzelner, sofort gesendeter
    /// Schreibzugriff (für den Erkennungs-Scan; Farbupdates laufen über
    /// <see cref="QueueWrite"/>/<see cref="FlushQueue"/>, um wie im Original mehrere Register in
    /// einem Schreibvorgang zu bündeln).</summary>
    public void Write(byte devAddr, byte intAddr, byte val)
    {
        if (_port is null) return;
        var frame = FanBusProtocol.BuildWriteFrame(devAddr, intAddr, val);
        _port.Write(frame, 0, frame.Length);
    }

    /// <summary>Entspricht <c>FanBusInterface::write_queue</c>.</summary>
    public void QueueWrite(byte devAddr, byte intAddr, byte val)
        => _queue.AddRange(FanBusProtocol.BuildWriteFrame(devAddr, intAddr, val));

    /// <summary>Entspricht <c>FanBusInterface::process_queue</c> — schickt alle seit dem letzten
    /// Aufruf gesammelten Rahmen in einem einzigen seriellen Schreibvorgang.</summary>
    public void FlushQueue()
    {
        if (_port is null || _queue.Count == 0) { _queue.Clear(); return; }
        var data = _queue.ToArray();
        _queue.Clear();
        _port.Write(data, 0, data.Length);
    }

    /// <summary>Entspricht <c>FanBusInterface::DetectControllers</c>: fragt jede mögliche
    /// Geräteadresse im Bereich <see cref="FanBusProtocol.MinDeviceAddress"/>..
    /// <see cref="FanBusProtocol.MaxDeviceAddress"/> per Register 0x00 ab — jede Adresse, die
    /// antwortet (<see cref="Read"/> &gt;= 0), gilt als belegt.</summary>
    public IReadOnlyList<byte> DetectControllers()
    {
        var found = new List<byte>();
        for (int addr = FanBusProtocol.MinDeviceAddress; addr <= FanBusProtocol.MaxDeviceAddress; addr++)
        {
            if (Read((byte)addr, 0x00) >= 0)
                found.Add((byte)addr);
        }
        return found;
    }

    public void Dispose()
    {
        _port?.Dispose();
        _port = null;
    }
}
