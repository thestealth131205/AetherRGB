// SPDX-License-Identifier: GPL-3.0-or-later
//
// ENE-SMBus-RGB-Controller (Aura-kompatibel; u. a. G.Skill Trident Z RGB/Neo, Geil, T-Force).
// Registeradressen, Registerzugriff (Zeiger per Word-Write auf Befehl 0x00 mit vertauschten Bytes,
// Wert per Read-Byte 0x81 / Write-Byte 0x01 / Write-Block 0x03, höchstens 3 Byte je Block), die
// Gerätenamen-Tabelle für direct_reg/channel_cfg/led_count sowie die Erkennung über das Muster
// 0xA0..0xAF → 0x00..0x0F inkl. Micron-Ausschluss sind 1:1 portiert aus OpenRGB:
//   Controllers/ENESMBusController/ENESMBusController.cpp / .h          (Adam Honse alias CalcProgrammer1, 19 Aug 2018)
//   Controllers/ENESMBusController/ENESMBusControllerDetect.cpp         (TestForENESMBusController)
//   Controllers/ENESMBusController/ENESMBusInterface/ENESMBusInterface_i2c_smbus.cpp (GetMaxBlock() = 3)
// (alle GPL-2.0-or-later, https://gitlab.com/CalcProgrammer1/OpenRGB, Stand 2026-12-20).
//
// Am Zielrechner (MSI B550 Gaming Plus, 2× G.Skill F4-3600C18-16GTZN) am 2026-12-20 geprüft: Name
// "AUDA0-E6K5-0101", 8 LEDs, Direct-Farben NUR über V2-Register 0x8100 sichtbar (0x8000 → Riegel
// dunkel), Reihenfolge R-B-G.
using System.Text;

namespace AetherRGB.Providers.EneSmbus;

public sealed class EneSmbusController
{
    // ===== ENESMBusController.h =====
    public const ushort RegDeviceName = 0x1000;     // 16 Byte
    public const ushort RegMicronCheck = 0x1030;    // "Micron" → überspringen
    public const ushort RegConfigTable = 0x1C00;    // 64 Byte
    public const ushort RegColorsDirect = 0x8000;
    public const ushort RegColorsEffect = 0x8010;
    public const ushort RegDirect = 0x8020;
    public const ushort RegMode = 0x8021;
    public const ushort RegApply = 0x80A0;
    public const ushort RegSlotIndex = 0x80F8;      // nur RAM
    public const ushort RegI2CAddress = 0x80F9;     // nur RAM
    public const ushort RegColorsDirectV2 = 0x8100;
    public const ushort RegColorsEffectV2 = 0x8160;
    public const byte ApplyVal = 0x01;

    private const int ConfigLedCount = 0x02;
    private const int ConfigLedCount0107 = 0x03;
    private const int MaxBlock = 3; // ENESMBusInterface_i2c_smbus::GetMaxBlock()

    private readonly Piix4SmBus _bus;

    public byte Address { get; }
    public string DeviceName { get; }
    public int LedCount { get; }
    public ushort DirectRegister { get; }
    public byte[] ConfigTable { get; }

    private EneSmbusController(Piix4SmBus bus, byte address, string name, byte[] config, int ledCount, ushort directReg)
    {
        _bus = bus;
        Address = address;
        DeviceName = name;
        ConfigTable = config;
        LedCount = ledCount;
        DirectRegister = directReg;
    }

    // ===== Registerzugriff (ENESMBusInterface_i2c_smbus) — Aufrufer hält Piix4SmBus.Lock() =====

    private static ushort Swap(ushort reg) => (ushort)(((reg << 8) & 0xFF00) | ((reg >> 8) & 0x00FF));

    public static int RegisterRead(Piix4SmBus bus, byte dev, ushort reg)
    {
        int r = bus.WriteWordData(dev, 0x00, Swap(reg));
        return r < 0 ? r : bus.ReadByteData(dev, 0x81);
    }

    public static int RegisterWrite(Piix4SmBus bus, byte dev, ushort reg, byte value)
    {
        int r = bus.WriteWordData(dev, 0x00, Swap(reg));
        return r < 0 ? r : bus.WriteByteData(dev, 0x01, value);
    }

    public static int RegisterWriteBlock(Piix4SmBus bus, byte dev, ushort reg, ReadOnlySpan<byte> data)
    {
        int r = bus.WriteWordData(dev, 0x00, Swap(reg));
        if (r < 0) return r;
        r = bus.WriteBlockData(dev, 0x03, data);
        if (r >= 0) return r;
        // Fallback wie im Original: einzelne Bytes, wenn der Block-Transfer scheitert.
        foreach (var b in data)
        {
            r = bus.WriteByteData(dev, 0x01, b);
            if (r < 0) return r;
        }
        return Piix4SmBus.Ok;
    }

    /// <summary>TestForENESMBusController: Gerät antwortet, Befehle 0xA0..0xAF liefern 0x00..0x0F, und
    /// es ist kein Micron-Modul.</summary>
    public static bool Test(Piix4SmBus bus, byte address)
    {
        int res = bus.ReadByte(address);
        if (res < 0) res = bus.ReadByteData(address, 0x00);
        if (res < 0) return false;

        for (int i = 0xA0; i < 0xB0; i++)
            if (bus.ReadByteData(address, (byte)i) != i - 0xA0)
                return false;

        return ReadString(bus, address, RegMicronCheck) != "Micron";
    }

    private static string ReadString(Piix4SmBus bus, byte address, ushort reg)
    {
        var sb = new StringBuilder(16);
        for (int i = 0; i < 16; i++)
        {
            int v = RegisterRead(bus, address, (ushort)(reg + i));
            if (v <= 0) break;
            sb.Append((char)v);
        }
        return sb.ToString();
    }

    /// <summary>Liest Name und Konfigurationstabelle und bestimmt Farbregister/LED-Anzahl wie der
    /// Konstruktor des Originals. Unbekannte Namen → <c>null</c> (Original: led_count = 0, Gerät wird
    /// nicht registriert — schützt vor Schreibzugriffen auf unbekannte Controller).</summary>
    public static EneSmbusController? Open(Piix4SmBus bus, byte address, out string name)
    {
        name = ReadString(bus, address, RegDeviceName);
        var config = new byte[64];
        for (int i = 0; i < 64; i++)
        {
            int v = RegisterRead(bus, address, (ushort)(RegConfigTable + i));
            config[i] = v < 0 ? (byte)0 : (byte)v;
        }

        int leds = config[ConfigLedCount];
        ushort direct;
        switch (name)
        {
            case "LED-0116":        // 1. Generation Mainboard
            case "DIMM_LED-0102":   // 1. Generation DRAM (Trident Z RGB)
            case "DIMM_LED-0103":   // 1. Generation DRAM (T-Force Delta RGB)
            case "AUMA0-E8K4-0101": // 1. Generation Mainboard
                direct = RegColorsDirect;
                break;
            case "AUDA0-E6K5-0101": // 2. Generation DRAM (Geil Super Luce, G.Skill Trident Z Neo)
            case "AUMA0-E6K5-0104":
            case "AUMA0-E6K5-0105":
            case "AUMA0-E6K5-0106":
                direct = RegColorsDirectV2;
                break;
            case "AUMA0-E6K5-0107":
            case "AUMA0-E6K5-1107":
            case "AUMA0-E6K5-1110":
            case "AUMA0-E6K5-1111":
            case "AUMA0-E6K5-1113":
            case "AUMA0-E6K5-1114":
            case "AUMA0-E6K5-0008":
                direct = RegColorsDirectV2;
                leds = config[ConfigLedCount0107];
                break;
            default:
                return null;
        }

        // Nur DRAM-Controller hier: V1-Direct-Bereich fasst 5 LEDs (15 Byte), V2 10 LEDs (30 Byte).
        int maxLeds = direct == RegColorsDirectV2 ? 10 : 5;
        if (leds <= 0 || leds > maxLeds) return null;

        return new EneSmbusController(bus, address, name, config, leds, direct);
    }

    /// <summary>SetDirect: Direct-Modus ein/aus und übernehmen.</summary>
    public bool SetDirect(bool on)
    {
        int a = RegisterWrite(_bus, Address, RegDirect, on ? (byte)1 : (byte)0);
        int b = RegisterWrite(_bus, Address, RegApply, ApplyVal);
        return a >= 0 && b >= 0;
    }

    /// <summary>SetAllColorsDirect: Farben in der Reihenfolge R, B, G, in Blöcken zu je 3 Byte.</summary>
    public bool SetAllColorsDirect(ReadOnlySpan<byte> rgb)
    {
        Span<byte> buf = stackalloc byte[LedCount * 3];
        for (int i = 0; i < LedCount; i++)
        {
            buf[i * 3 + 0] = rgb[i * 3 + 0]; // R
            buf[i * 3 + 1] = rgb[i * 3 + 2]; // B
            buf[i * 3 + 2] = rgb[i * 3 + 1]; // G
        }

        bool ok = true;
        for (int sent = 0; sent < buf.Length; sent += MaxBlock)
        {
            int n = Math.Min(MaxBlock, buf.Length - sent);
            if (RegisterWriteBlock(_bus, Address, (ushort)(DirectRegister + sent), buf.Slice(sent, n)) < 0) ok = false;
        }
        return ok;
    }
}
