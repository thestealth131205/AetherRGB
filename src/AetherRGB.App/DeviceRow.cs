using AetherRGB.Core.Devices;

namespace AetherRGB.App;

/// <summary>Flache Darstellung einer einzelnen <see cref="LedZone"/> für die ListView-Bindung — eine
/// Zeile pro Anschluss/Port (RGB1, RGB2, ARGB1, Aura Mainboard, ...), nicht eine Zeile pro
/// physischem USB-Controller. Mehrere Header an einem einzigen USB-Chip (ASUS Aura, ASRock
/// Polychrome) sollen hier trotzdem einzeln auftauchen, genau wie in der Hersteller-Software.</summary>
public sealed class DeviceRow
{
    public required string Id { get; init; }
    public required int ZoneIndex { get; init; }
    public required string Name { get; init; }
    public required string Vendor { get; init; }
    public required string LedCountText { get; init; }
    public required string StatusText { get; init; }
}
