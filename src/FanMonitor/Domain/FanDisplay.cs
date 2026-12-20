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

    /// <summary>Nur die Drehzahl als Zahl für die große Anzeige: „1533“ oder „–“, wenn nicht lesbar.</summary>
    public static string Rpm(int? rpm) => rpm is { } r ? r.ToString(System.Globalization.CultureInfo.InvariantCulture) : "–";

    /// <summary>Prozentwert für die Anzeige unter der Drehzahl: „27 %“ oder leer, wenn unbekannt.</summary>
    public static string Percent(int? percent) => percent is { } p ? $"{p} %" : "";

    /// <summary>Stufen für die Farbe der Temperatur.</summary>
    public enum TemperatureLevel
    {
        /// <summary>Nicht lesbar.</summary>
        Unknown,

        /// <summary>Unauffällig (unter 70 °C).</summary>
        Normal,

        /// <summary>Warm (70 bis 84 °C).</summary>
        Warm,

        /// <summary>Heiß (ab 85 °C).</summary>
        Hot
    }

    /// <summary>Ordnet eine Temperatur einer Farbstufe zu.</summary>
    public static TemperatureLevel LevelOf(int? celsius) => celsius switch
    {
        null => TemperatureLevel.Unknown,
        < 70 => TemperatureLevel.Normal,
        < 85 => TemperatureLevel.Warm,
        _ => TemperatureLevel.Hot
    };

    /// <summary>Kurzer Betriebszustand für die Marke oben rechts: „AUTO“, „BOOST“, „FEST 70 %“ oder „–“.</summary>
    public static string ModeShort(FanState state)
    {
        if (!state.Available)
        {
            return "–";
        }
        if (state.FixedPercent is { } fixedPercent)
        {
            return $"FEST {fixedPercent} %";
        }
        return state.CoolerBoost switch { true => "BOOST", false => "AUTO", _ => "–" };
    }

    /// <summary>Zeile zum Zeitlimit: „noch 09:41“ bei laufendem Countdown, „ohne Zeitlimit“ bei aktivem Eingriff, sonst leer.</summary>
    public static string Limit(FanState state, TimeSpan? remaining)
    {
        if (!IsOverrideActive(state))
        {
            return "";
        }
        return remaining is { } r ? $"Zurück auf Automatik in {BoostTimer.Format(r)}" : "ohne Zeitlimit";
    }

    /// <summary>
    /// Kurze Angabe zur Controller-Firmware für das Kontextmenü: „Firmware 1824EMS1.108: getestet, feste Drehzahl freigegeben“,
    /// bei nicht getesteter oder gesperrter Firmware die entsprechende Einschränkung, ohne Lesezugriff „Firmware: unbekannt“.
    /// </summary>
    /// <param name="state">Der aktuelle Lüfterzustand (enthält die Firmware); null, solange noch nichts gelesen ist.</param>
    /// <param name="approvedByUser">Vom Benutzer freigegebene Firmware-Versionen (aus <c>luefter-freigabe.txt</c>).</param>
    public static string FirmwareInfo(FanState? state, IEnumerable<string>? approvedByUser = null)
    {
        if (state is not { Available: true } || state.Firmware.Length == 0)
        {
            return "Firmware: unbekannt";
        }
        var version = FanSupport.Parse(state.Firmware).Version;
        var level = FanSupport.Evaluate(state.Firmware, approvedByUser).Level;
        return level switch
        {
            FanSupportLevel.Verified => $"Firmware {version}: getestet, feste Drehzahl freigegeben",
            FanSupportLevel.SameFamily => $"Firmware {version}: nicht getestet, eingeschränkt freigegeben",
            _ => $"Firmware {version}: nicht getestet, nur 100 % möglich"
        };
    }
}
