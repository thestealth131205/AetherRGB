using AetherRGB.Core.Devices;
using AetherRGB.Core.Diagnostics;
using HidSharp;

namespace AetherRGB.Providers.PreyonLongClaw;

/// <summary>Vorbereiteter, aber noch nicht fertiger Provider für die PREYON-Long-Claw-Tastatur.
///
/// Solange <see cref="PreyonLongClawProtocol.ProtocolKnown"/> false ist, kann dieser Provider das Gerät
/// nur FINDEN und dazu diagnostisch loggen (alle HID-Interfaces der angegebenen Vendor-ID) — er steuert
/// noch keine LEDs an. Das ist bewusst so: lieber klar "noch nicht implementiert" melden, als ein
/// geratenes Byte-Layout senden, das im schlechtesten Fall die Tastatur in einen falschen Zustand bringt.
///
/// Sobald Vendor-/Produkt-ID und Protokoll bekannt sind (siehe <see cref="PreyonLongClawProtocol"/>),
/// wird dieser Provider um die eigentliche Sende-Logik ergänzt — Gerüst und Einbindung in
/// MainWindow/AppConfig/DetectableProviders stehen schon.</summary>
public sealed class PreyonLongClawDeviceProvider : IDeviceProvider, IProviderLog
{
    public string ProviderId => "preyonlongclaw";
    public bool IsConnected { get; private set; }
    public event Action<LogLevel, string>? Log;

    /// <summary>Solange die echte Vendor-ID unbekannt ist (0), muss hier probeweise ein Wert eingetragen
    /// werden (Geräte-Manager → Eigenschaften → Details → Hardware-IDs, "VID_xxxx&amp;PID_xxxx").</summary>
    public int VendorIdOverride { get; set; }
    public int ProductIdOverride { get; set; }

    private HidStream? _stream;

    public Task ConnectAsync(CancellationToken ct = default)
    {
        Close();
        int vendorId = VendorIdOverride > 0 ? VendorIdOverride : PreyonLongClawProtocol.VendorId;
        if (vendorId <= 0)
        {
            IsConnected = false;
            Log?.Invoke(LogLevel.Warning,
                "PREYON Long Claw: Vendor-ID noch unbekannt. Bitte Hardware-ID aus dem Geräte-Manager " +
                "(Details → Hardware-IDs, \"VID_xxxx&PID_xxxx\") in den Einstellungen als Override eintragen.");
            return Task.CompletedTask;
        }

        var candidates = DeviceList.Local.GetHidDevices(vendorID: vendorId).ToList();
        if (ProductIdOverride > 0) candidates = candidates.Where(d => d.ProductID == ProductIdOverride).ToList();

        if (candidates.Count == 0)
        {
            IsConnected = false;
            Log?.Invoke(LogLevel.Warning, $"PREYON Long Claw: kein HID-Gerät unter Vendor-ID 0x{vendorId:X4} gefunden" +
                        (ProductIdOverride > 0 ? $" (Produkt-ID-Filter 0x{ProductIdOverride:X4})." : "."));
            return Task.CompletedTask;
        }

        // Diagnose: alle gefundenen Interfaces loggen, damit sich daraus das richtige (Report-Länge,
        // Produkt-ID) für die spätere Protokoll-Implementierung ablesen lässt.
        foreach (var d in candidates)
            Log?.Invoke(LogLevel.Info, $"PREYON Long Claw: gefunden VID=0x{d.VendorID:X4} PID=0x{d.ProductID:X4} " +
                        $"Produkt='{d.GetProductName()}' Path={d.DevicePath} " +
                        $"MaxFeature={d.GetMaxFeatureReportLength()} MaxOutput={d.GetMaxOutputReportLength()}");

        // TODO sobald das Protokoll feststeht (PreyonLongClawProtocol.ProtocolKnown = true): hier
        // candidates[0].TryOpen(out _stream) aufrufen und IsConnected = true setzen, statt wie jetzt
        // nur zu melden, dass die Ansteuerung noch fehlt.
        IsConnected = false;
        Log?.Invoke(LogLevel.Warning, "PREYON Long Claw: Gerät gefunden, aber das Ansteuerungsprotokoll " +
                    "ist noch nicht implementiert — siehe PreyonLongClawProtocol.cs. Keine Beleuchtung möglich.");
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<RgbDevice>> GetDevicesAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<RgbDevice>>(Array.Empty<RgbDevice>());

    public Task SetZoneColorAsync(string deviceId, int zoneIndex, RgbColor color, CancellationToken ct = default)
        => Task.CompletedTask;

    public Task SetZoneColorsAsync(string deviceId, int zoneIndex, IReadOnlyList<RgbColor> colors, CancellationToken ct = default)
        => Task.CompletedTask;

    private void Close()
    {
        _stream?.Dispose(); _stream = null;
    }

    public ValueTask DisposeAsync()
    {
        Close();
        return ValueTask.CompletedTask;
    }
}
