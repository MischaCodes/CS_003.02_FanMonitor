namespace FanMonitor.Domain;

/// <summary>
/// Zustand der Lüfter und des Cooler-Boost-Modus (Lüfter auf Höchstdrehzahl), gelesen über die MSI-Schnittstelle.
/// </summary>
/// <param name="Available">Wahr, wenn die MSI-Schnittstelle erreichbar ist (setzt Administratorrechte voraus).</param>
/// <param name="CpuRpm">Drehzahl des Prozessorlüfters in U/min; null, wenn nicht lesbar.</param>
/// <param name="GpuRpm">Drehzahl des Grafiklüfters in U/min; null, wenn nicht lesbar.</param>
/// <param name="CoolerBoost">Wahr, wenn Cooler Boost eingeschaltet ist; null, wenn nicht lesbar.</param>
/// <param name="Message">Erklärung, warum die Lüfter nicht verfügbar sind (leer, wenn alles in Ordnung ist).</param>
/// <param name="CpuTemperature">Prozessortemperatur in °C laut Embedded Controller; null, wenn nicht lesbar.</param>
/// <param name="GpuTemperature">Grafikchip-Temperatur in °C laut Embedded Controller; null, wenn nicht lesbar.</param>
/// <param name="Battery">Akkudaten laut Embedded Controller; null, wenn nicht lesbar.</param>
/// <param name="Firmware">Firmware-Version und Build-Datum des Embedded Controllers; leer, wenn nicht lesbar.</param>
/// <param name="CpuPercent">Prozessorlüfter in Prozent der Höchstdrehzahl (aus der Drehzahl errechnet); null, wenn unbekannt.</param>
/// <param name="GpuPercent">Grafiklüfter in Prozent der Höchstdrehzahl; null, wenn unbekannt.</param>
/// <param name="FixedPercent">Feste Drehzahl in Prozent, die dieses Programm gerade eingestellt hat; null = keine feste Drehzahl.</param>
public sealed record FanState(
    bool Available, int? CpuRpm, int? GpuRpm, bool? CoolerBoost, string Message,
    int? CpuTemperature = null, int? GpuTemperature = null, EcBattery? Battery = null, string Firmware = "",
    int? CpuPercent = null, int? GpuPercent = null, int? FixedPercent = null);

/// <summary>
/// Akkudaten, wie sie der Embedded Controller des Laptops meldet (genauer als Windows, das z. B. 91 statt 92 % zeigt).
/// </summary>
/// <param name="DesignMah">Entwurfskapazität des neuen Akkus in mAh.</param>
/// <param name="FullMah">Tatsächliche Kapazität bei voller Ladung in mAh (sinkt mit dem Alter).</param>
/// <param name="RemainingMah">Aktuelle Restladung in mAh.</param>
/// <param name="NominalMillivolts">Nennspannung in mV.</param>
/// <param name="Millivolts">Aktuelle Spannung in mV.</param>
public sealed record EcBattery(int DesignMah, int FullMah, int RemainingMah, int NominalMillivolts, int Millivolts)
{
    /// <summary>Ladezustand in Prozent der aktuellen Vollkapazität.</summary>
    public double ChargePercent => FullMah > 0 ? 100.0 * RemainingMah / FullMah : 0;

    /// <summary>Verschleiß in Prozent: um wie viel die Vollkapazität unter der Entwurfskapazität liegt.</summary>
    public double WearPercent => DesignMah > 0 ? Math.Max(0, 100.0 * (1 - (double)FullMah / DesignMah)) : 0;
}
