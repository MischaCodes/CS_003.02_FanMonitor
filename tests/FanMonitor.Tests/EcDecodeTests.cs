using System.Text;
using FanMonitor.Infrastructure;
using Xunit;

namespace FanMonitor.Tests;

/// <summary>Prüft die Auswertung der Controller-Antworten mit echten Rohbytes (ohne Hardwarezugriff).</summary>
public class EcDecodeTests
{
    /// <summary>Baut ein 32-Byte-Antwortpaket aus den ersten Bytes.</summary>
    private static byte[] Packet(params byte[] head)
    {
        var p = new byte[32];
        head.CopyTo(p, 0);
        return p;
    }

    // Rohbytes, so wie sie der MSI-Controller dieses Geräts geliefert hat (Windows meldete dazu 16569 mV, 84193 mWh voll).
    private static readonly byte[] Info1 = Packet(0x01, 0x6A, 0x18, 0x60, 0x3B, 0x71, 0x02, 0xE0);
    private static readonly byte[] Info2 = Packet(0x01, 0x00, 0x00, 0x5C, 0x00, 0xAC, 0x15);
    private static readonly byte[] Info3 = Packet(0x01, 0xE5, 0x13, 0xB9, 0x40, 0xF0, 0x0B);

    [Fact]
    public void Battery_values_are_decoded_from_real_bytes()
    {
        var b = MsiAcpi.ParseBattery(Info1, Info2, Info3);
        Assert.NotNull(b);
        Assert.Equal(6250, b!.DesignMah);
        Assert.Equal(5548, b.FullMah);
        Assert.Equal(5093, b.RemainingMah);
        Assert.Equal(15200, b.NominalMillivolts);
        Assert.Equal(16569, b.Millivolts);          // identisch mit dem Windows-Wert
        Assert.Equal(91.8, b.ChargePercent, 1);
        Assert.Equal(11.2, b.WearPercent, 1);
    }

    [Fact]
    public void Battery_error_status_gives_null() =>
        Assert.Null(MsiAcpi.ParseBattery(Info1, Packet(0x00), Info3));

    [Fact]
    public void Battery_nonsense_voltage_gives_null() =>
        Assert.Null(MsiAcpi.ParseBattery(Info1, Info2, Packet(0x01, 0xE5, 0x13, 0x01, 0x00)));

    [Fact]
    public void Firmware_text_is_formatted_readably()
    {
        // Rohtext, wie ihn der Controller dieses Geräts liefert: Version, Datum (MMTTJJJJ) und Uhrzeit ohne Trennung.
        var packet = Packet(0x01, 0x81);
        Encoding.ASCII.GetBytes("1824EMS1.1080627202514:28:38").CopyTo(packet, 2);
        Assert.Equal("1824EMS1.108 (27.06.2025 14:28:38)", MsiAcpi.ParseFirmware(packet));
    }

    [Fact]
    public void Firmware_text_in_unknown_format_is_kept()
    {
        var packet = Packet(0x01, 0x81);
        Encoding.ASCII.GetBytes("ABC 123\0\0").CopyTo(packet, 2);
        Assert.Equal("ABC 123", MsiAcpi.ParseFirmware(packet));
    }

    [Fact]
    public void Firmware_error_status_gives_empty_text() => Assert.Equal("", MsiAcpi.ParseFirmware(Packet(0x00)));
}
