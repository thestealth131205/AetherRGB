// SPDX-License-Identifier: GPL-3.0-or-later
//
// Dokumentiert die PawnIO-Integration, implementiert sie aber bewusst NICHT fertig — siehe
// Klassenkommentar. Keine Byte-/Protokoll-Übernahme aus OpenRGB in dieser Datei (anders als
// AsRockPolychromeV2SmBusProtocol.cs), nur die Anbindung an den externen Treiber.
namespace AetherRGB.Providers.AsRockSmbus;

/// <summary>Transport, der echten SMBus-Zugriff über den PawnIO-Kernel-Treiber liefern würde —
/// aktuell bewusst NICHT funktionsfähig (<see cref="TryOpen"/> gibt immer <c>false</c> zurück).
///
/// Hintergrund: Modernes OpenRGB (seit 2025, siehe <c>i2c_smbus/Windows/i2c_smbus_pawnio.cpp</c>,
/// Stephen Horvath alias Steve-Tech) nutzt für SMBus/I2C unter Windows nicht mehr den alten
/// WinRing0-Treiber, sondern PawnIO (https://pawnio.eu, signierter Kernel-Treiber von namazso,
/// https://github.com/namazso/PawnIO, GPL). Der Zugriffsweg darüber sieht so aus:
///
///   1. PawnIO muss separat installiert sein (eigener Installer von pawnio.eu) — AetherRGB bringt
///      den Treiber NICHT mit und installiert ihn nicht automatisch.
///   2. Die Anwendung lädt zur Laufzeit <c>pawnio.dll</c> (PawnIOLib, Teil der PawnIO-Installation)
///      und ruft darüber folgende exportierte Funktionen auf (siehe PawnIOLib.h im PawnIO-Repo):
///        - <c>pawnio_open(out handle)</c> — öffnet einen "Executor"-Handle zum Treiber.
///        - <c>pawnio_load(handle, blob, size)</c> — lädt ein kompiliertes PawnIO-"Modul"
///          (Pawn-Bytecode, kein x86/x64-Code) in diesen Executor. Für SMBus-Zugriff auf einen
///          bestimmten Chipsatz (Intel PIIX4-kompatibel, AMD-SMBus, nVidia-MCP, …) ist das jeweils
///          ein anderes, vorkompiliertes Modul — genau diese Module liefert AetherRGB nicht mit
///          (sie stammen aus OpenRGBs eigenen PawnIOModules-Assets); das ist der Teil, der laut
///          Auftrag explizit NICHT hier neu implementiert werden soll.
///        - <c>pawnio_execute(handle, "ioctl_identity", …)</c> liefert PCI-Vendor-/Geräte-/
///          Subsystem-IDs des gefundenen SMBus-Controllers zurück (entspricht der
///          <c>IF_MOBO_SMBUS</c>/<c>ASROCK_SUB_VEN</c>-Prüfung im Original-Detector) — erst danach
///          weiß man, ob man überhaupt am richtigen Bus sitzt.
///        - <c>pawnio_execute(handle, "ioctl_smbus_xfer", …)</c> führt den eigentlichen
///          Lese-/Schreibzugriff aus (entspricht <see cref="ISmBusTransport.ReadBlockData"/>/
///          <see cref="ISmBusTransport.WriteBlockData"/>).
///        - <c>pawnio_close(handle)</c> am Ende.
///   3. Für reinen SMBus-/EEPROM-/Sensor-Zugriff braucht PawnIO zusätzlich Administratorrechte
///      (dieselbe Einschränkung gilt für OpenRGB selbst, siehe dessen SMBusAccess.md).
///
/// Diese Klasse bindet absichtlich noch keines dieser drei Elemente (DllImport auf pawnio.dll,
/// Laden eines konkreten Chipsatz-Moduls, PCI-Identitätsprüfung) ein — das wäre eine neue,
/// ungetestete natives-Treiber-Integration ohne jede Testhardware, und genau das soll laut Auftrag
/// hier vermieden werden. <see cref="TryOpen"/> bleibt deshalb ein dokumentierter Fehlschlag, bis
/// jemand mit echter ASRock-Polychrome-v2-Hardware diese drei Schritte nachrüstet und dabei
/// verifiziert, dass nichts anderes am selben SMBus (RAM-SPD, Sensoren) gestört wird.</summary>
public sealed class PawnIoSmBusTransport : ISmBusTransport
{
    public bool IsOpen => false;

    public bool TryOpen(Action<string>? log = null)
    {
        log?.Invoke(
            "ASRock-SMBus: PawnIO-Anbindung ist in AetherRGB (noch) nicht implementiert — siehe " +
            nameof(PawnIoSmBusTransport) + " für Details, was dafür fehlt (pawnio.dll-Bindung, " +
            "Chipsatz-spezifisches PawnIO-Modul, PCI-Identitätsprüfung). Dieser Provider bleibt " +
            "deshalb ohne Verbindung, auch wenn er aktiviert ist.");
        return false;
    }

    public bool WriteQuick(byte deviceAddress)
        => throw new InvalidOperationException("PawnIO-Transport ist nicht geöffnet/implementiert.");

    public int ReadBlockData(byte deviceAddress, byte register, byte[] buffer)
        => throw new InvalidOperationException("PawnIO-Transport ist nicht geöffnet/implementiert.");

    public int WriteBlockData(byte deviceAddress, byte register, ReadOnlySpan<byte> data)
        => throw new InvalidOperationException("PawnIO-Transport ist nicht geöffnet/implementiert.");

    public void Dispose()
    {
        // Kein offener Treiber-Handle vorhanden (siehe Klassenkommentar) — nichts freizugeben.
    }
}
