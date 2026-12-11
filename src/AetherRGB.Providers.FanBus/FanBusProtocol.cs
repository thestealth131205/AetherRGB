// SPDX-License-Identifier: GPL-3.0-or-later
//
// Nachrichten-Framing, Register-Layout und Geräte-Scan 1:1 aus dem offiziellen, quelloffenen
// OpenRGB-Treiber übernommen:
//   Controllers/FanBusController/FanBusInterface.h / .cpp          (Adam Honse, 12 Jan 2021)
//   Controllers/FanBusController/FanBusController.h / .cpp         (Adam Honse, 12 Jan 2021)
//   Controllers/FanBusController/RGBController_FanBus.h / .cpp     (Adam Honse, 12 Jan 2021)
// (GPL-2.0-or-later, https://github.com/CalcProgrammer1/OpenRGB) — Übernahme zulässig, da AetherRGB
// seit dem Lizenzwechsel auf GPL-3.0-or-later steht (siehe CLAUDE.md/LICENSE).
//
// FanBus ist eine einfache TTL-Serial-Schnittstelle (38400 Baud) zu einem eigenständigen Fan-/LED-
// Hub — kein Chipsatz-/SMBus-Zugriff, kein Risiko für andere Mainboard-Komponenten. Entsprechend
// bleibt dieser Provider ein normaler Provider ohne Opt-in-Sperre (der COM-Port muss nur, wie bei
// jedem reinen TTL-Serial-Gerät ohne Vendor-/Produkt-ID, manuell angegeben werden).
namespace AetherRGB.Providers.FanBus;

public static class FanBusProtocol
{
    /// <summary>Feste Baudrate laut Original (<c>new serial_port(portname, 38400)</c>).</summary>
    public const int BaudRate = 38400;

    private const byte CmdWrite = 0x00;
    private const byte CmdRead = 0x01;
    private const byte FrameTerminator = 0xFF;

    /// <summary>Erster möglicher Geräte-Adressbereich beim Scan (<c>DetectControllers</c> beginnt
    /// bei 0x03, nicht bei 0x00 — die niedrigen Adressen sind laut Original reserviert).</summary>
    public const byte MinDeviceAddress = 0x03;

    /// <summary>Letzte beim Scan geprüfte Adresse (Schleife im Original läuft
    /// <c>dev_addr &lt; 0xFF</c>, also bis inklusive 0xFE).</summary>
    public const byte MaxDeviceAddress = 0xFE;

    /// <summary>Anzahl ansteuerbarer LEDs je FanBus-Gerät, 1:1 aus
    /// <c>RGBController_FanBus::SetupZones</c> (<c>leds_count = 4</c>).</summary>
    public const int LedCount = 4;

    /// <summary>Basisregister der ersten LED-Farbe; LED <c>i</c> liegt bei
    /// <c>Register.LedColorBase + i * 3</c> (R, G, B je ein Register), 1:1 aus
    /// <c>FanBusController::SetLEDs</c> (<c>0x10 + led_idx * 3</c>).</summary>
    public const byte LedColorBase = 0x10;

    /// <summary>Register, das die zuvor geschriebenen Farben übernimmt (<c>0x0C</c>,
    /// Wert <c>0x01</c>), 1:1 aus <c>FanBusController::SetLEDs</c>.</summary>
    public const byte ApplyRegister = 0x0C;
    public const byte ApplyValue = 0x01;

    /// <summary>5-Byte-Rahmen für einen Schreibzugriff, 1:1 aus <c>FanBusInterface::write</c>
    /// (<c>{ 0x00, int_addr, dev_addr, val, 0xFF }</c>).</summary>
    public static byte[] BuildWriteFrame(byte devAddr, byte intAddr, byte val)
        => new[] { CmdWrite, intAddr, devAddr, val, FrameTerminator };

    /// <summary>5-Byte-Rahmen für einen Lesezugriff, 1:1 aus <c>FanBusInterface::read</c>
    /// (<c>{ 0x01, int_addr, dev_addr, 0x00, 0xFF }</c>).</summary>
    public static byte[] BuildReadFrame(byte devAddr, byte intAddr)
        => new[] { CmdRead, intAddr, devAddr, (byte)0x00, FrameTerminator };

    /// <summary>Registeradresse der Farbkomponente <paramref name="component"/> (0=R,1=G,2=B) der
    /// LED <paramref name="ledIndex"/> (0..<see cref="LedCount"/>-1).</summary>
    public static byte LedComponentRegister(int ledIndex, int component)
        => (byte)(LedColorBase + ledIndex * 3 + component);
}
