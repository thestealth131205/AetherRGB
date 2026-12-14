// SPDX-License-Identifier: GPL-3.0-or-later
using AetherRGB.Core.Devices;
using AetherRGB.Core.Diagnostics;

namespace AetherRGB.Providers.AsRockSmbus;

/// <summary>Provider für ASRock-Polychrome-v2-Mainboards über direkten SMBus-Zugriff auf den
/// Chipsatz (Protokoll siehe <see cref="AsRockPolychromeV2SmBusProtocol"/>), ohne OpenRGB.
///
/// EXPERIMENTELL / UNGETESTET / RISIKO FÜR HARDWARE-SCHÄDEN: Dies ist der einzige SMBus/I2C-Low-
/// Level-Controller unter AetherRGBs direkt portierten Protokollen — anders als reine USB-HID-
/// Controller teilt sich SMBus den Bus mit anderen Teilnehmern (RAM-SPD-EEPROMs, Hardware-
/// Sensoren). AetherRGB hat dafür KEINE eigene Testhardware. Deshalb:
///   - Dieser Provider wird NUR registriert, wenn der Nutzer ihn aktiv einschaltet
///     (<c>AsRockSmbusConfig.Enabled</c>, Standard: <c>false</c>) — siehe MainWindow-Wiring.
///   - Der eigentliche Transport (<see cref="PawnIoSmBusTransport"/>) bindet den PawnIO-Kernel-
///     Treiber inzwischen real an (PCI-Identitätsprüfung inklusive) — aber UNGETESTET, weil AetherRGB
///     dafür keine eigene Hardware hat (siehe dessen Klassenkommentar). Braucht zusätzlich ein vom
///     Nutzer manuell ausgewähltes PawnIO-Chipsatz-Modul (<c>AsRockSmbusConfig.ModulePath</c>) und
///     eine ausdrückliche Risikobestätigung vor dem ersten echten Verbindungsversuch
///     (<see cref="ConfirmRealAccess"/>).
///   - Jede sichtbare UI-Stelle dafür muss als "ungetestet / experimentell / Risiko für Hardware-
///     Schäden" gekennzeichnet sein (siehe MainWindow.xaml, Karte "ASRock Polychrome v2 SMBus").</summary>
public sealed class AsRockSmbusDeviceProvider : IDeviceProvider, IProviderLog
{
    public string ProviderId => "asrocksmbus";
    public bool IsConnected { get; private set; }

    public event Action<LogLevel, string>? Log;

    private readonly ISmBusTransport _bus;
    private byte[] _zoneLedCounts = new byte[AsRockPolychromeV2SmBusProtocol.ZoneCount];
    private readonly List<(PolychromeV2Zone Zone, int LedCount)> _zones = new();
    private string? _firmwareVersion;

    public AsRockSmbusDeviceProvider(string modulePath = "") : this(new PawnIoSmBusTransport { ModulePath = modulePath })
    {
    }

    /// <summary>Für Tests mit einem simulierten Bus — Produktionscode nutzt immer den
    /// <see cref="PawnIoSmBusTransport"/>-Konstruktor oben.</summary>
    public AsRockSmbusDeviceProvider(ISmBusTransport bus)
    {
        _bus = bus;
    }

    /// <summary>Muss vor dem ERSTEN tatsächlichen Verbindungsversuch mit echtem PawnIO-Treiberzugriff
    /// (nicht nur beim Aktivieren der Checkbox) <c>true</c> liefern, sonst bricht
    /// <see cref="ConnectAsync"/> ab, ohne den Treiber überhaupt zu öffnen. Wird genau einmal pro
    /// Provider-Instanz abgefragt (nicht bei jedem erneuten "Geräte suchen") — <c>null</c> (z. B. in
    /// Tests mit einem simulierten Bus) überspringt die Abfrage ersatzlos.</summary>
    public Func<bool>? ConfirmRealAccess { get; set; }

    private bool? _riskConfirmed;

    public Task ConnectAsync(CancellationToken ct = default)
    {
        void Diag(string msg) => Log?.Invoke(LogLevel.Debug, $"[asrocksmbus] {msg}");

        Log?.Invoke(LogLevel.Warning,
            "ASRock-SMBus: EXPERIMENTELLER, ungetesteter Chipsatz-Zugriff ohne eigene Testhardware — " +
            "siehe CLAUDE.md/Projektdoku. Nur fortfahren, wenn das bewusst gewünscht ist.");

        IsConnected = false;
        _zones.Clear();

        if (_bus is PawnIoSmBusTransport pawnIo)
        {
            // Risikobestätigung gilt pro Provider-Instanz genau einmal — erst danach darf überhaupt
            // ein echter PawnIO-Treiber-Handle geöffnet werden (siehe ConfirmRealAccess-Dokumentation).
            if (_riskConfirmed is null && ConfirmRealAccess is not null)
                _riskConfirmed = ConfirmRealAccess();

            if (_riskConfirmed == false)
            {
                Diag("Verbindungsaufbau abgebrochen — Risikobestätigung für echten PawnIO-Treiberzugriff wurde nicht erteilt.");
                return Task.CompletedTask;
            }

            if (!pawnIo.TryOpen(Diag))
                return Task.CompletedTask;
        }

        if (!_bus.IsOpen)
        {
            Diag("SMBus-Transport ist nicht geöffnet.");
            return Task.CompletedTask;
        }

        try
        {
            if (!AsRockPolychromeV2SmBusProtocol.ProbeDevicePresent(_bus))
            {
                Diag($"Kein Gerät an SMBus-Adresse 0x{AsRockPolychromeV2SmBusProtocol.SmBusAddress:X2} gefunden.");
                return Task.CompletedTask;
            }

            if (!AsRockPolychromeV2SmBusProtocol.TryReadFirmwareVersion(_bus, out var rawVersion, out var boardType))
            {
                Diag("Firmware-Version konnte nicht gelesen werden — vermutlich kein ASRock-Gerät an dieser Adresse.");
                return Task.CompletedTask;
            }

            if (boardType != AsRockBoardType.PolychromeV2)
            {
                Diag($"Gerät an 0x{AsRockPolychromeV2SmBusProtocol.SmBusAddress:X2} ist kein Polychrome-v2-Controller " +
                     $"(Typ-Byte 0x{(byte)boardType:X2}) — ASR-RGB/Polychrome-v1 sind hier nicht portiert.");
                return Task.CompletedTask;
            }

            _firmwareVersion = AsRockPolychromeV2SmBusProtocol.FormatFirmwareVersion(rawVersion);
            _zoneLedCounts = AsRockPolychromeV2SmBusProtocol.ReadZoneLedCounts(_bus);

            for (int i = 0; i < AsRockPolychromeV2SmBusProtocol.ZoneCount; i++)
            {
                var zone = (PolychromeV2Zone)i;
                int count = zone == PolychromeV2Zone.Addressable
                    ? (_zoneLedCounts[i] > 0 ? 1 : 0) // nur 1 Proxy-LED je Original (kein Pro-LED-ARGB möglich)
                    : _zoneLedCounts[i];
                if (count > 0)
                    _zones.Add((zone, count));
            }

            // Direct-artiger Modus für die eigene Effekt-Engine, einmalig beim Verbinden gesetzt —
            // entspricht DeviceUpdateMode() im Original, das SetMode vor jedem Farb-Update aufruft;
            // AetherRGB braucht das nur einmal, weil es ausschließlich den Static-Modus nutzt.
            AsRockPolychromeV2SmBusProtocol.SetMode(_bus, PolychromeV2Mode.Static, 0);

            IsConnected = true;
            Log?.Invoke(LogLevel.Info, $"ASRock-SMBus: verbunden (Polychrome v2, Firmware {_firmwareVersion}, {_zones.Count} Zone(n)).");
        }
        catch (Exception ex)
        {
            Log?.Invoke(LogLevel.Error, $"ASRock-SMBus: Verbindungsaufbau fehlgeschlagen: {ExceptionText.Describe(ex)}");
            IsConnected = false;
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<RgbDevice>> GetDevicesAsync(CancellationToken ct = default)
    {
        if (!IsConnected || _zones.Count == 0)
            return Task.FromResult<IReadOnlyList<RgbDevice>>(Array.Empty<RgbDevice>());

        var zones = new List<LedZone>();
        for (int i = 0; i < _zones.Count; i++)
        {
            var (zone, count) = _zones[i];
            zones.Add(new LedZone { Index = i, Name = AsRockPolychromeV2SmBusProtocol.ZoneName(zone), LedCount = count });
        }

        var device = new RgbDevice
        {
            Id = $"{ProviderId}:device",
            Name = $"ASRock Polychrome v2 SMBus (Firmware {_firmwareVersion})",
            Vendor = DeviceVendor.AsRockPolychrome,
            Zones = zones,
            IsOnline = true
        };
        return Task.FromResult<IReadOnlyList<RgbDevice>>(new[] { device });
    }

    /// <summary>Globaler LED-Index innerhalb der flachen LED-Liste des Controllers, wie sie das
    /// Original in <c>RGBController_ASRockPolychromeV2SMBus::SetupZones</c> aufbaut (alle LEDs aller
    /// Zonen hintereinander) — Grundlage für <c>SetColorsAndSpeed(led, …)</c>. Für den Addressable-
    /// Header liefert das Original stattdessen den festen Override-Wert 0x19
    /// (<see cref="AsRockPolychromeV2SmBusProtocol.AddressableLedSelectValue"/>).</summary>
    private byte GlobalLedIndex(int zoneIndex, int ledInZone)
    {
        var (zone, _) = _zones[zoneIndex];
        if (zone == PolychromeV2Zone.Addressable)
            return AsRockPolychromeV2SmBusProtocol.AddressableLedSelectValue;

        int offset = 0;
        for (int i = 0; i < zoneIndex; i++)
            offset += _zones[i].LedCount;
        return (byte)(offset + ledInZone);
    }

    public Task SetZoneColorAsync(string deviceId, int zoneIndex, RgbColor color, CancellationToken ct = default)
    {
        if (!IsConnected || zoneIndex < 0 || zoneIndex >= _zones.Count) return Task.CompletedTask;

        var (_, count) = _zones[zoneIndex];
        for (int led = 0; led < count; led++)
        {
            AsRockPolychromeV2SmBusProtocol.SetColorsAndSpeed(
                _bus, PolychromeV2Mode.Static, GlobalLedIndex(zoneIndex, led), color.R, color.G, color.B, 0);
        }
        return Task.CompletedTask;
    }

    public Task SetZoneColorsAsync(string deviceId, int zoneIndex, IReadOnlyList<RgbColor> colors, CancellationToken ct = default)
    {
        if (!IsConnected || zoneIndex < 0 || zoneIndex >= _zones.Count || colors.Count == 0) return Task.CompletedTask;

        var (_, count) = _zones[zoneIndex];
        int n = Math.Min(count, colors.Count);
        for (int led = 0; led < n; led++)
        {
            var c = colors[led];
            AsRockPolychromeV2SmBusProtocol.SetColorsAndSpeed(
                _bus, PolychromeV2Mode.Static, GlobalLedIndex(zoneIndex, led), c.R, c.G, c.B, 0);
        }
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _bus.Dispose();
        IsConnected = false;
        return ValueTask.CompletedTask;
    }
}
