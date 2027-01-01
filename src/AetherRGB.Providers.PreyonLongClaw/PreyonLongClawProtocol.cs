namespace AetherRGB.Providers.PreyonLongClaw;

/// <summary>USB/HID-Protokoll der PREYON Long Claw — NOCH NICHT BEKANNT.
///
/// Dieses Gerät ist bei OpenRGB nicht gelistet und es liegt bisher weder eine USB-Capture noch eine
/// dekompilierte Original-Software vor, aus der sich Vendor-/Produkt-ID oder das Byte-Layout ableiten
/// ließen. Die Werte hier sind bewusst Platzhalter (0 = "unbekannt"), damit nichts geraten und als
/// vermeintlich funktionierendes Protokoll ausgegeben wird (siehe CLAUDE.md zum alten Redragon-Rateversuch,
/// der genau deshalb ersetzt wurde).
///
/// Sobald die Hardware angeschlossen ist, fehlen für die fertige Umsetzung genau zwei Dinge:
///   1. Vendor-/Produkt-ID — <see cref="PreyonLongClawDeviceProvider"/> loggt beim Verbinden mit gesetztem
///      VendorIdOverride alle gefundenen HID-Interfaces dieser Vendor-ID (Produkt-ID, Name, Feature-/Output-
///      Report-Längen) zur Diagnose, genau wie der Redragon-Provider das vor der Protokoll-Verifikation tat.
///   2. Das eigentliche Byte-Layout (Farb-/Modus-Kommandos) — per USB-Capture (Wireshark + USBPcap unter
///      Windows, während in der Original-PREYON-Software eine Farbe geändert wird) oder falls vorhanden aus
///      der Original-Software selbst.
/// Danach werden hier die echten Konstanten eingetragen und <see cref="PreyonLongClawDeviceProvider"/> um
/// die Sende-Logik ergänzt (Struktur analog zu AetherRGB.Providers.ZuoyaX51/ZuoyaX51Protocol.cs).</summary>
public static class PreyonLongClawProtocol
{
    /// <summary>0 = unbekannt, muss über <see cref="PreyonLongClawDeviceProvider.VendorIdOverride"/>
    /// versuchsweise gesetzt werden, bis die echte ID feststeht.</summary>
    public const int VendorId = 0;

    /// <summary>0 = unbekannt, siehe <see cref="VendorId"/>.</summary>
    public const int ProductId = 0;

    /// <summary>Ist das Protokoll schon bekannt? Solange false, verbindet der Provider höchstens zu
    /// Diagnosezwecken (HID-Interface-Liste loggen), steuert aber keine LEDs an.</summary>
    public const bool ProtocolKnown = false;
}
