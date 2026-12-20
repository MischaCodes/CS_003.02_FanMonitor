using FanMonitor.Domain;
using Xunit;

namespace FanMonitor.Tests;

/// <summary>Tests der Zeitbegrenzung für Cooler Boost (reine Zeitlogik, ohne Hardware und ohne echtes Warten).</summary>
public class BoostTimerTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0);

    [Fact]
    public void DefaultIsTenMinutesAndNotRunning()
    {
        var timer = new BoostTimer();
        Assert.Equal(10, timer.Minutes);
        Assert.False(timer.IsRunning);
        Assert.Null(timer.Remaining(T0));
    }

    [Theory]
    [InlineData(-5, 0)]
    [InlineData(0, 0)]
    [InlineData(30, 30)]
    [InlineData(59, 59)]
    [InlineData(60, 59)]
    [InlineData(500, 59)]
    public void MinutesAreClampedToZeroToFiftyNine(int input, int expected)
    {
        var timer = new BoostTimer { Minutes = input };
        Assert.Equal(expected, timer.Minutes);
    }

    [Fact]
    public void CountsDownAndExpires()
    {
        var timer = new BoostTimer { Minutes = 2 };
        timer.Start(T0);

        Assert.True(timer.IsRunning);
        Assert.Equal(TimeSpan.FromMinutes(2), timer.Remaining(T0));
        Assert.Equal(TimeSpan.FromSeconds(30), timer.Remaining(T0.AddSeconds(90)));
        Assert.False(timer.IsExpired(T0.AddSeconds(119)));
        Assert.True(timer.IsExpired(T0.AddSeconds(120)));
        Assert.Equal(TimeSpan.Zero, timer.Remaining(T0.AddMinutes(10)));   // nie negativ
    }

    [Fact]
    public void ZeroMinutesMeansUnlimited()
    {
        var timer = new BoostTimer { Minutes = 0 };
        timer.Start(T0);

        Assert.False(timer.IsRunning);
        Assert.False(timer.IsExpired(T0.AddDays(1)));
    }

    [Fact]
    public void StartAgainRestartsAndStopEnds()
    {
        var timer = new BoostTimer { Minutes = 5 };
        timer.Start(T0);
        timer.Start(T0.AddMinutes(3));   // neu gestartet, z. B. weil die Dauer geändert wurde
        Assert.Equal(TimeSpan.FromMinutes(5), timer.Remaining(T0.AddMinutes(3)));

        timer.Stop();
        Assert.False(timer.IsRunning);
        Assert.False(timer.IsExpired(T0.AddHours(1)));
    }

    [Fact]
    public void ChangingToUnlimitedWhileRunningEndsTheCountdown()
    {
        var timer = new BoostTimer { Minutes = 5 };
        timer.Start(T0);
        timer.Minutes = 0;
        timer.Start(T0.AddMinutes(1));   // so ruft der Dienst es nach einer Änderung auf
        Assert.False(timer.IsRunning);
    }

    [Theory]
    [InlineData(0, "00:00")]
    [InlineData(1, "00:01")]
    [InlineData(61, "01:01")]
    [InlineData(581, "09:41")]
    [InlineData(600, "10:00")]
    [InlineData(3539, "58:59")]
    public void FormatsAsMinutesColonSeconds(int seconds, string expected)
    {
        Assert.Equal(expected, BoostTimer.Format(TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void FormatRoundsPartialSecondsUpAndIgnoresNegative()
    {
        Assert.Equal("00:01", BoostTimer.Format(TimeSpan.FromMilliseconds(300)));
        Assert.Equal("00:00", BoostTimer.Format(TimeSpan.FromSeconds(-4)));
    }
}
