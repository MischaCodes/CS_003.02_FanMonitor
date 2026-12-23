namespace FanMonitor.Domain;

/// <summary>Die Erklärtexte des Infofensters (Menü „Info …“): was die angezeigten Werte bedeuten. Ohne Oberfläche, daher testbar.</summary>
public static class InfoTexts
{
    /// <summary>Name der App für die Titelzeile.</summary>
    public const string AppTitle = "FanMonitor";

    /// <summary>Die Abschnitte in Anzeigereihenfolge: Überschrift und Text.</summary>
    public static readonly IReadOnlyList<(string Heading, string Text)> Sections =
    [
        ("Marke oben rechts",
            "Betriebszustand der Lüfter: AUTO heißt, der Controller des Laptops regelt selbst (Normalfall). FEST 70 % bedeutet, du hast eine feste Drehzahl eingestellt. BOOST ist Cooler Boost: alle Lüfter laufen mit Höchstdrehzahl. Darunter zählt ein Countdown die Zeit bis zur automatischen Rückkehr zu AUTO."),
        ("Prozessor und Grafik",
            "Zwei Karten, je für den Prozessor- und den Grafiklüfter: die Drehzahl in U/min (Umdrehungen pro Minute), daneben der Prozentwert im Verhältnis zur Höchstdrehzahl dieses Lüfters, darunter ein Balken. Die Höchstdrehzahl lernt das Programm beim Betrieb."),
        ("Temperatur",
            "Oben rechts in der Karte steht die Temperatur von Prozessor bzw. Grafik, aus dem Embedded Controller des Laptops: grün unter 70 °C, orange ab 70 °C, rot ab 85 °C."),
        ("Feste Drehzahl",
            "Das linke Auswahlfeld stellt eine feste Drehzahl ein: 60 bis 100 % in Fünferschritten. Unter 60 % wird aus Sicherheitsgründen nichts angeboten, weil das Gerät sonst überhitzen könnte. 100 % schaltet Cooler Boost ein, die echte Höchstdrehzahl."),
        ("Zeitlimit",
            "Das rechte Auswahlfeld legt fest, wie lange die feste Drehzahl gilt: 1 bis 59 Minuten oder unbegrenzt. Danach schaltet das Programm von selbst zurück auf Automatik; ein Countdown zeigt die Restzeit."),
        ("Zurück auf Automatik",
            "Beim Beenden, nach einem Absturz und beim nächsten Start stellt das Programm die automatische Regelung wieder her. Vor jedem Eingriff sichert es den alten Zustand und prüft danach, ob alles wieder stimmt."),
        ("Administratorrechte",
            "Die Lüfterschnittstelle antwortet nur mit Administratorrechten. Ohne sie zeigt das Fenster den Grund und einen Knopf „Als Administrator neu starten“; Windows fragt dann per UAC nach."),
        ("Firmware-Hinweis",
            "Getestet ist nur eine bestimmte Controller-Firmware des MSI Titan 18 HX. Bei einer anderen Version erscheint eine Warnung und die feste Drehzahl ist gesperrt (nur 100 % bleibt möglich), bis die Version in luefter-freigabe.txt im Datenordner eingetragen ist."),
        ("Ereignisprotokoll",
            "Jedes Einschalten, Zurückstellen und jeder Fehler steht in der Datei ereignisse.log im Datenordner.")
    ];
}
