using System.Text.Json;

namespace AetherRGB.Providers.ZuoyaX51;

public sealed class ZuoyaEffectSetting
{
    public int Speed { get; set; } = 3;
    public int Brightness { get; set; } = 5;
    public int ColorIndex { get; set; }
    public bool Colorful { get; set; } = true;
    public bool Reverse { get; set; }
}

/// <summary>Belegung einer Taste. Kind: Standard | Deaktiviert | Taste | Medien | Makro.</summary>
public sealed class ZuoyaAssignment
{
    public string Kind { get; set; } = "Standard";
    public int Vk { get; set; }
    public int Mods { get; set; }
    public int Usage { get; set; }
    public int MacroIndex { get; set; }
    /// <summary>0 = n-mal, 1 = solange gehalten, 2 = bis andere Taste.</summary>
    public int MacroMode { get; set; }
}

public sealed class ZuoyaProfile
{
    public string Name { get; set; } = "Profil";
    public int Mode { get; set; }
    public int Group { get; set; }
    /// <summary>Ein Eintrag je Effekt 0–13 (Index 14 = Einzeltasten hat keine eigenen Werte).</summary>
    public List<ZuoyaEffectSetting> Effects { get; set; } = Enumerable.Range(0, 15).Select(_ => new ZuoyaEffectSetting()).ToList();
    /// <summary>Je Farbgruppe 0–4: Tasten-Nr. aus <see cref="ZuoyaX51Layout"/> → Hex-Farbe.</summary>
    public List<Dictionary<int, string>> KeyColors { get; set; } = Enumerable.Range(0, ZuoyaX51Protocol.Groups).Select(_ => new Dictionary<int, string>()).ToList();
    public Dictionary<int, ZuoyaAssignment> Assignments { get; set; } = new();
    /// <summary>Profil automatisch aktivieren, solange dieses Programm läuft (z. B. "game.exe").</summary>
    public string LinkedProgram { get; set; } = "";
    public List<string> Palette { get; set; } = ZuoyaX51Protocol.BasicColors.ToList();

    public void Normalize()
    {
        while (Effects.Count < 15) Effects.Add(new ZuoyaEffectSetting());
        while (KeyColors.Count < ZuoyaX51Protocol.Groups) KeyColors.Add(new Dictionary<int, string>());
        while (Palette.Count < 7) Palette.Add("FFFFFF");
        Mode = Math.Clamp(Mode, 0, ZuoyaX51Protocol.CustomMode);
        Group = Math.Clamp(Group, 0, ZuoyaX51Protocol.Groups - 1);
    }
}

public sealed class ZuoyaMacroStep
{
    public int Vk { get; set; }
    public bool Down { get; set; }
    public int DelayMs { get; set; } = 30;
}

public sealed class ZuoyaMacro
{
    public string Name { get; set; } = "Makro";
    public int Repeat { get; set; } = 1;
    public List<ZuoyaMacroStep> Steps { get; set; } = new();

    public byte[] Encode() => ZuoyaX51Protocol.EncodeMacro(Repeat, Steps.Select(s => ((byte)s.Vk, s.Down, s.DelayMs)));
}

/// <summary>Gespeicherte Tastatur-Einstellungen (Profile, Makros) – %APPDATA%\AetherRGB\zuoyax51.json.</summary>
public sealed class ZuoyaStore
{
    public List<ZuoyaProfile> Profiles { get; set; } = new();
    public int Active { get; set; }
    public List<ZuoyaMacro> Macros { get; set; } = new();
    public bool SendUnlock { get; set; } = true;
    public bool SwapSpeedBrightness { get; set; }
    /// <summary>Belegung, wie sie beim ersten Lesen in der Tastatur stand (für „Standard“).</summary>
    public uint[]? FactoryKeymap { get; set; }

    public ZuoyaProfile ActiveProfile => Profiles[Math.Clamp(Active, 0, Profiles.Count - 1)];

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AetherRGB", "zuoyax51.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static ZuoyaStore LoadOrCreate()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<ZuoyaStore>(File.ReadAllText(FilePath));
                if (s is { Profiles.Count: > 0 })
                {
                    foreach (var p in s.Profiles) p.Normalize();
                    ZuoyaX51Protocol.SwapSpeedBrightness = s.SwapSpeedBrightness;
                    return s;
                }
            }
        }
        catch { /* kaputte Datei: neu anlegen */ }
        return CreateDefault();
    }

    public static ZuoyaStore CreateDefault()
    {
        var std = new ZuoyaProfile { Name = "Standard" };
        var games = new ZuoyaProfile { Name = "Spiele", Mode = ZuoyaX51Protocol.CustomMode };
        // WASD + Pfeile + Esc grün, wie die „FPS“-Vorgabe der Original-Software
        foreach (var k in ZuoyaX51Layout.Keys.Where(k => k.Vk is 0x1B or 0x57 or 0x41 or 0x53 or 0x44 or 0x26 or 0x28 or 0x25 or 0x27))
            games.KeyColors[0][k.Id] = "00FF00";
        return new ZuoyaStore { Profiles = { std, games } };
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
    }

    /// <summary>Code für eine Taste im aktiven Profil; null = Werksbelegung.</summary>
    public uint? CodeFor(ZuoyaKey key)
    {
        if (!ActiveProfile.Assignments.TryGetValue(key.Id, out var a)) return null;
        return a.Kind switch
        {
            "Deaktiviert" => 0u,
            "Taste" => ZuoyaX51Protocol.CodeKey((byte)a.Mods, ZuoyaX51Protocol.VkToHid((byte)a.Vk)),
            "Medien" => ZuoyaX51Protocol.CodeMedia((ushort)a.Usage),
            "Makro" => ZuoyaX51Protocol.CodeMacro(a.MacroMode, Math.Clamp(a.MacroIndex, 0, ZuoyaX51Protocol.MacroSlots - 1)),
            _ => null
        };
    }
}
