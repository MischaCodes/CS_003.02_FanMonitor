using System.IO;
using System.Windows;
using FanMonitor.Infrastructure;
using FanMonitor.Services;

namespace FanMonitor.Presentation;

/// <summary>
/// Einstiegspunkt der Anwendung. Zusätzlich gibt es Prüfmodi:
/// <list type="bullet">
/// <item><c>--test [Prozent]</c>: prüft die feste Lüfterdrehzahl an der echten Hardware (Standard 70 %, braucht Administratorrechte):
/// lehnt einen zu niedrigen Wert ab, stellt die Drehzahl für etwa 12 Sekunden ein, schaltet zurück und vergleicht die Lüfterkennlinie
/// mit dem Zustand vorher. Ergebnis in <c>fan-test.txt</c> im Datenordner.</item>
/// <item><c>--restart</c> (intern): Start durch das Programm selbst, z. B. mit Administratorrechten; wartet kurz auf das Ende
/// der alten Instanz. Das Programm läuft sonst nur einmal (Singleton).</item>
/// <item><c>--snapshot &lt;Datei.png&gt; [--demo [Prozent]]</c>: öffnet das Fenster, speichert es nach wenigen Sekunden als Bild und
/// beendet das Programm (ohne Einzelinstanz-Prüfung und ohne Lüftereingriff). Mit <c>--demo</c> zeigt es feste Beispielwerte
/// (optional mit fester Drehzahl), so lässt sich das Aussehen auch ohne Administratorrechte prüfen.</item>
/// </list>
/// </summary>
public partial class App : System.Windows.Application
{
    /// <summary>Eindeutiger Name der Einzelinstanz-Sperre.</summary>
    private const string InstanceName = "CS_003.02_FanMonitor";

    /// <summary>Hält die Sperre, solange das Programm läuft.</summary>
    private SingleInstance? _single;

    /// <summary>Wertet die Kommandozeile aus und öffnet das Fenster oder führt den Prüfmodus aus.</summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Contains("--test"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = TestAsync(int.TryParse(ArgumentAfter(e.Args, "--test"), out var percent) ? percent : 70);
            return;
        }

        // Einzelinstanz: Läuft schon eine, holt ein zweiter Start deren Fenster nach vorn und beendet sich. Der Bildmodus
        // ist ausgenommen, damit er neben dem laufenden Programm funktioniert.
        var snapshot = ArgumentAfter(e.Args, "--snapshot");
        var demo = e.Args.Contains("--demo");
        if (snapshot is null)
        {
            _single = SingleInstance.TryAcquire(InstanceName, e.Args.Contains("--restart") ? TimeSpan.FromSeconds(10) : null);
            if (_single is null)
            {
                Shutdown();
                return;
            }
            _single.ShowRequested += () => Dispatcher.BeginInvoke(ShowExisting);
        }

        var window = new MainWindow();
        MainWindow = window;
        window.Show();

        // Sicherheitsnetz für die Lüfter: Stürzt das Programm durch eine unbehandelte Ausnahme ab oder wird der Prozess
        // regulär beendet, werden die Lüfter vorher zurückgestellt. (Hartes Beenden wie Task-Manager oder Stromausfall
        // fängt keine Ausnahme ab; dafür gibt es Marker und Sicherung, die der nächste Start auswertet.)
        DispatcherUnhandledException += (_, _) => window.RestoreFans();
        AppDomain.CurrentDomain.UnhandledException += (_, _) => window.RestoreFans();
        TaskScheduler.UnobservedTaskException += (_, _) => window.RestoreFans();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => window.RestoreFans();

        if (snapshot is not null)
        {
            if (demo)
            {
                window.ShowDemo(int.TryParse(ArgumentAfter(e.Args, "--demo"), out var demoPercent) ? demoPercent : null);
            }
            _ = window.SaveSnapshotAsync(snapshot);
        }
    }

    /// <summary>Holt das Fenster dieser Instanz nach vorn, wenn ein zweiter Start darum bittet.</summary>
    private void ShowExisting()
    {
        if (MainWindow is not { } window)
        {
            return;
        }
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }
        window.Show();
        window.Activate();
    }

    /// <summary>Gibt die Einzelinstanz-Sperre frei.</summary>
    protected override void OnExit(ExitEventArgs e)
    {
        _single?.Dispose();
        base.OnExit(e);
    }

    /// <summary>Liefert das Argument, das direkt auf <paramref name="name"/> folgt, oder null.</summary>
    private static string? ArgumentAfter(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    /// <summary>
    /// Prüft die feste Lüfterdrehzahl durchgängig über den <see cref="FanService"/> (also einschließlich Sicherung, Zeitlimit
    /// und Zurückstellen) und schreibt jeden Schritt in den Bericht <c>fan-test.txt</c>.
    /// </summary>
    /// <param name="percent">Zu testende Drehzahl, 60 bis 99.</param>
    private static async Task TestAsync(int percent)
    {
        var lines = new List<string>();
        void Log(string text) => lines.Add($"{DateTime.Now:HH:mm:ss}  {text}");

        using var service = new FanService();
        Domain.FanState? last = null;
        service.FansUpdated += s => last = s;
        service.EventOccurred += text => Log($"  Ereignis: {text}");
        service.Start();
        await Task.Delay(3000);

        var reader = new MsiAcpi();
        if (!reader.TryOpen() || last is not { Available: true })
        {
            Log($"Schnittstelle nicht verfügbar: {reader.Error} {last?.Message}");
        }
        else
        {
            var before = reader.ReadBackup();
            Log($"Vorher: Prozessor {last.CpuRpm} U/min ({last.CpuPercent} %), Grafik {last.GpuRpm} U/min ({last.GpuPercent} %), Kennlinie {before?.Serialize()}");

            // 1. Zu niedrige Werte müssen abgewiesen werden, ohne dass etwas geschrieben wird.
            foreach (var bad in new[] { 0, 30, 59 })
            {
                var rejected = !service.SetPercent(bad, out var why);
                Log($"{bad} % → {(rejected ? "abgewiesen (richtig): " + why : "FEHLER: wurde angenommen!")}");
            }
            Log($"Kennlinie unverändert nach Ablehnung: {reader.ReadBackup()?.Serialize() == before?.Serialize()}");

            // 2. Der gewünschte Wert.
            var ok = service.SetPercent(percent, out var error);
            Log($"{percent} % einstellen: {(ok ? "vom Controller bestätigt" : "FEHLER – " + error)}");
            Log($"  Kennlinie jetzt: {reader.ReadBackup()?.Serialize()}");
            for (var i = 0; i < 12; i++)
            {
                await Task.Delay(1000);
                var s = last;
                Log($"  +{i + 1} s: Prozessor {s?.CpuRpm} U/min ({s?.CpuPercent} %), Grafik {s?.GpuRpm} U/min ({s?.GpuPercent} %), fest = {s?.FixedPercent}, Rest = {service.Remaining:mm\\:ss}");
            }

            // 3. Zurück zur Automatik; die Kennlinie muss wieder exakt wie vorher sein.
            var back = service.SetAuto(out var backError);
            Log($"Zurück zur Automatik: {(back ? "ok" : "FEHLER – " + backError)}");
            var after = reader.ReadBackup();
            Log($"Nachher: Kennlinie {after?.Serialize()}");
            Log($"Kennlinie identisch mit vorher: {after?.Serialize() == before?.Serialize()}");
            Log($"Sicherungsdatei gelöscht: {!File.Exists(Storage.FanBackupFile)}");
        }

        Directory.CreateDirectory(Storage.DataDir);
        await File.WriteAllLinesAsync(Path.Combine(Storage.DataDir, "fan-test.txt"), lines);
        Current.Shutdown();
    }
}
