using AetherRGB.Core.Devices;
using AetherRGB.Core.Diagnostics;

namespace AetherRGB.Providers.MsiMonitor;

/// <summary>Direkter USB/HID-Treiber für MSI-Gaming-Monitore (RGB-Beleuchtung auf der Rückseite),
/// ohne OpenRGB. Fragt beim Verbinden die Layout-Version ab und wählt automatisch zwischen dem
/// neueren 0x72- und dem älteren 0x71-Puffer-Layout (siehe <see cref="MsiMonitorProtocol"/>). Nur
/// Direct-Modus — geräteinterne Effekte sind bewusst nicht nachgebaut.</summary>
public sealed class MsiMonitorDeviceProvider : IDeviceProvider, IProviderLog
{
    public string ProviderId => "msimonitor";
    public bool IsConnected { get; private set; }

    public event Action<LogLevel, string>? Log;

    private readonly MsiMonitorHidTransport _transport = new();
    private int _ledCount = 9;
    private bool _useMode72;
    private bool _reverseOrder;

    public Task ConnectAsync(CancellationToken ct = default)
    {
        void Diag(string msg) => Log?.Invoke(LogLevel.Debug, $"[msimonitor] {msg}");

        IsConnected = _transport.TryOpen(Diag);
        if (!IsConnected)
        {
            Log?.Invoke(LogLevel.Warning, "MSI-Monitor: kein passendes HID-Gerät gefunden oder Öffnen fehlgeschlagen.");
            return Task.CompletedTask;
        }

        var version = _transport.QueryLayoutVersion(Diag);
        var layout = MsiMonitorProtocol.FindMode72Layout(version);
        if (layout is not null)
        {
            _useMode72 = true;
            _ledCount = layout.LedCount;
            _reverseOrder = layout.Direction == MsiMonitorProtocol.FillDirection.RightToLeft;
            Log?.Invoke(LogLevel.Info, $"MSI-Monitor: Layout-Version {version} erkannt, {_ledCount} LEDs (0x72-Puffer)." +
                (version == 34 ? "" : " ACHTUNG: nur Version 34 (MPG 322URX) ist an echter Hardware verifiziert — dieses Modell ist vom Hersteller-Layout abgeleitet, nicht einzeln getestet."));
        }
        else
        {
            _useMode72 = false;
            _ledCount = 9;
            Log?.Invoke(LogLevel.Info, $"MSI-Monitor: Layout-Version {version} nicht in der 0x72-Tabelle — verwende das ältere 0x71-Puffer-Layout (fest 9 LEDs).");
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<RgbDevice>> GetDevicesAsync(CancellationToken ct = default)
    {
        if (!IsConnected) return Task.FromResult<IReadOnlyList<RgbDevice>>(Array.Empty<RgbDevice>());

        var device = new RgbDevice
        {
            Id = $"{ProviderId}:monitor",
            Name = "MSI Gaming Monitor (RGB-Beleuchtung)",
            Vendor = DeviceVendor.Generic,
            Zones = new[] { new LedZone { Index = 0, Name = "Rückseite", LedCount = _ledCount } },
            IsOnline = true
        };
        return Task.FromResult<IReadOnlyList<RgbDevice>>(new[] { device });
    }

    public Task SetZoneColorAsync(string deviceId, int zoneIndex, RgbColor color, CancellationToken ct = default)
        => SetZoneColorsAsync(deviceId, zoneIndex, Enumerable.Repeat(color, _ledCount).ToArray(), ct);

    public Task SetZoneColorsAsync(string deviceId, int zoneIndex, IReadOnlyList<RgbColor> colors, CancellationToken ct = default)
    {
        if (!IsConnected || zoneIndex != 0 || colors.Count == 0) return Task.CompletedTask;
        void Diag(string msg) => Log?.Invoke(LogLevel.Debug, $"[msimonitor] {msg}");

        var report = _useMode72
            ? MsiMonitorProtocol.BuildMode72DirectReport(colors, _reverseOrder)
            : MsiMonitorProtocol.BuildLegacyDirectReport(colors.Take(9).ToList());
        _transport.SendFeatureReport(report, Diag);
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _transport.Dispose();
        return ValueTask.CompletedTask;
    }
}
