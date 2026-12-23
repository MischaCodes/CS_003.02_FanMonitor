// Tests der Info-Texte: Jeder Abschnitt hat Überschrift und Text, Überschriften sind eindeutig.
using FanMonitor.Domain;
using Xunit;

namespace FanMonitor.Tests;

/// <summary>Tests für <see cref="InfoTexts"/>.</summary>
public class InfoTextsTests
{
    [Fact]
    public void Abschnitte_sind_vollstaendig_und_eindeutig()
    {
        Assert.NotEmpty(InfoTexts.Sections);
        Assert.All(InfoTexts.Sections, s =>
        {
            Assert.False(string.IsNullOrWhiteSpace(s.Heading));
            Assert.True(s.Text.Length > 20, s.Heading);
        });
        Assert.Equal(InfoTexts.Sections.Count, InfoTexts.Sections.Select(s => s.Heading).Distinct().Count());
    }

    [Fact]
    // Die Erklärung nennt die Grenzwerte, die auch die Anzeige und der Schutz verwenden.
    public void Grenzwerte_stehen_im_Text()
    {
        var all = string.Join(" ", InfoTexts.Sections.Select(s => s.Text));
        Assert.Contains("70 °C", all);
        Assert.Contains("85 °C", all);
        Assert.Contains("60 %", all);
    }
}
