using FanMonitor.Infrastructure;
using Xunit;

namespace FanMonitor.Tests;

/// <summary>Prüft die reinen Rechenfunktionen der MSI-Schnittstelle (ohne Hardwarezugriff).</summary>
public class MsiAcpiTests
{
    [Fact]
    public void Raw_zero_means_fan_stopped() => Assert.Equal(0, MsiAcpi.RpmFromRaw(0, 0));

    [Theory]
    [InlineData(0x00, 0xC8, 2400)]    // Rohwert 200   → 480000 / 200
    [InlineData(0x01, 0x2C, 1600)]    // Rohwert 300   → 480000 / 300
    [InlineData(0x0B, 0xB8, 160)]     // Rohwert 3000  → 480000 / 3000
    public void Raw_value_is_converted_to_rpm(byte high, byte low, int expected) =>
        Assert.Equal(expected, MsiAcpi.RpmFromRaw(high, low));

    [Fact]
    public void Higher_raw_value_means_slower_fan() =>
        Assert.True(MsiAcpi.RpmFromRaw(0, 100) > MsiAcpi.RpmFromRaw(0, 200));

    [Theory]
    [InlineData(0x00, true, 0x80)]
    [InlineData(0x2A, true, 0xAA)]     // andere Bits bleiben erhalten
    [InlineData(0xAA, false, 0x2A)]
    [InlineData(0x80, false, 0x00)]
    [InlineData(0xFF, true, 0xFF)]     // schon gesetzt: keine Änderung
    public void Cooler_boost_bit_changes_only_bit_7(byte register, bool enabled, byte expected) =>
        Assert.Equal(expected, MsiAcpi.WithCoolerBoost(register, enabled));

    [Theory]
    [InlineData(0x80, true)]
    [InlineData(0xFF, true)]
    [InlineData(0x7F, false)]
    [InlineData(0x00, false)]
    public void Cooler_boost_is_read_from_bit_7(byte register, bool expected) =>
        Assert.Equal(expected, MsiAcpi.IsCoolerBoost(register));

    [Fact]
    public void Closed_interface_reports_unavailable()
    {
        var state = new MsiAcpi().Read();
        Assert.False(state.Available);
        Assert.Null(state.CoolerBoost);
    }

    [Fact]
    public void Switching_without_open_interface_fails_cleanly()
    {
        Assert.False(new MsiAcpi().TrySetCoolerBoost(true, out var error));
        Assert.NotEmpty(error);
    }
}
