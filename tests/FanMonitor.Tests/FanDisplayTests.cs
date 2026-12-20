using FanMonitor.Domain;
using Xunit;

namespace FanMonitor.Tests;

/// <summary>Prüft die Texte der Anzeige (ohne Oberfläche und ohne Hardware).</summary>
public class FanDisplayTests
{
    /// <summary>Baut einen Lüfterzustand für die Tests.</summary>
    private static FanState State(bool available = true, bool? boost = false, int? fixedPercent = null) =>
        new(available, 1500, 1400, boost, "", FixedPercent: fixedPercent);

    [Theory]
    [InlineData(1533, 27, "1533 U/min · 27 %")]
    [InlineData(1533, null, "1533 U/min")]
    [InlineData(null, 27, "–")]
    [InlineData(null, null, "–")]
    public void FanText(int? rpm, int? percent, string expected) => Assert.Equal(expected, FanDisplay.Fan(rpm, percent));

    [Theory]
    [InlineData(55, "55 °C")]
    [InlineData(null, "–")]
    public void TemperatureText(int? celsius, string expected) => Assert.Equal(expected, FanDisplay.Temperature(celsius));

    [Fact]
    public void AutomaticModeHasNoCountdown() =>
        Assert.Equal("Automatik", FanDisplay.Mode(State(boost: false), TimeSpan.FromMinutes(3)));

    [Fact]
    public void CoolerBoostShowsRemainingTime() =>
        Assert.Equal("Cooler Boost (Maximum), noch 09:41 (Min:Sek)", FanDisplay.Mode(State(boost: true), TimeSpan.FromSeconds(581)));

    [Fact]
    public void CoolerBoostWithoutLimit() =>
        Assert.Equal("Cooler Boost (Maximum), ohne Zeitlimit", FanDisplay.Mode(State(boost: true), null));

    [Fact]
    public void FixedPercentShowsValueAndRemainingTime() =>
        Assert.Equal("Fest 70 %, noch 01:05 (Min:Sek)", FanDisplay.Mode(State(boost: false, fixedPercent: 70), TimeSpan.FromSeconds(65)));

    [Fact]
    public void UnavailableAndUnknown()
    {
        Assert.Equal("Nicht verfügbar", FanDisplay.Mode(State(available: false), null));
        Assert.Equal("Zustand unbekannt", FanDisplay.Mode(State(boost: null), null));
    }

    [Fact]
    public void OverrideIsActiveForBoostOrFixedPercent()
    {
        Assert.False(FanDisplay.IsOverrideActive(null));
        Assert.False(FanDisplay.IsOverrideActive(State(boost: false)));
        Assert.True(FanDisplay.IsOverrideActive(State(boost: true)));
        Assert.True(FanDisplay.IsOverrideActive(State(boost: false, fixedPercent: 80)));
    }

    [Fact]
    public void ButtonTextFollowsState()
    {
        Assert.Equal("Lüfter auf 80 % festsetzen", FanDisplay.ButtonText(State(boost: false), 80));
        Assert.Equal("Cooler Boost einschalten (100 %)", FanDisplay.ButtonText(State(boost: false), 100));
        Assert.Equal("Zurück auf Automatik", FanDisplay.ButtonText(State(boost: true), 80));
    }

    [Fact]
    public void SelectionTexts()
    {
        Assert.Equal("100 % (Maximum)", FanDisplay.PercentItem(100));
        Assert.Equal("65 %", FanDisplay.PercentItem(65));
        Assert.Equal("unbegrenzt", FanDisplay.MinutesItem(0));
        Assert.Equal("10 Min.", FanDisplay.MinutesItem(10));
    }
}
