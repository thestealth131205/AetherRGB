// SPDX-License-Identifier: GPL-3.0-or-later
//
// Attribution: siehe FanBusProtocol.cs — Geräte-Scan, Register-Layout und Rahmenbildung sind 1:1
// aus dem quelloffenen OpenRGB-Treiber (Controllers/FanBusController, Adam Honse,
// GPL-2.0-or-later) übernommen. Diese Klasse bildet nur das IDeviceProvider-Interface darüber ab.
using AetherRGB.Core.Devices;
using AetherRGB.Core.Diagnostics;

namespace AetherRGB.Providers.FanBus;

/// <summary>Direkter Treiber für den FanBus-Lüfter-/LED-Hub (TTL-Serial, 38400 Baud), ohne
/// OpenRGB. Anders als USB-HID-Geräte meldet sich ein reines TTL-Serial-Gerät nicht über eine
/// Vendor-/Produkt-ID — der COM-Port muss daher manuell angegeben werden (<see cref="ComPort"/>,
/// z. B. "COM5"). Nach dem Öffnen wird der komplette Adressbereich gescannt
/// (<see cref="FanBusSerialTransport.DetectControllers"/>); jede antwortende Adresse gilt als ein
/// eigenständiges Gerät mit <see cref="FanBusProtocol.LedCount"/> LEDs (Protokoll/Scan 1:1 aus dem
/// quelloffenen OpenRGB-Treiber übernommen). Kein SMBus-/Chipsatz-Zugriff, kein Opt-in nötig.</summary>
public sealed class FanBusDeviceProvider : IDeviceProvider, IProviderLog
{
    public string ProviderId => "fanbus";
    public bool IsConnected { get; private set; }

    /// <summary>COM-Port, an dem der FanBus-Hub hängt (z. B. "COM5") — manuell vom Nutzer
    /// eingetragen, siehe Klassenkommentar.</summary>
    public string ComPort { get; set; } = "";

    public event Action<LogLevel, string>? Log;

    private readonly FanBusSerialTransport _transport = new();
    private IReadOnlyList<byte> _deviceAddresses = Array.Empty<byte>();

    public Task ConnectAsync(CancellationToken ct = default)
    {
        void Diag(string msg) => Log?.Invoke(LogLevel.Debug, $"[fanbus] {msg}");

        if (string.IsNullOrWhiteSpace(ComPort))
        {
            IsConnected = false;
            Log?.Invoke(LogLevel.Warning, "FanBus: kein COM-Port eingetragen (Einstellungen → FanBus).");
            return Task.CompletedTask;
        }

        IsConnected = _transport.TryOpen(ComPort, Diag);
        if (!IsConnected)
        {
            Log?.Invoke(LogLevel.Warning, $"FanBus: Port {ComPort} konnte nicht geöffnet werden.");
            _deviceAddresses = Array.Empty<byte>();
            return Task.CompletedTask;
        }

        _deviceAddresses = _transport.DetectControllers();
        Log?.Invoke(LogLevel.Info, $"FanBus: {_deviceAddresses.Count} Gerät(e) auf {ComPort} gefunden.");
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<RgbDevice>> GetDevicesAsync(CancellationToken ct = default)
    {
        if (!IsConnected) return Task.FromResult<IReadOnlyList<RgbDevice>>(Array.Empty<RgbDevice>());

        var devices = _deviceAddresses.Select(addr => new RgbDevice
        {
            Id = $"{ProviderId}:{addr:X2}",
            Name = $"FanBus-Hub (Adresse 0x{addr:X2})",
            Vendor = DeviceVendor.Generic,
            Zones = new[] { new LedZone { Index = 0, Name = "LEDs", LedCount = FanBusProtocol.LedCount } },
            IsOnline = true
        }).ToArray();
        return Task.FromResult<IReadOnlyList<RgbDevice>>(devices);
    }

    public Task SetZoneColorAsync(string deviceId, int zoneIndex, RgbColor color, CancellationToken ct = default)
        => SetZoneColorsAsync(deviceId, zoneIndex, Enumerable.Repeat(color, FanBusProtocol.LedCount).ToArray(), ct);

    public Task SetZoneColorsAsync(string deviceId, int zoneIndex, IReadOnlyList<RgbColor> colors, CancellationToken ct = default)
    {
        if (!IsConnected || zoneIndex != 0 || colors.Count == 0) return Task.CompletedTask;
        if (!TryParseDeviceAddress(deviceId, out var devAddr)) return Task.CompletedTask;

        // Entspricht FanBusController::SetLEDs: alle Farbregister sammeln und in einem einzigen
        // seriellen Schreibvorgang bündeln, dann das Apply-Register setzen, 1:1 aus dem Original.
        for (int i = 0; i < FanBusProtocol.LedCount; i++)
        {
            var c = colors[Math.Min(i, colors.Count - 1)];
            _transport.QueueWrite(devAddr, FanBusProtocol.LedComponentRegister(i, 0), c.R);
            _transport.QueueWrite(devAddr, FanBusProtocol.LedComponentRegister(i, 1), c.G);
            _transport.QueueWrite(devAddr, FanBusProtocol.LedComponentRegister(i, 2), c.B);
        }
        _transport.QueueWrite(devAddr, FanBusProtocol.ApplyRegister, FanBusProtocol.ApplyValue);
        _transport.FlushQueue();
        return Task.CompletedTask;
    }

    private static bool TryParseDeviceAddress(string deviceId, out byte devAddr)
    {
        devAddr = 0;
        var idx = deviceId.LastIndexOf(':');
        if (idx < 0 || idx + 1 >= deviceId.Length) return false;
        return byte.TryParse(deviceId[(idx + 1)..], System.Globalization.NumberStyles.HexNumber, null, out devAddr);
    }

    public ValueTask DisposeAsync()
    {
        _transport.Dispose();
        return ValueTask.CompletedTask;
    }
}
