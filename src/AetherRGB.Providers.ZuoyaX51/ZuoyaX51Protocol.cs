namespace AetherRGB.Providers.ZuoyaX51;

/// <summary>Paketaufbau der Zuoya X51 (VID 0x258A / PID 0x0016), aus der Original-Software X51.exe
/// rekonstruiert (Funktionsadressen und Details: MECHANICS.md der X51-Studio-App).
///
/// Zwei HID-Schnittstellen unter Usage-Page 0xFF00 / Usage 1:
///   * Befehle: Feature-Report-ID 5, 6 Byte  (05 cmd a b c d)
///   * Daten:   Feature-Report-ID 6, 1032 Byte (06 cmd adr 00 len 00 00 00 + Daten ab Byte 8)</summary>
public static class ZuoyaX51Protocol
{
    public const int VendorId = 0x258A;
    public const int ProductId = 0x0016;
    public const int CmdLength = 6;
    public const int DataLength = 0x408;
    public const int SettingsLength = 136;
    public const int Leds = 132;
    public const int Groups = 5;
    public const int MacroSlot = 128;
    public const int MacroSlots = 32;

    /// <summary>Lichtmodi in der Reihenfolge der Original-Software; Hardware-Nummer = Index + 1.
    /// Index 14 = Einzeltasten-Modus (Hardware 0 + Auswahl-Flag).</summary>
    public static readonly string[] Effects =
    {
        "Regenbogen", "Atmen", "Dauerlicht", "Wellenringe", "Reaktion", "Aufblitzen", "Sinuswelle",
        "Regentropfen", "Neonstrom", "Regenbogenrad", "Fließen", "Sternenhimmel", "Schattenspur", "Schlange",
        "Einzeltasten (eigene Farben)"
    };
    public const int CustomMode = 14;

    /// <summary>Wie der Schalter „Tempo und Helligkeit tauschen“ – einschalten, wenn der
    /// Helligkeitswert an der Tastatur das Tempo ändert (Zuordnung im Original-Code nicht eindeutig).</summary>
    public static bool SwapSpeedBrightness { get; set; }

    public static readonly string[] BasicColors = { "FF0000", "00FF00", "0000FF", "FF8000", "00FFFF", "FAC603", "FA00FA" };

    public static readonly (string Name, ushort Usage)[] Media =
    {
        ("Play/Pause", 0x00CD), ("Stopp", 0x00B7), ("Vorheriger Titel", 0x00B6), ("Nächster Titel", 0x00B5),
        ("Lauter", 0x00E9), ("Leiser", 0x00EA), ("Stumm", 0x00E2), ("Media Player", 0x0183), ("E-Mail", 0x018A),
        ("Rechner", 0x0192), ("Arbeitsplatz", 0x0194), ("Suche", 0x0221), ("Startseite", 0x0223),
        ("Zurück", 0x0224), ("Vorwärts", 0x0225), ("Aktualisieren", 0x0227), ("Favoriten", 0x022A),
    };

    public static byte[] Cmd(byte cmd, byte a = 0, byte b = 0, byte c = 0, byte d = 0) => new byte[] { 0x05, cmd, a, b, c, d };

    /// <summary>Entsperr-Code aus Cfg.ini (PSD=0xAA,0xBB,0x2F,0x3E), Funktion 0x43f480.</summary>
    public static byte[] Unlock() => Cmd(0x01, 0xAA, 0xBB, 0x2F, 0x3E);
    public static byte[] ReadSettings() => Cmd(0x83);
    public static byte[] ReadKeymap() => Cmd(0x84, 0xC8);

    private static byte[] Data(byte cmd, byte addr, byte lenFlag, ReadOnlySpan<byte> payload)
    {
        var p = new byte[DataLength];
        p[0] = 0x06; p[1] = cmd; p[2] = addr; p[4] = lenFlag;
        payload[..Math.Min(payload.Length, DataLength - 8)].CopyTo(p.AsSpan(8));
        return p;
    }

    public static byte[] WriteSettings(byte[] settings) => Data(0x03, 0, 0, settings);

    // ---------- Tastenbelegung (Funktionen 0x40c290, 0x40ba80, 0x43f830) ----------

    public static byte[] WriteKeymap(uint[] map)
    {
        var bytes = new byte[1024];
        for (int i = 0; i < 256 && i < map.Length; i++)
        {
            bytes[i * 4] = (byte)(map[i] >> 24);
            bytes[i * 4 + 1] = (byte)(map[i] >> 16);
            bytes[i * 4 + 2] = (byte)(map[i] >> 8);
            bytes[i * 4 + 3] = (byte)map[i];
        }
        return Data(0x04, 0xC8, 0x40, bytes);
    }

    public static uint[] KeymapFromBytes(byte[] data)
    {
        var m = new uint[256];
        for (int i = 0; i < 256 && i * 4 + 3 < data.Length; i++)
            m[i] = (uint)(data[i * 4] << 24 | data[i * 4 + 1] << 16 | data[i * 4 + 2] << 8 | data[i * 4 + 3]);
        return m;
    }

    public static uint CodeKey(byte mods, byte hid) => ((uint)mods << 8) | hid;
    public static uint CodeMedia(ushort usage) => 0x04000000u | usage;

    /// <summary>mode: 0 = n-mal, 1 = solange gehalten, 2 = bis eine andere Taste gedrückt wird.</summary>
    public static uint CodeMacro(int mode, int slot) => 0x10000000u | ((mode == 1 ? 0x05u : mode == 2 ? 0x04u : 0x01u) << 8) | (uint)slot;

    public static uint DefaultCode(byte vk)
    {
        if (vk == 0xFA) return 0x20000000;
        byte hid = VkToHid(vk);
        return hid is >= 0xE0 and <= 0xE7 ? 0x06000000u | hid : hid;
    }

    /// <summary>Windows-Tastencode → USB-HID-Code (Standardtabelle der USB-HID-Spezifikation).</summary>
    public static byte VkToHid(byte vk) => vk switch
    {
        >= 0x41 and <= 0x5A => (byte)(vk - 0x41 + 0x04),
        >= 0x31 and <= 0x39 => (byte)(vk - 0x31 + 0x1E),
        0x30 => 0x27, 0x0D => 0x28, 0x1B => 0x29, 0x08 => 0x2A, 0x09 => 0x2B, 0x20 => 0x2C,
        0xBD => 0x2D, 0xBB => 0x2E, 0xDB => 0x2F, 0xDD => 0x30, 0xDC => 0x31, 0xBA => 0x33, 0xDE => 0x34,
        0xC0 => 0x35, 0xBC => 0x36, 0xBE => 0x37, 0xBF => 0x38, 0x14 => 0x39,
        >= 0x70 and <= 0x7B => (byte)(vk - 0x70 + 0x3A),
        0x2C => 0x46, 0x91 => 0x47, 0x13 => 0x48, 0x2D => 0x49, 0x24 => 0x4A, 0x21 => 0x4B, 0x2E => 0x4C,
        0x23 => 0x4D, 0x22 => 0x4E, 0x27 => 0x4F, 0x25 => 0x50, 0x28 => 0x51, 0x26 => 0x52,
        0x90 => 0x53, 0x6F => 0x54, 0x6A => 0x55, 0x6D => 0x56, 0x6B => 0x57,
        >= 0x61 and <= 0x69 => (byte)(vk - 0x61 + 0x59),
        0x60 => 0x62, 0x6E => 0x63, 0xE2 => 0x64, 0x5D => 0x65,
        0xA2 or 0x11 => 0xE0, 0xA0 or 0x10 => 0xE1, 0xA4 or 0x12 => 0xE2, 0x5B => 0xE3,
        0xA3 => 0xE4, 0xA1 => 0xE5, 0xA5 => 0xE6, 0x5C => 0xE7,
        _ => 0
    };

    // ---------- Makros (Funktion 0x40c400) ----------

    /// <summary>Hardwareplatz (128 Byte): Wiederholungen (Big-Endian), dann Ereignisse.
    /// kurz (&lt; 128 ms): [Flag|Pause, HID]; lang: [Flag|Rest, HID, 0, 3, Hunderter hi, lo].
    /// Flag 0x80 = „gedrückt“ (Zuordnung geschätzt).</summary>
    public static byte[] EncodeMacro(int repeat, IEnumerable<(byte Vk, bool Down, int DelayMs)> steps)
    {
        var b = new byte[MacroSlot];
        int rep = repeat <= 0 ? 1 : repeat;
        b[0] = (byte)(rep >> 8); b[1] = (byte)rep;
        int pos = 2;
        foreach (var (vk, down, delay) in steps)
        {
            bool lng = delay >= 0x80;
            if (pos >= (lng ? MacroSlot - 7 : MacroSlot - 3)) break;
            byte code = vk is >= 0xF0 and <= 0xF2 ? vk : VkToHid(vk);
            if (code == 0) continue;
            byte flag = down ? (byte)0x80 : (byte)0;
            if (!lng)
            {
                b[pos] = (byte)(flag | (Math.Max(delay, 3) & 0x7F));
                b[pos + 1] = code;
                pos += 2;
            }
            else
            {
                int hundreds = delay / 100;
                byte rest = (byte)Math.Max(delay % 100, 3);
                b[pos] = (byte)(flag | rest);
                b[pos + 1] = code;
                b[pos + 2] = 0; b[pos + 3] = 3;
                b[pos + 4] = (byte)(hundreds >> 8); b[pos + 5] = (byte)hundreds;
                pos += 6;
            }
        }
        return b;
    }

    /// <summary>Makroplätze auf Pakete verteilen: 8 Plätze pro Paket, Adresse 0xCC + 4·Seite (0x43fb50).</summary>
    public static IEnumerable<byte[]> MacroPages(IReadOnlyList<byte[]> slots)
    {
        int per = 1024 / MacroSlot;
        for (int page = 0; page * per < slots.Count; page++)
        {
            var bytes = new byte[1024];
            for (int i = 0; i < per && page * per + i < slots.Count; i++)
                slots[page * per + i].CopyTo(bytes, i * MacroSlot);
            yield return Data(0x05, (byte)(0xCC + page * 4), 0x40, bytes);
        }
    }

    // ---------- Farben ----------

    /// <summary>Farbpalette der Effekte: 21 Nullbytes, dann je Hardware-Effekt 7 Farben als B,G,R (0x43fa70).</summary>
    public static byte[] PalettePacket(IReadOnlyList<(byte R, byte G, byte B)> palette, int effectCount = 14)
    {
        var bytes = new List<byte>(new byte[21]);
        for (int e = 0; e < effectCount; e++)
            for (int i = 0; i < 7; i++)
            {
                var c = i < palette.Count ? palette[i] : (R: (byte)0, G: (byte)0, B: (byte)0);
                bytes.Add(c.B); bytes.Add(c.G); bytes.Add(c.R);
            }
        return Data(0x08, 0xA8, 0x40, bytes.ToArray());
    }

    /// <summary>Einzeltasten-Farben: <paramref name="groups"/>[gruppe][ledIndex] = Farbe. Ein Paket trägt zwei
    /// Gruppen, je 3 Ebenen × 132 Byte in der Reihenfolge Blau, Grün, Rot (Funktion 0x43f780).</summary>
    public static IEnumerable<byte[]> LedPackets((byte R, byte G, byte B)[][] groups, int? onlyGroup = null)
    {
        for (int pair = 0; pair < (Groups + 1) / 2; pair++)
        {
            if (onlyGroup is int og && og / 2 != pair) continue;
            var bytes = new byte[0x318];
            for (int half = 0; half < 2; half++)
            {
                int g = pair * 2 + half;
                if (g >= Groups || g >= groups.Length) break;
                int b0 = half * 3 * Leds;
                for (int led = 0; led < Leds && led < groups[g].Length; led++)
                {
                    var c = groups[g][led];
                    bytes[b0 + led] = c.B;
                    bytes[b0 + Leds + led] = c.G;
                    bytes[b0 + 2 * Leds + led] = c.R;
                }
            }
            yield return Data(0x09, (byte)(0xAC + pair * 4), 0x40, bytes);
        }
    }

    /// <summary>Lichtmodus und alle Effekt-Einstellungen in beide 64-Byte-Profilblöcke schreiben (0x40ca10).
    /// Effekt-Byte A: Farbe 0–6 (7 = bunt) + 0x80 für „umgekehrt“; Byte B: Tempo−1 und Helligkeit−1 als Nibbles.</summary>
    public static void ApplyProfile(byte[] settings, int mode, int group, IReadOnlyList<(int Speed, int Brightness, int Color, bool Colorful, bool Reverse)> effects)
    {
        bool custom = mode == CustomMode;
        for (int slot = 0; slot < 2; slot++)
        {
            int o = 8 + 64 * slot;
            settings[o + 4] = (byte)(custom ? 1 : 0);
            settings[o + 5] = (byte)(custom ? 0 : mode + 1);
            settings[o + 6] = (byte)(0x20 + group);
            for (int hw = 1; hw <= 14 && hw - 1 < effects.Count; hw++)
            {
                int e = o + 0x10 + hw * 2;
                if (e + 1 >= o + 62) continue;
                var s = effects[hw - 1];
                int sp = Math.Clamp(s.Speed, 1, 4) - 1, br = Math.Clamp(s.Brightness, 1, 5) - 1;
                settings[e] = (byte)((s.Colorful ? 7 : s.Color & 0x0F) | (s.Reverse ? 0x80 : 0));
                settings[e + 1] = (byte)(SwapSpeedBrightness ? (br | (sp << 4)) : (sp | (br << 4)));
            }
            settings[o + 62] = 0x5A;
            settings[o + 63] = 0xA5;
        }
    }

    public static (byte R, byte G, byte B) ParseColor(string hex)
    {
        hex = hex.TrimStart('#');
        if (hex.Length != 6) return (0, 0, 0);
        return (Convert.ToByte(hex[..2], 16), Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[4..6], 16));
    }
}
