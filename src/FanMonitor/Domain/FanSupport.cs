using System.Text.RegularExpressions;

namespace FanMonitor.Domain;

/// <summary>Wie weit die feste Lüfterdrehzahl in Prozent auf diesem Gerät freigegeben ist.</summary>
public enum FanSupportLevel
{
    /// <summary>Firmware nicht bekannt (noch nicht gelesen): nichts wird geschrieben.</summary>
    Unknown,

    /// <summary>Andere Controller-Plattform als die getestete: Register könnten etwas anderes bedeuten – gesperrt.</summary>
    Unsupported,

    /// <summary>Gleiche Plattform, aber andere Firmware-Version als die getesteten: erlaubt nach einer Plausibilitätsprüfung der Kennlinie.</summary>
    SameFamily,

    /// <summary>Genau diese Firmware wurde getestet (oder vom Benutzer freigegeben): voll freigegeben.</summary>
    Verified
}

/// <summary>Ergebnis der Prüfung der Firmware.</summary>
/// <param name="Level">Freigabestufe.</param>
/// <param name="Message">Erklärung für die Oberfläche; leer bei <see cref="FanSupportLevel.Verified"/>.</param>
public sealed record FanSupportResult(FanSupportLevel Level, string Message)
{
    /// <summary>Wahr, wenn die feste Drehzahl in Prozent überhaupt versucht werden darf.</summary>
    public bool AllowsPercentControl => Level is FanSupportLevel.Verified or FanSupportLevel.SameFamily;
}

/// <summary>
/// Schutzabfrage für die feste Lüfterdrehzahl. Die Register der Lüfterkennlinie im Embedded Controller sind nicht
/// dokumentiert; sie wurden an einem Gerät abgelesen und getestet. Eine andere Controller-Plattform könnte dieselben
/// Adressen anders belegen, und ein Schreibzugriff dorthin wäre gefährlich. Deshalb gibt es drei Stufen:
/// <list type="bullet">
/// <item><b>Geprüfte Firmware</b> (z. B. „1824EMS1.108“): voll freigegeben.</item>
/// <item><b>Gleiche Plattform, andere Version</b> (z. B. „1824EMS1.109“ nach einem BIOS-Update): erlaubt, aber nur, wenn die gelesene
/// Kennlinie plausibel aussieht (siehe <see cref="FanPlan.IsPlausible"/>), und mit Hinweis. Innerhalb einer Plattform bleiben die
/// Register in der Regel gleich; zusätzlich liest das Programm jeden geschriebenen Wert zurück und stellt bei Abweichung den alten
/// Zustand wieder her.</item>
/// <item><b>Andere Plattform</b> oder unbekannt: gesperrt. Anzeigen und Cooler Boost bleiben möglich.</item>
/// </list>
/// Eine neue Version lässt sich nach einem erfolgreichen Test (<c>--fan-percent-test</c>) freigeben, indem man sie in die Datei
/// <c>luefter-freigabe.txt</c> im Datenordner einträgt (eine Version pro Zeile).
/// </summary>
public static class FanSupport
{
    /// <summary>Plattformen (Teil der Firmware vor dem Punkt), für die die Registerbelegung getestet ist.</summary>
    public static readonly IReadOnlyList<string> TestedPlatforms = new[] { "1824EMS1" };

    /// <summary>Vollständige Firmware-Versionen, die getestet wurden.</summary>
    public static readonly IReadOnlyList<string> TestedVersions = new[] { "1824EMS1.108" };

    /// <summary>Zerlegt die Firmware-Angabe („1824EMS1.108 (27.06.2025 14:28:38)“) in Version und Plattform.</summary>
    /// <param name="firmware">Text aus dem Controller; darf Datum und Uhrzeit enthalten.</param>
    /// <returns>Die Version („1824EMS1.108“) und die Plattform („1824EMS1“); leere Texte, wenn nichts erkannt wurde.</returns>
    public static (string Version, string Platform) Parse(string firmware)
    {
        var match = Regex.Match(firmware ?? "", @"^\s*((\S+?)\.\d+)");
        return match.Success ? (match.Groups[1].Value, match.Groups[2].Value) : ("", "");
    }

    /// <summary>Beurteilt die Firmware.</summary>
    /// <param name="firmware">Firmware-Angabe des Controllers.</param>
    /// <param name="approvedByUser">Zusätzlich vom Benutzer freigegebene Versionen (aus <c>luefter-freigabe.txt</c>).</param>
    public static FanSupportResult Evaluate(string firmware, IEnumerable<string>? approvedByUser = null)
    {
        var (version, platform) = Parse(firmware);
        if (version.Length == 0)
        {
            return new FanSupportResult(FanSupportLevel.Unknown,
                "Die Controller-Firmware ist nicht lesbar – die feste Drehzahl ist aus Sicherheitsgründen gesperrt.");
        }
        bool Is(string v) => string.Equals(v, version, StringComparison.OrdinalIgnoreCase);
        if (TestedVersions.Any(Is) || (approvedByUser?.Any(a => Is(a.Trim())) ?? false))
        {
            return new FanSupportResult(FanSupportLevel.Verified, "");
        }
        if (TestedPlatforms.Any(p => string.Equals(p, platform, StringComparison.OrdinalIgnoreCase)))
        {
            return new FanSupportResult(FanSupportLevel.SameFamily,
                $"Die Controller-Firmware {version} ist neuer oder anders als die getesteten ({string.Join(", ", TestedVersions)}). " +
                "Die feste Drehzahl ist erlaubt, wird aber vor dem Schreiben auf Plausibilität geprüft – bitte Lüfter und Temperaturen beobachten.");
        }
        return new FanSupportResult(FanSupportLevel.Unsupported,
            $"Die feste Drehzahl ist für die Controller-Plattform {platform} nicht getestet und deshalb gesperrt " +
            $"(getestet: {string.Join(", ", TestedPlatforms)}). Anzeigen und Cooler Boost funktionieren weiter.");
    }
}
