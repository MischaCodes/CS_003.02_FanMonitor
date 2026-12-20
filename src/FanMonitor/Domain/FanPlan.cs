using System.Globalization;

namespace FanMonitor.Domain;

/// <summary>
/// Regeln für die feste Lüfterdrehzahl in Prozent. Alles hier ist reine Logik ohne Hardwarezugriff und deshalb
/// einzeln testbar. Die wichtigste Regel ist die Untergrenze: Eine zu niedrige feste Drehzahl könnte den Laptop bei Last
/// überhitzen lassen, darum wird jeder Wert unter <see cref="MinPercent"/> abgewiesen – in der Oberfläche (die Auswahl bietet
/// nur 60 bis 100 an) und zusätzlich hier, bevor etwas zum Controller geschickt wird.
/// </summary>
public static class FanPlan
{
    /// <summary>Kleinste erlaubte feste Drehzahl in Prozent.</summary>
    public const int MinPercent = 60;

    /// <summary>Größte Drehzahl in Prozent (100 = Höchstdrehzahl, wird über Cooler Boost geschaltet).</summary>
    public const int MaxPercent = 100;

    /// <summary>Voreinstellung der Auswahl.</summary>
    public const int DefaultPercent = 100;

    /// <summary>Abstand der wählbaren Stufen in Prozent.</summary>
    public const int Step = 5;

    /// <summary>
    /// Die wählbaren Drehzahlen von oben nach unten: 100, 95, 90 … 60. Die Oberfläche bietet nur diese Werte an
    /// (keine freie Eingabe); alle liegen innerhalb der erlaubten Grenzen.
    /// </summary>
    public static IReadOnlyList<int> Steps { get; } =
        Enumerable.Range(0, (MaxPercent - MinPercent) / Step + 1).Select(i => MaxPercent - i * Step).ToArray();

    /// <summary>Anzahl der Stufen der Lüfterkennlinie im Controller (je Lüfter 7 Register).</summary>
    public const int TableSize = 7;

    /// <summary>Wahr, wenn der Wert zwischen <see cref="MinPercent"/> und <see cref="MaxPercent"/> liegt.</summary>
    /// <param name="percent">Gewünschte Drehzahl in Prozent.</param>
    public static bool IsValid(int percent) => percent is >= MinPercent and <= MaxPercent;

    /// <summary>
    /// Prüft eine gewünschte Drehzahl und nennt den Grund, falls sie nicht erlaubt ist.
    /// </summary>
    /// <param name="percent">Gewünschte Drehzahl in Prozent.</param>
    /// <returns>Null, wenn der Wert erlaubt ist; sonst eine Erklärung.</returns>
    public static string? Validate(int percent) => percent switch
    {
        < MinPercent => $"{percent} % ist zu niedrig: Die feste Lüfterdrehzahl muss mindestens {MinPercent} % betragen, " +
                        "sonst könnte der Laptop bei Last überhitzen.",
        > MaxPercent => $"{percent} % ist zu hoch: Mehr als {MaxPercent} % gibt es nicht.",
        _ => null
    };

    /// <summary>Höchster Wert, der in der Kennlinie vorkommen darf (der Controller rechnet bis 150 %).</summary>
    public const int MaxTableValue = 150;

    /// <summary>
    /// Prüft, ob eine gelesene Kennlinie so aussieht, wie der Controller sie auf dem getesteten Gerät liefert: je sieben Werte
    /// von 0 bis 150, mit steigender Temperatur nie fallend. Bei einer anderen Registerbelegung wären die gelesenen Bytes
    /// meist Zufallswerte, die diese Prüfung nicht bestehen – dann wird nichts geschrieben.
    /// </summary>
    /// <param name="backup">Die gelesene Kennlinie.</param>
    public static bool IsPlausible(FanBackup backup) =>
        IsPlausibleTable(backup.Cpu) && IsPlausibleTable(backup.Gpu);

    private static bool IsPlausibleTable(byte[] table)
    {
        if (table.Length != TableSize || table.Any(v => v > MaxTableValue))
        {
            return false;
        }
        for (var i = 1; i < table.Length; i++)
        {
            if (table[i] < table[i - 1])
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Wahr, wenn der Wert die Höchstdrehzahl bedeutet und deshalb Cooler Boost benutzt wird.</summary>
    /// <param name="percent">Gewünschte Drehzahl in Prozent.</param>
    public static bool UsesCoolerBoost(int percent) => percent >= MaxPercent;
}

/// <summary>
/// Sicherung der Lüfterkennlinien (Prozessor- und Grafiklüfter) und des Lüftermodus-Registers, wie sie vor dem Eingriff
/// waren. Damit lässt sich nach dem festen Prozentwert exakt der alte Zustand wiederherstellen – auch nach einem Absturz,
/// weil die Sicherung als Text in einer Datei im Datenordner liegt.
/// </summary>
/// <param name="Cpu">Die sieben Stufen des Prozessorlüfters in Prozent.</param>
/// <param name="Gpu">Die sieben Stufen des Grafiklüfters in Prozent.</param>
/// <param name="Mode">Wert des Moduslregisters (Bit 7 = eigene Kennlinie aktiv).</param>
public sealed record FanBackup(byte[] Cpu, byte[] Gpu, byte Mode)
{
    /// <summary>Schreibt die Sicherung als eine Textzeile, z. B. „mode=0D;cpu=00,00,19,23,2C,3A,46;gpu=…“ (Hexwerte).</summary>
    public string Serialize() =>
        $"mode={Mode:X2};cpu={string.Join(',', Cpu.Select(b => b.ToString("X2")))};gpu={string.Join(',', Gpu.Select(b => b.ToString("X2")))}";

    /// <summary>Liest eine mit <see cref="Serialize"/> geschriebene Zeile.</summary>
    /// <param name="text">Der Text aus der Sicherungsdatei.</param>
    /// <returns>Die Sicherung, oder null, wenn der Text kaputt ist oder nicht zu je <see cref="FanPlan.TableSize"/> Werten passt.</returns>
    public static FanBackup? TryParse(string text)
    {
        try
        {
            var parts = text.Trim().Split(';').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
            byte[] Table(string key) => parts[key].Split(',').Select(h => byte.Parse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray();
            var backup = new FanBackup(Table("cpu"), Table("gpu"), byte.Parse(parts["mode"], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            return backup.Cpu.Length == FanPlan.TableSize && backup.Gpu.Length == FanPlan.TableSize ? backup : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}

/// <summary>
/// Rechnet die Lüfterdrehzahl in Prozent um. Der Controller meldet nur U/min; die Höchstdrehzahl hängt vom Lüfter ab.
/// Deshalb merkt sich die Klasse je Lüfter die höchste jemals gesehene Drehzahl (mit einem vernünftigen Startwert)
/// und gibt die aktuelle Drehzahl im Verhältnis dazu an. Je öfter Cooler Boost lief, desto genauer ist der Wert.
/// </summary>
public sealed class FanScale
{
    /// <summary>Startwert für die Höchstdrehzahl, bevor eine höhere gemessen wurde (bei diesem Gerät etwa 5700 U/min).</summary>
    public const int DefaultMaxRpm = 5700;

    private readonly object _lock = new();
    private int _cpuMax = DefaultMaxRpm;
    private int _gpuMax = DefaultMaxRpm;

    /// <summary>Höchste bekannte Drehzahl des Prozessorlüfters.</summary>
    public int CpuMax { get { lock (_lock) { return _cpuMax; } } }

    /// <summary>Höchste bekannte Drehzahl des Grafiklüfters.</summary>
    public int GpuMax { get { lock (_lock) { return _gpuMax; } } }

    /// <summary>Setzt die bekannten Höchstwerte (z. B. aus der gespeicherten Datei); unsinnige Werte werden ignoriert.</summary>
    public void Load(int cpuMax, int gpuMax)
    {
        lock (_lock)
        {
            _cpuMax = cpuMax is >= 1000 and <= 20000 ? cpuMax : DefaultMaxRpm;
            _gpuMax = gpuMax is >= 1000 and <= 20000 ? gpuMax : DefaultMaxRpm;
        }
    }

    /// <summary>Merkt neue Höchstwerte vor.</summary>
    /// <returns>Wahr, wenn sich ein Höchstwert geändert hat (dann lohnt sich das Speichern).</returns>
    public bool Observe(int? cpuRpm, int? gpuRpm)
    {
        lock (_lock)
        {
            var changed = false;
            if (cpuRpm is { } c && c > _cpuMax && c <= 20000) { _cpuMax = c; changed = true; }
            if (gpuRpm is { } g && g > _gpuMax && g <= 20000) { _gpuMax = g; changed = true; }
            return changed;
        }
    }

    /// <summary>Drehzahl in Prozent der Höchstdrehzahl (0 bis 100); null, wenn die Drehzahl unbekannt ist.</summary>
    public static int? Percent(int? rpm, int maxRpm) =>
        rpm is { } r && maxRpm > 0 ? Math.Clamp((int)Math.Round(100.0 * r / maxRpm), 0, 100) : null;

    /// <summary>Prozentwert des Prozessorlüfters.</summary>
    public int? CpuPercent(int? rpm) => Percent(rpm, CpuMax);

    /// <summary>Prozentwert des Grafiklüfters.</summary>
    public int? GpuPercent(int? rpm) => Percent(rpm, GpuMax);
}
