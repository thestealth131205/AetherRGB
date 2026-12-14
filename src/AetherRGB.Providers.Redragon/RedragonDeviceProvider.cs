// SPDX-License-Identifier: GPL-3.0-or-later
//
// Verbindungsaufbau (aktives Profil setzen) und Farb-/Apply-Ablauf 1:1 aus dem offiziellen,
// quelloffenen OpenRGB-Treiber übernommen:
//   Controllers/RedragonController/RedragonMouseController.cpp     (Adam Honse, 15 Mar 2020)
//   Controllers/RedragonController/RGBController_RedragonMouse.cpp (Adam Honse)
// (GPL-2.0-or-later, https://github.com/CalcProgrammer1/OpenRGB) — Übernahme zulässig, da AetherRGB
// seit dem Lizenzwechsel auf GPL-3.0-or-later steht (siehe CLAUDE.md/LICENSE).
using AetherRGB.Core.Devices;
using AetherRGB.Core.Diagnostics;

namespace AetherRGB.Providers.Redragon;

/// <summary>Direkter USB/HID-Treiber für Redragon-RGB-Mäuse, ohne OpenRGB als Zwischenschicht.
///
/// Ersetzt die vorige, selbst eingeräumt unverifizierte Implementierung (Rateversuch mit Report-ID
/// 0x08 und frei erfundenem Byte-Layout) durch das tatsächlich gegen echte Hardware verifizierte
/// Protokoll aus <see cref="RedragonHidProtocol"/>. Deckt die zwölf von OpenRGB unterstützten Modelle
/// ab (siehe <see cref="RedragonHidTransport.KnownProductIds"/>) — jede weitere Produkt-ID lässt sich
/// über <see cref="ProductIdOverride"/> manuell ansprechen.</summary>
public sealed class RedragonDeviceProvider : IDeviceProvider, IProviderLog
{
    public string ProviderId => "redragon";
    public bool IsConnected { get; private set; }

    /// <summary>Die Maus hat laut Originaltreiber genau eine ansteuerbare Zone/LED (Logo) —
    /// override bleibt aus Config-Kompatibilität erhalten, falls jemand eine abweichende Anzeige
    /// für Sync-Effekte braucht, auch wenn das Gerät selbst nur eine Farbe annimmt.</summary>
    public int LedCountOverride { get; set; } = 1;

    public int VendorIdOverride { get; set; }
    public int ProductIdOverride { get; set; }

    public event Action<LogLevel, string>? Log;

    private readonly RedragonHidTransport _transport = new();

    public Task ConnectAsync(CancellationToken ct = default)
    {
        _transport.VendorIdOverride = VendorIdOverride;
        _transport.ProductIdOverride = ProductIdOverride;
        IsConnected = _transport.TryOpen(msg => Log?.Invoke(LogLevel.Info, msg));

        if (IsConnected)
        {
            void Diag(string msg) => Log?.Invoke(LogLevel.Debug, $"[redragon] {msg}");
            // Original-Konstruktor wählt Profil 0 als aktives Profil, bevor irgendetwas anderes gesendet wird.
            _transport.WriteFeatureReport(RedragonHidProtocol.BuildSelectActiveProfilePacket(), Diag);
            _transport.WriteFeatureReport(RedragonHidProtocol.BuildApplyPacket(), Diag);
        }
        else
        {
            Log?.Invoke(LogLevel.Warning, "Redragon: kein bekanntes HID-Gerät gefunden. " +
                        "Bekannte Geräte unter dieser Vendor-ID zur Diagnose: " +
                        string.Join(" | ", RedragonHidTransport.DumpDiscoveredDevices(
                            VendorIdOverride > 0 ? VendorIdOverride : RedragonHidTransport.RedragonVendorId)));
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<RgbDevice>> GetDevicesAsync(CancellationToken ct = default)
    {
        if (!IsConnected || _transport.Device is null)
            return Task.FromResult<IReadOnlyList<RgbDevice>>(Array.Empty<RgbDevice>());

        string model = RedragonHidTransport.KnownProductIds
            .FirstOrDefault(kv => kv.Value == _transport.Device.ProductID).Key ?? "unbekanntes Modell";

        var device = new RgbDevice
        {
            Id = $"{ProviderId}:mouse",
            Name = $"Redragon {model}",
            Vendor = DeviceVendor.Generic,
            Zones = new[]
            {
                new LedZone { Index = 0, Name = "Logo", LedCount = LedCountOverride }
            },
            IsOnline = true
        };
        return Task.FromResult<IReadOnlyList<RgbDevice>>(new[] { device });
    }

    public Task SetZoneColorAsync(string deviceId, int zoneIndex, RgbColor color, CancellationToken ct = default)
    {
        if (!IsConnected) return Task.CompletedTask;
        void Diag(string msg) => Log?.Invoke(LogLevel.Debug, $"[redragon] {msg}");

        _transport.WriteFeatureReport(RedragonHidProtocol.BuildSetColorPacket(color.R, color.G, color.B), Diag);
        _transport.WriteFeatureReport(RedragonHidProtocol.BuildApplyPacket(), Diag);
        return Task.CompletedTask;
    }

    public Task SetZoneColorsAsync(string deviceId, int zoneIndex, IReadOnlyList<RgbColor> colors, CancellationToken ct = default)
    {
        if (!IsConnected || colors.Count == 0) return Task.CompletedTask;

        // Die einzige Zone ist eine Sammel-LED ohne Pro-Pixel-Ansteuerung — Mittelwert der Effektfarben,
        // genauso wie bei anderen Providern ohne echte Einzel-LED-Unterstützung.
        int r = 0, g = 0, b = 0;
        foreach (var c in colors) { r += c.R; g += c.G; b += c.B; }
        var mean = new RgbColor((byte)(r / colors.Count), (byte)(g / colors.Count), (byte)(b / colors.Count));
        return SetZoneColorAsync(deviceId, zoneIndex, mean, ct);
    }

    /// <summary>Sendet eine auffällige Testfarbe (Magenta) im statischen Modus — nützlich, um auf
    /// echter Hardware zu bestätigen, dass das richtige HID-Interface getroffen wurde, bevor ein
    /// voller Effekt läuft. Anders als vor dem Protokoll-Austausch ist das Byte-Layout selbst jetzt
    /// verifiziert; was noch zu prüfen bleibt, ist nur, ob das jeweilige Modell in
    /// <see cref="RedragonHidTransport.KnownProductIds"/> steht bzw. der manuelle Override stimmt.</summary>
    public Task<bool> RunSafeColorTestAsync(CancellationToken ct = default)
    {
        if (!IsConnected) return Task.FromResult(false);
        void Diag(string msg) => Log?.Invoke(LogLevel.Debug, $"[redragon] {msg}");

        bool sent = _transport.WriteFeatureReport(RedragonHidProtocol.BuildSetModeWithColorPacket(
            RedragonHidProtocol.Mode.Static, 0, 255, 0, 255), Diag);
        if (sent) sent = _transport.WriteFeatureReport(RedragonHidProtocol.BuildApplyPacket(), Diag);

        Log?.Invoke(sent ? LogLevel.Info : LogLevel.Error, sent
            ? "Testreport (Magenta, statischer Modus) gesendet — bitte prüfen, ob sich an der Maus etwas verändert hat."
            : "Testreport konnte nicht gesendet werden — Details siehe Log-Zeilen direkt darüber.");
        return Task.FromResult(sent);
    }

    public ValueTask DisposeAsync()
    {
        _transport.Dispose();
        return ValueTask.CompletedTask;
    }
}
