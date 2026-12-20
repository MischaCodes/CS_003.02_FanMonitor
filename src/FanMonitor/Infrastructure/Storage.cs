using System.Globalization;
using System.IO;

namespace FanMonitor.Infrastructure;

/// <summary>
/// Ablage der Programmdaten (gemerkte Einstellungen, Sicherung der Lüfterkennlinie, Ereignisprotokoll). Die Daten liegen –
/// wie bei den anderen Projekten – getrennt vom Programm im Datenordner unter MWG_DATASPACE.
/// </summary>
public static class Storage
{
    /// <summary>Name des Projektordners im Datenbereich.</summary>
    private const string ProjectName = "CS_003.02_FanMonitor";

    /// <summary>Schützt die Protokolldatei vor gleichzeitigem Schreiben aus mehreren Threads.</summary>
    private static readonly object LogLock = new();

    /// <summary>
    /// Datenordner: %MWG_DATASPACE%\CS_003.02_FanMonitor.
    /// Ist die Umgebungsvariable nicht gesetzt, wird D:\Dataspace verwendet.
    /// </summary>
    public static string DataDir
    {
        get
        {
            var root = Environment.GetEnvironmentVariable("MWG_DATASPACE");
            if (string.IsNullOrWhiteSpace(root))
            {
                root = @"D:\Dataspace";
            }
            return Path.Combine(root, ProjectName);
        }
    }

    /// <summary>Pfad der Protokolldatei mit den Lüfter-Ereignissen (Einschalten, Zurückstellen, Fehler).</summary>
    public static string LogFile => Path.Combine(DataDir, "ereignisse.log");

    /// <summary>Datei, in der die gewählte Dauer des Zeitlimits (Minuten) gemerkt wird.</summary>
    private static string BoostMinutesFile => Path.Combine(DataDir, "cooler-boost-minuten.txt");

    /// <summary>Datei, in der die zuletzt gewählte Drehzahl (Prozent) gemerkt wird.</summary>
    private static string PercentFile => Path.Combine(DataDir, "luefter-prozent.txt");

    /// <summary>Datei mit der Sicherung der Lüfterkennlinie; existiert nur, solange eine feste Drehzahl eingestellt ist.</summary>
    public static string FanBackupFile => Path.Combine(DataDir, "luefter-sicherung.txt");

    /// <summary>Datei, in der die höchsten gesehenen Lüfterdrehzahlen (Prozessor, Grafik) gemerkt werden.</summary>
    private static string FanMaxFile => Path.Combine(DataDir, "luefter-maximum.txt");

    /// <summary>Marker-Datei: existiert, solange dieses Programm Cooler Boost eingeschaltet hat (Absturzschutz).</summary>
    public static string BoostMarkerFile => Path.Combine(DataDir, "cooler-boost-an.marker");

    /// <summary>Liest eine ganze Zahl aus einer Textdatei; null, wenn die Datei fehlt oder unlesbar ist.</summary>
    private static int? ReadInt(string file)
    {
        try
        {
            return int.TryParse(File.ReadAllText(file).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
        }
        catch (Exception)
        {
            return null;   // Datei fehlt oder Laufwerk nicht da: Voreinstellung verwenden.
        }
    }

    /// <summary>Schreibt eine Zahl in eine Textdatei. Schreibfehler werden bewusst ignoriert (nur eine Komfortfunktion).</summary>
    private static void WriteInt(string file, int value)
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(file, value.ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception)
        {
            // Absichtlich ignoriert.
        }
    }

    /// <summary>Datei mit Position und „Immer sichtbar“-Einstellung des Fensters („links oben immer-sichtbar“).</summary>
    private static string WindowFile => Path.Combine(DataDir, "fenster.txt");

    /// <summary>Liest Position und „Immer sichtbar“ des Fensters; null, wenn nichts gespeichert oder unlesbar ist.</summary>
    public static (double Left, double Top, bool Topmost)? LoadWindow()
    {
        try
        {
            var parts = File.ReadAllText(WindowFile).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 3
                && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var left)
                && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var top)
                && bool.TryParse(parts[2], out var topmost))
            {
                return (left, top, topmost);
            }
        }
        catch (Exception)
        {
            // Datei fehlt oder Laufwerk nicht da: Standardposition verwenden.
        }
        return null;
    }

    /// <summary>Merkt Position und „Immer sichtbar“. Schreibfehler werden bewusst ignoriert (nur eine Komfortfunktion).</summary>
    public static void SaveWindow(double left, double top, bool topmost)
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(WindowFile, string.Create(CultureInfo.InvariantCulture, $"{left:0.#} {top:0.#} {topmost}"));
        }
        catch (Exception)
        {
            // Absichtlich ignoriert.
        }
    }

    /// <summary>Löscht die gemerkte Fensterposition (das Fenster erscheint wieder oben rechts), behält aber „Immer sichtbar“.</summary>
    public static void ForgetPosition(bool topmost)
    {
        try
        {
            File.WriteAllText(WindowFile, $"NaN NaN {topmost}");
        }
        catch (Exception)
        {
            // Absichtlich ignoriert.
        }
    }

    /// <summary>Liest die zuletzt gewählte Dauer des Zeitlimits in Minuten; null, wenn nichts gespeichert ist.</summary>
    public static int? LoadBoostMinutes() => ReadInt(BoostMinutesFile);

    /// <summary>Merkt die gewählte Dauer des Zeitlimits (0 = unbegrenzt).</summary>
    public static void SaveBoostMinutes(int minutes) => WriteInt(BoostMinutesFile, minutes);

    /// <summary>Liest die zuletzt gewählte Drehzahl in Prozent; null, wenn nichts gespeichert ist.</summary>
    public static int? LoadPercent() => ReadInt(PercentFile);

    /// <summary>Merkt die gewählte Drehzahl in Prozent.</summary>
    public static void SavePercent(int percent) => WriteInt(PercentFile, percent);

    /// <summary>
    /// Liest die vom Benutzer freigegebenen Controller-Firmware-Versionen aus <c>luefter-freigabe.txt</c> (eine je Zeile,
    /// Zeilen mit „#“ sind Kommentare). Leer, wenn die Datei fehlt.
    /// </summary>
    public static IReadOnlyList<string> LoadApprovedFirmware()
    {
        try
        {
            return File.ReadAllLines(Path.Combine(DataDir, "luefter-freigabe.txt"))
                .Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToArray();
        }
        catch (Exception)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>Liest die gemerkten Höchstdrehzahlen („cpu gpu“); null, wenn nichts gespeichert ist.</summary>
    public static (int Cpu, int Gpu)? LoadFanMax()
    {
        try
        {
            var parts = File.ReadAllText(FanMaxFile).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length == 2 && int.TryParse(parts[0], out var cpu) && int.TryParse(parts[1], out var gpu) ? (cpu, gpu) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Merkt die höchsten gesehenen Lüfterdrehzahlen. Schreibfehler werden bewusst ignoriert.</summary>
    public static void SaveFanMax(int cpu, int gpu)
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(FanMaxFile, $"{cpu} {gpu}");
        }
        catch (Exception)
        {
            // Absichtlich ignoriert: nur eine Komfortfunktion.
        }
    }

    /// <summary>
    /// Hängt eine Zeile an das Protokoll an. Fehler beim Schreiben (z. B. Datenlaufwerk fehlt)
    /// werden bewusst verschluckt: Ein Protokollproblem darf die Lüftersteuerung nicht stoppen.
    /// </summary>
    public static void AppendLog(string line)
    {
        try
        {
            lock (LogLock)
            {
                Directory.CreateDirectory(DataDir);
                File.AppendAllText(LogFile, line + Environment.NewLine);
            }
        }
        catch (Exception)
        {
            // Absichtlich ignoriert, siehe Zusammenfassung oben.
        }
    }
}
