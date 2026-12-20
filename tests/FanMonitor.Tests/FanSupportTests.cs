using FanMonitor.Domain;
using Xunit;

namespace FanMonitor.Tests;

/// <summary>Tests der Schutzabfrage für die Controller-Firmware (feste Lüfterdrehzahl nur auf getesteten Geräten).</summary>
public class FanSupportTests
{
    [Theory]
    [InlineData("1824EMS1.108", "1824EMS1.108", "1824EMS1")]
    [InlineData("1824EMS1.108 (27.06.2025 14:28:38)", "1824EMS1.108", "1824EMS1")]
    [InlineData("  17L2EMS1.113 (01.01.2024 10:00:00)", "17L2EMS1.113", "17L2EMS1")]
    [InlineData("", "", "")]
    [InlineData("kaputt", "", "")]
    public void Firmware_text_is_split_into_version_and_platform(string text, string version, string platform)
    {
        Assert.Equal((version, platform), FanSupport.Parse(text));
    }

    [Fact]
    public void The_tested_firmware_is_fully_released()
    {
        var result = FanSupport.Evaluate("1824EMS1.108 (27.06.2025 14:28:38)");
        Assert.Equal(FanSupportLevel.Verified, result.Level);
        Assert.True(result.AllowsPercentControl);
        Assert.Equal("", result.Message);
    }

    [Fact]
    public void A_new_version_of_the_same_platform_is_allowed_with_a_warning()
    {
        var result = FanSupport.Evaluate("1824EMS1.109 (01.02.2026 08:00:00)");
        Assert.Equal(FanSupportLevel.SameFamily, result.Level);
        Assert.True(result.AllowsPercentControl);
        Assert.Contains("1824EMS1.109", result.Message);
        Assert.Contains("Plausibilität", result.Message);
    }

    [Fact]
    public void Another_platform_is_blocked()
    {
        var result = FanSupport.Evaluate("17L2EMS1.113 (01.01.2024 10:00:00)");
        Assert.Equal(FanSupportLevel.Unsupported, result.Level);
        Assert.False(result.AllowsPercentControl);
        Assert.Contains("17L2EMS1", result.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("unlesbar")]
    public void Unknown_firmware_is_blocked(string firmware)
    {
        var result = FanSupport.Evaluate(firmware);
        Assert.Equal(FanSupportLevel.Unknown, result.Level);
        Assert.False(result.AllowsPercentControl);
    }

    [Fact]
    public void The_user_can_release_a_version_after_testing_it()
    {
        Assert.Equal(FanSupportLevel.Unsupported, FanSupport.Evaluate("17L2EMS1.113").Level);
        var released = FanSupport.Evaluate("17L2EMS1.113 (01.01.2024 10:00:00)", new[] { "17L2EMS1.113" });
        Assert.Equal(FanSupportLevel.Verified, released.Level);
        Assert.True(released.AllowsPercentControl);
    }

    [Fact]
    public void The_real_curve_of_the_test_device_is_plausible()
    {
        var real = new byte[] { 0x00, 0x19, 0x23, 0x2C, 0x3A, 0x46, 0x4B };
        Assert.True(FanPlan.IsPlausible(new FanBackup(real, real, 0x0D)));
    }

    [Fact]
    public void Random_looking_registers_are_not_plausible()
    {
        var good = new byte[] { 0, 25, 35, 44, 58, 70, 75 };
        Assert.False(FanPlan.IsPlausible(new FanBackup(new byte[] { 0x80, 0x10, 0xFF, 0x00, 0x33, 0x01, 0x90 }, good, 0)));   // fallend, über 150
        Assert.False(FanPlan.IsPlausible(new FanBackup(good, new byte[] { 0, 25, 35, 20, 58, 70, 75 }, 0)));                 // eine Stufe fällt
        Assert.False(FanPlan.IsPlausible(new FanBackup(good, new byte[] { 0, 25, 35 }, 0)));                                  // falsche Länge
    }
}
