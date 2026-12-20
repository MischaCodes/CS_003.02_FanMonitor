namespace FanMonitor.Domain;

/// <summary>
/// Texte für die Anzeige der Lüfter. Reine Logik ohne Oberfläche, damit sie einzeln getestet werden kann.
/// </summary>
public static class FanDisplay
{
    /// <summary>Text für einen Lüfter: „1533 U/min · 27 %“, ohne Prozentwert nur die Drehzahl, „–“ wenn nicht lesbar.</summary>
    public static string Fan(int? rpm, int? percent) =>
        rpm is { } r ? (percent is { } p ? $"{r} U/min · {p} %" : $"{r} U/min") : "–";

    /// <summary>Text für eine Temperatur: „55 °C“ oder „–“, wenn nicht lesbar.</summary>
    public static string Temperature(int? celsius) => celsius is { } c ? $"{c} °C" : "–";

    /// <summary>Wahr, wenn die Lüfter gerade von diesem Programm festgesetzt sind (feste Drehzahl oder Cooler Boost).</summary>
    public static bool IsOverrideActive(FanState? state) =>
        state is not null && (state.CoolerBoost == true || state.FixedPercent is not null);

    /// <summary>
    /// Text für den Betriebszustand: „Automatik“, „Cooler Boost (Maximum)“ oder „Fest 70 %“, bei aktivem Eingriff mit der
    /// Restzeit des Zeitlimits bzw. „ohne Zeitlimit“.
    /// </summary>
    /// <param name="state">Der aktuelle Lüfterzustand.</param>
    /// <param name="remaining">Restzeit bis zum automatischen Zurückschalten; null = kein Countdown.</param>
    public static string Mode(FanState state, TimeSpan? remaining)
    {
        if (!state.Available)
        {
            return "Nicht verfügbar";
        }
        var left = remaining is { } r ? $", noch {BoostTimer.Format(r)} (Min:Sek)" : ", ohne Zeitlimit";
        if (state.FixedPercent is { } fixedPercent)
        {
            return $"Fest {fixedPercent} %{left}";
        }
        return state.CoolerBoost switch
        {
            true => $"Cooler Boost (Maximum){left}",
            false => "Automatik",
            _ => "Zustand unbekannt"
        };
    }

    /// <summary>Beschriftung des Hauptknopfs: zurück auf Automatik oder die gewählte Drehzahl festsetzen.</summary>
    /// <param name="state">Der aktuelle Lüfterzustand.</param>
    /// <param name="selectedPercent">Die im Auswahlfeld gewählte Drehzahl.</param>
    public static string ButtonText(FanState? state, int selectedPercent) =>
        IsOverrideActive(state)
            ? "Zurück auf Automatik"
            : (selectedPercent >= FanPlan.MaxPercent ? "Cooler Boost einschalten (100 %)" : $"Lüfter auf {selectedPercent} % festsetzen");

    /// <summary>Text für die Auswahl der Drehzahl: „100 % (Maximum)“ oder „80 %“.</summary>
    public static string PercentItem(int percent) => percent >= FanPlan.MaxPercent ? "100 % (Maximum)" : $"{percent} %";

    /// <summary>Text für die Auswahl des Zeitlimits: „10 Min.“ oder „unbegrenzt“.</summary>
    public static string MinutesItem(int minutes) => minutes <= 0 ? "unbegrenzt" : $"{minutes} Min.";
}
