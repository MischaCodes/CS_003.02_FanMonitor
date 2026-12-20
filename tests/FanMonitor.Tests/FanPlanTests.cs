using FanMonitor.Domain;
using Xunit;

namespace FanMonitor.Tests;

/// <summary>Tests der Regeln für die feste Lüfterdrehzahl (Untergrenze, Sicherung, Prozentrechnung).</summary>
public class FanPlanTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(25)]
    [InlineData(59)]
    [InlineData(-10)]
    public void Too_low_percentages_are_rejected_with_an_explanation(int percent)
    {
        Assert.False(FanPlan.IsValid(percent));
        var message = FanPlan.Validate(percent);
        Assert.NotNull(message);
        Assert.Contains("60", message);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(75)]
    [InlineData(99)]
    [InlineData(100)]
    public void Percentages_from_sixty_to_one_hundred_are_accepted(int percent)
    {
        Assert.True(FanPlan.IsValid(percent));
        Assert.Null(FanPlan.Validate(percent));
    }

    [Fact]
    public void More_than_one_hundred_percent_is_rejected()
    {
        Assert.False(FanPlan.IsValid(101));
        Assert.NotNull(FanPlan.Validate(150));
    }

    [Fact]
    public void Selectable_steps_count_down_from_one_hundred_in_fives_and_are_all_valid()
    {
        Assert.Equal(new[] { 100, 95, 90, 85, 80, 75, 70, 65, 60 }, FanPlan.Steps);
        Assert.All(FanPlan.Steps, p => Assert.True(FanPlan.IsValid(p)));
    }

    [Fact]
    public void Only_one_hundred_percent_uses_cooler_boost()
    {
        Assert.True(FanPlan.UsesCoolerBoost(100));
        Assert.False(FanPlan.UsesCoolerBoost(99));
        Assert.False(FanPlan.UsesCoolerBoost(60));
    }

    [Fact]
    public void Backup_survives_a_round_trip_through_text()
    {
        var backup = new FanBackup(
            new byte[] { 0, 0, 0x19, 0x23, 0x2C, 0x3A, 0x46 },
            new byte[] { 1, 2, 3, 4, 5, 6, 0xFF },
            0x0D);
        var text = backup.Serialize();
        Assert.Equal("mode=0D;cpu=00,00,19,23,2C,3A,46;gpu=01,02,03,04,05,06,FF", text);

        var back = FanBackup.TryParse(text);
        Assert.NotNull(back);
        Assert.Equal(backup.Cpu, back!.Cpu);
        Assert.Equal(backup.Gpu, back.Gpu);
        Assert.Equal(backup.Mode, back.Mode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Müll")]
    [InlineData("mode=0D;cpu=00,00;gpu=00,00")]                                        // zu wenige Stufen
    [InlineData("mode=ZZ;cpu=00,00,00,00,00,00,00;gpu=00,00,00,00,00,00,00")]          // kein Hexwert
    [InlineData("cpu=00,00,00,00,00,00,00;gpu=00,00,00,00,00,00,00")]                  // Modus fehlt
    public void Broken_backup_text_is_rejected(string text)
    {
        Assert.Null(FanBackup.TryParse(text));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(2850, 50)]
    [InlineData(5700, 100)]
    [InlineData(9000, 100)]    // nie über 100 %
    public void Percent_is_relative_to_the_maximum_rpm(int rpm, int expected)
    {
        Assert.Equal(expected, FanScale.Percent(rpm, 5700));
    }

    [Fact]
    public void Unknown_rpm_gives_no_percentage()
    {
        Assert.Null(FanScale.Percent(null, 5700));
    }

    [Fact]
    public void Scale_learns_higher_maximum_but_never_lowers_it()
    {
        var scale = new FanScale();
        Assert.Equal(FanScale.DefaultMaxRpm, scale.CpuMax);

        Assert.True(scale.Observe(6000, 5000));
        Assert.Equal(6000, scale.CpuMax);
        Assert.Equal(FanScale.DefaultMaxRpm, scale.GpuMax);

        Assert.False(scale.Observe(3000, 3000));
        Assert.Equal(6000, scale.CpuMax);
        Assert.Equal(60, scale.CpuPercent(3600));
    }

    [Fact]
    public void Scale_ignores_absurd_values()
    {
        var scale = new FanScale();
        Assert.False(scale.Observe(65000, 65000));
        scale.Load(10, 99999);
        Assert.Equal(FanScale.DefaultMaxRpm, scale.CpuMax);
        Assert.Equal(FanScale.DefaultMaxRpm, scale.GpuMax);
    }
}
