using System.Text.Json;

namespace AetherRGB.Core.Layout;

/// <summary>Vom Nutzer vergebene Anzeigenamen, pro Gerät+Zone — überschreibt den vom Treiber gemeldeten
/// Namen überall dort, wo das Gerät angezeigt wird. Persistiert in <c>%APPDATA%\AetherRGB\devicenames.json</c>.</summary>
public sealed class DeviceNameStore
{
    public Dictionary<string, string> Names { get; set; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AetherRGB", "devicenames.json");

    /// <summary>Überschriebener Name oder — falls nie umbenannt — null, damit der aufrufende Code auf den
    /// vom Treiber gemeldeten Namen zurückfällt.</summary>
    public string? Get(string deviceId, int zoneIndex) =>
        Names.TryGetValue(LedShapeStore.KeyFor(deviceId, zoneIndex), out var name) ? name : null;

    public void Set(string deviceId, int zoneIndex, string? name)
    {
        var key = LedShapeStore.KeyFor(deviceId, zoneIndex);
        if (string.IsNullOrWhiteSpace(name)) Names.Remove(key);
        else Names[key] = name.Trim();
    }

    public static DeviceNameStore LoadOrCreateDefault(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<DeviceNameStore>(File.ReadAllText(path), JsonOptions);
                if (loaded is not null) return loaded;
            }
        }
        catch
        {
            // Defekte Datei -> alle Geräte fallen auf den vom Treiber gemeldeten Namen zurück, App läuft weiter.
        }
        return new DeviceNameStore();
    }

    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }
}
