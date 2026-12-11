// SPDX-License-Identifier: GPL-3.0-or-later
namespace AetherRGB.Providers.AsRockSmbus;

/// <summary>Abstraktion für den rohen SMBus-Zugriff auf den Mainboard-Chipsatz — entspricht
/// funktional <c>i2c_smbus_interface</c> aus OpenRGB (<c>i2c_smbus/i2c_smbus.h</c>), stark
/// vereinfacht auf genau die drei Operationen, die <see cref="AsRockPolychromeV2SmBusProtocol"/>
/// braucht. Eine konkrete Implementierung MUSS bereits auf dem korrekten, als Mainboard-SMBus
/// identifizierten Bus sitzen — die PCI-Vendor-/Geräte-Erkennung des jeweiligen Chipsatz-SMBus-
/// Controllers (<c>IF_MOBO_SMBUS</c> im Original) ist bewusst NICHT Teil dieser Schnittstelle,
/// sondern Aufgabe der Transport-Implementierung (bzw. des PawnIO-Treibers/-Moduls dahinter).</summary>
public interface ISmBusTransport : IDisposable
{
    bool IsOpen { get; }

    /// <summary>Entspricht <c>i2c_smbus_write_quick(dev, I2C_SMBUS_WRITE)</c> — reine
    /// Existenzprüfung ohne Dateninhalt: antwortet überhaupt ein Gerät an dieser Adresse?</summary>
    bool WriteQuick(byte deviceAddress);

    /// <summary>Entspricht <c>i2c_smbus_read_block_data</c>. Schreibt bis zu <c>buffer.Length</c>
    /// Byte in <paramref name="buffer"/> und gibt die tatsächlich gelesene Byte-Anzahl zurück, oder
    /// einen negativen Wert bei Fehler/keiner Antwort.</summary>
    int ReadBlockData(byte deviceAddress, byte register, byte[] buffer);

    /// <summary>Entspricht <c>i2c_smbus_write_block_data</c>. Gibt die Anzahl geschriebener Bytes
    /// zurück, oder einen negativen Wert bei Fehler.</summary>
    int WriteBlockData(byte deviceAddress, byte register, ReadOnlySpan<byte> data);
}
