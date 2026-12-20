using System.IO;
using FanMonitor.Domain;
using FanMonitor.Infrastructure;

namespace FanMonitor.Services;

/// <summary>
/// Steuert und überwacht die Lüfter im Hintergrund: liest jede Sekunde den Zustand, setzt eine feste Drehzahl oder Cooler Boost,
/// beachtet das Zeitlimit und stellt die automatische Regelung wieder her – beim Beenden, nach einem Absturz und beim
/// nächsten Start. Die Klasse kennt keine Oberfläche; diese hängt sich an <see cref="FansUpdated"/> und <see cref="EventOccurred"/>.
/// </summary>
public sealed class FanService : IDisposable
{
    /// <summary>Takt der Überwachung.</summary>
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);

    /// <summary>Nur jeden n-ten Takt prüfen, ob die feste Drehzahl noch aktiv ist (die Prüfung liest mehrere Register).</summary>
    private const int FixedCheckEveryTicks = 5;

    private readonly MsiAcpi _fans = new();
    private readonly CancellationTokenSource _cts = new();

    /// <summary>
    /// Zustand von Cooler Boost, bevor dieses Programm ihn zum ersten Mal verändert hat (null = noch nicht verändert).
    /// Beim Beenden wird dieser Zustand wiederhergestellt, damit die Lüfter nicht dauerhaft auf Maximum bleiben.
    /// </summary>
    private bool? _boostRestoreTo;

    /// <summary>Zeitbegrenzung für Cooler Boost und feste Drehzahl; nach Ablauf schaltet der Takt automatisch zurück.</summary>
    private readonly BoostTimer _timer = new();

    /// <summary>Rechnet Drehzahlen in Prozent der Höchstdrehzahl um (lernt die Höchstwerte dazu).</summary>
    private readonly FanScale _scale = new();

    /// <summary>Serialisiert alle Eingriffe in die Lüfter (feste Drehzahl, Cooler Boost, Zurückstellen).</summary>
    private readonly object _lock = new();

    /// <summary>Gesicherter Zustand der Lüfterkennlinie vor dem Eingriff; null, solange keine feste Drehzahl eingestellt ist.</summary>
    private FanBackup? _backup;

    /// <summary>Die feste Drehzahl in Prozent (60 bis 99), die dieses Programm eingestellt hat; null = keine.</summary>
    private int? _fixedPercent;

    /// <summary>1, solange die automatische Rückstellung nach Ablauf des Zeitlimits läuft (verhindert doppelte Läufe).</summary>
    private int _autoOffRunning;

    /// <summary>Neuer Lüfterzustand liegt vor (jede Sekunde).</summary>
    public event Action<FanState>? FansUpdated;

    /// <summary>Ein protokollwürdiges Ereignis ist aufgetreten; der Text steht auch im Ereignisprotokoll.</summary>
    public event Action<string>? EventOccurred;

    /// <summary>Lädt die gemerkten Einstellungen (Höchstdrehzahlen, Dauer des Zeitlimits).</summary>
    public FanService()
    {
        if (Storage.LoadFanMax() is { } max)
        {
            _scale.Load(max.Cpu, max.Gpu);
        }
        if (Storage.LoadBoostMinutes() is { } minutes)
        {
            _timer.Minutes = minutes;
        }
    }

    /// <summary>Startet die Überwachung im Hintergrund. Mehrfaches Aufrufen ist nicht vorgesehen.</summary>
    public void Start() => _ = Task.Run(() => RunAsync(_cts.Token));

    /// <summary>Hauptschleife: ein Durchlauf pro Sekunde.</summary>
    private async Task RunAsync(CancellationToken token)
    {
        // Die MSI-Schnittstelle einmal öffnen; ohne Administratorrechte oder auf Nicht-MSI-Geräten bleibt sie
        // geschlossen, und die Oberfläche zeigt den Grund (FanState.Message).
        _fans.TryOpen();
        RecoverAfterCrash();

        using var timer = new PeriodicTimer(Interval);
        var tick = 0;
        do
        {
            try
            {
                var state = AddPercentages(_fans.Read());
                FansUpdated?.Invoke(state);
                CheckTimer(state);
                if (tick % FixedCheckEveryTicks == 0)
                {
                    CheckFixedStillActive();
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Ein einzelner fehlgeschlagener Durchlauf darf die Überwachung nicht beenden.
                Raise($"Fehler im Überwachungstakt: {ex.Message}");
            }
            tick++;
        }
        while (await WaitNextAsync(timer, token));
    }

    /// <summary>Wartet auf den nächsten Takt; liefert false, wenn die Überwachung beendet wird.</summary>
    private static async Task<bool> WaitNextAsync(PeriodicTimer timer, CancellationToken token)
    {
        try
        {
            return await timer.WaitForNextTickAsync(token);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Hält ein Ereignis im Protokoll fest und meldet es der Oberfläche.</summary>
    private void Raise(string text)
    {
        Storage.AppendLog($"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {text}");
        EventOccurred?.Invoke(text);
    }

    // ---- Zeitlimit --------------------------------------------------------------------------------

    /// <summary>Eingestellte Dauer des Zeitlimits in Minuten (0 = unbegrenzt, höchstens 59).</summary>
    public int Minutes => _timer.Minutes;

    /// <summary>
    /// Ändert die Dauer des Zeitlimits und merkt sie für den nächsten Start. Ist die Lüfter-Übersteuerung gerade aktiv,
    /// beginnt der Countdown mit der neuen Dauer von vorn.
    /// </summary>
    /// <param name="minutes">Neue Dauer, 0..59 (0 = unbegrenzt).</param>
    /// <param name="overrideActive">Ob die Lüfter gerade festgesetzt sind (nur dann läuft ein Countdown).</param>
    public void SetMinutes(int minutes, bool overrideActive)
    {
        _timer.Minutes = minutes;
        Storage.SaveBoostMinutes(_timer.Minutes);
        if (overrideActive)
        {
            _timer.Start(DateTime.Now);
        }
    }

    /// <summary>Restzeit bis zum automatischen Zurückschalten; null, wenn kein Countdown läuft.</summary>
    public TimeSpan? Remaining => _timer.Remaining(DateTime.Now);

    /// <summary>
    /// Wird jeden Takt aufgerufen: Beendet den Countdown, wenn die Lüfter anderswo (z. B. in MSI Center) zurückgestellt
    /// wurden, und schaltet automatisch zurück, sobald die Zeit abgelaufen ist.
    /// </summary>
    private void CheckTimer(FanState state)
    {
        if (!_timer.IsRunning)
        {
            return;
        }
        if (state.CoolerBoost == false && _fixedPercent is null)
        {
            _timer.Stop();   // Von außen ausgeschaltet: Nichts mehr zurückzuschalten.
            return;
        }
        if (_timer.IsExpired(DateTime.Now) && Interlocked.Exchange(ref _autoOffRunning, 1) == 0)
        {
            // Das Schalten dauert bis zu einer Sekunde; deshalb nicht im Takt selbst, sondern im Hintergrund.
            _ = Task.Run(() =>
            {
                try
                {
                    Raise("Zeitlimit abgelaufen – schalte auf automatische Regelung zurück");
                    SetAuto(out _);
                }
                finally
                {
                    Interlocked.Exchange(ref _autoOffRunning, 0);
                }
            });
        }
    }

    // ---- Eingriffe --------------------------------------------------------------------------------

    /// <summary>Ergänzt einen gelesenen Lüfterzustand um die Prozentwerte und die eingestellte feste Drehzahl.</summary>
    private FanState AddPercentages(FanState state)
    {
        if (_scale.Observe(state.CpuRpm, state.GpuRpm))
        {
            Storage.SaveFanMax(_scale.CpuMax, _scale.GpuMax);
        }
        return state with
        {
            CpuPercent = _scale.CpuPercent(state.CpuRpm),
            GpuPercent = _scale.GpuPercent(state.GpuRpm),
            FixedPercent = _fixedPercent
        };
    }

    /// <summary>Wie <see cref="SetCoolerBoost"/>; der Aufrufer hält bereits die Sperre.</summary>
    private bool SetCoolerBoostLocked(bool enabled, out string error)
    {
        _boostRestoreTo ??= _fans.Read().CoolerBoost ?? false;
        var ok = _fans.TrySetCoolerBoost(enabled, out error);
        if (ok)
        {
            // Marker für den Fall, dass das Programm hart beendet wird: Er sagt dem nächsten Start, dass zurückzuschalten ist.
            SetBoostMarker(enabled);
            if (enabled)
            {
                _timer.Start(DateTime.Now);
            }
            else
            {
                _timer.Stop();
            }
        }
        Raise(ok
            ? (enabled
                ? "Cooler Boost eingeschaltet – Lüfter auf Maximum" + (_timer.Minutes > 0 ? $" (für {_timer.Minutes} Min.)" : " (ohne Zeitlimit)")
                : "Cooler Boost ausgeschaltet – automatische Lüfterregelung")
            : $"Cooler Boost konnte nicht {(enabled ? "ein" : "aus")}geschaltet werden: {error}");
        return ok;
    }

    /// <summary>
    /// Schaltet Cooler Boost (alle Lüfter auf Höchstdrehzahl) ein oder aus. Dauert bis zu einer Sekunde – nicht im
    /// Oberflächen-Thread aufrufen.
    /// </summary>
    public bool SetCoolerBoost(bool enabled, out string error)
    {
        lock (_lock)
        {
            return SetCoolerBoostLocked(enabled, out error);
        }
    }

    /// <summary>
    /// Stellt beide Lüfter auf eine feste Drehzahl. 100 % schaltet Cooler Boost ein (echte Höchstdrehzahl); 60 bis 99 %
    /// setzen alle Stufen der Lüfterkennlinie auf diesen Wert. Werte unter 60 % werden abgewiesen, bevor etwas geschrieben
    /// wird. Dauert bis zu etwa einer Sekunde – nicht im Oberflächen-Thread aufrufen.
    /// </summary>
    /// <param name="percent">Gewünschte Drehzahl, 60 bis 100.</param>
    /// <param name="error">Bei Misserfolg der Grund; sonst leer.</param>
    /// <returns>Wahr, wenn der Controller die Einstellung bestätigt hat.</returns>
    public bool SetPercent(int percent, out string error)
    {
        lock (_lock)
        {
            error = FanPlan.Validate(percent) ?? "";
            if (error.Length > 0)
            {
                Raise($"Feste Lüfterdrehzahl abgelehnt: {error}");
                return false;
            }
            Storage.SavePercent(percent);

            if (FanPlan.UsesCoolerBoost(percent))
            {
                // Höchstdrehzahl: erst eine eigene Kennlinie zurücknehmen, dann Cooler Boost.
                if (_backup is not null && !RestoreTableLocked(out error))
                {
                    return false;
                }
                return SetCoolerBoostLocked(true, out error);
            }

            // Schutzabfrage zuerst: auf nicht getesteten Controller-Plattformen wird die Kennlinie nicht einmal gelesen.
            var support = FanSupport.Evaluate(_fans.Firmware, Storage.LoadApprovedFirmware());
            if (!support.AllowsPercentControl)
            {
                error = support.Message;
                Raise($"Feste Lüfterdrehzahl gesperrt: {error}");
                return false;
            }

            // 60 bis 99 %: Cooler Boost würde die Kennlinie übersteuern, also zuerst aus.
            if (_fans.Read().CoolerBoost == true && !SetCoolerBoostLocked(false, out error))
            {
                return false;
            }

            // Den alten Zustand sichern – und zwar in die Datei, BEVOR etwas geschrieben wird (Absturzschutz).
            var backup = _backup ?? _fans.ReadBackup();
            if (backup is null)
            {
                error = "Die aktuelle Lüfterkennlinie ist nicht lesbar – es wird nichts verändert.";
                Raise(error);
                return false;
            }
            if (_backup is null)
            {
                SaveBackupFile(backup);
            }

            var ok = _fans.TrySetFixedPercent(percent, backup, out _, out error);
            if (ok)
            {
                _backup = backup;
                _fixedPercent = percent;
                _timer.Start(DateTime.Now);
                Raise($"Lüfter fest auf {percent} % gestellt" +
                    (_timer.Minutes > 0 ? $" (für {_timer.Minutes} Min.)" : " (ohne Zeitlimit)"));
            }
            else
            {
                // TrySetFixedPercent hat den alten Zustand schon zurückgeschrieben.
                if (_backup is null)
                {
                    DeleteBackupFile();
                }
                Raise($"Feste Lüfterdrehzahl fehlgeschlagen: {error}");
            }
            return ok;
        }
    }

    /// <summary>
    /// Schaltet die Lüfter zurück auf die automatische Regelung: eigene Kennlinie zurücknehmen und Cooler Boost ausschalten.
    /// </summary>
    /// <param name="error">Bei Misserfolg der Grund; sonst leer.</param>
    /// <returns>Wahr, wenn alles wieder automatisch läuft.</returns>
    public bool SetAuto(out string error)
    {
        lock (_lock)
        {
            error = "";
            var ok = true;
            if (_backup is not null)
            {
                ok = RestoreTableLocked(out error);
            }
            if (_fans.Read().CoolerBoost == true)
            {
                ok &= SetCoolerBoostLocked(false, out var boostError);
                if (error.Length == 0)
                {
                    error = boostError;
                }
            }
            _timer.Stop();
            if (ok)
            {
                Raise("Lüfter wieder auf automatischer Regelung");
            }
            return ok;
        }
    }

    /// <summary>Schreibt die gesicherte Kennlinie zurück; bei Erfolg wird die Sicherung gelöscht. Aufrufer hält die Sperre.</summary>
    private bool RestoreTableLocked(out string error)
    {
        error = "";
        if (_backup is null)
        {
            return true;
        }
        var ok = _fans.TryRestoreBackup(_backup, out error);
        if (ok)
        {
            _backup = null;
            _fixedPercent = null;
            DeleteBackupFile();
        }
        else
        {
            Raise($"Lüfterkennlinie konnte nicht zurückgestellt werden: {error}");
        }
        return ok;
    }

    /// <summary>
    /// Alle paar Sekunden: Hat der Controller oder MSI Center die feste Drehzahl inzwischen zurückgesetzt, wird sie nicht länger
    /// als aktiv angezeigt (und die Sicherung verworfen, weil der Zustand von jemand anderem verändert wurde).
    /// </summary>
    private void CheckFixedStillActive()
    {
        if (_fixedPercent is not { } percent || _fans.IsFixedPercentStillActive(percent))
        {
            return;
        }
        lock (_lock)
        {
            if (_fixedPercent is null || _fans.IsFixedPercentStillActive(_fixedPercent.Value))
            {
                return;
            }
            Raise("Die feste Lüfterdrehzahl wurde vom Controller oder von MSI Center zurückgesetzt");
            _fixedPercent = null;
            _backup = null;
            DeleteBackupFile();
            _timer.Stop();
        }
    }

    // ---- Rückstellung und Absturzschutz -----------------------------------------------------------

    /// <summary>
    /// Stellt die Lüfter auf den Zustand zurück, den sie vor dem ersten Eingriff dieses Programms hatten. Tut nichts, wenn das
    /// Programm nichts verändert hat; darf beliebig oft aufgerufen werden (auch bei Abstürzen und beim Beenden) und wirft nie
    /// eine Ausnahme.
    /// </summary>
    public void Restore()
    {
        try
        {
            if (_backup is not null)
            {
                RestoreTableLocked(out _);
            }
            if (_boostRestoreTo is { } original)
            {
                if (_fans.Read().CoolerBoost is { } current && current != original)
                {
                    _fans.TrySetCoolerBoost(original, out _);
                }
                SetBoostMarker(false);
            }
        }
        catch
        {
            // Beim Beenden oder Abstürzen darf diese Rückstellung nichts mehr zusätzlich kaputt machen.
        }
    }

    /// <summary>
    /// Läuft einmal beim Start: Fand die letzte Sitzung ein hartes Ende (Absturz ohne Aufräumen, Task-Manager,
    /// Stromausfall) bei eingeschaltetem Cooler Boost oder fester Drehzahl, stehen noch Marker oder Sicherung im Datenordner;
    /// dann wird alles zurückgestellt.
    /// </summary>
    private void RecoverAfterCrash()
    {
        try
        {
            if (File.Exists(Storage.BoostMarkerFile) && _fans.Read().CoolerBoost == true)
            {
                var ok = _fans.TrySetCoolerBoost(false, out var error);
                Raise(ok
                    ? "Cooler Boost stand noch von der letzten Sitzung an (unsauber beendet) – wieder ausgeschaltet"
                    : $"Cooler Boost steht noch von der letzten Sitzung an und ließ sich nicht ausschalten: {error}");
            }
            SetBoostMarker(false);

            // Blieb eine Sicherung der Lüfterkennlinie liegen, stand beim harten Beenden noch eine feste Drehzahl:
            // die alte Kennlinie zurückschreiben.
            if (File.Exists(Storage.FanBackupFile) && FanBackup.TryParse(File.ReadAllText(Storage.FanBackupFile)) is { } stale)
            {
                var ok = _fans.TryRestoreBackup(stale, out var restoreError);
                Raise(ok
                    ? "Feste Lüfterdrehzahl stand noch von der letzten Sitzung an (unsauber beendet) – alte Kennlinie wiederhergestellt"
                    : $"Feste Lüfterdrehzahl von der letzten Sitzung ließ sich nicht zurückstellen: {restoreError}");
                if (ok)
                {
                    DeleteBackupFile();
                }
            }
            else
            {
                DeleteBackupFile();
            }
        }
        catch
        {
            // Ohne diese Prüfung läuft das Programm normal weiter.
        }
    }

    /// <summary>Legt die Marker-Datei an (Cooler Boost an) oder löscht sie (aus).</summary>
    private static void SetBoostMarker(bool boostOn)
    {
        try
        {
            if (boostOn)
            {
                Directory.CreateDirectory(Storage.DataDir);
                File.WriteAllText(Storage.BoostMarkerFile, DateTime.Now.ToString("O"));
            }
            else if (File.Exists(Storage.BoostMarkerFile))
            {
                File.Delete(Storage.BoostMarkerFile);
            }
        }
        catch (IOException)
        {
            // Ohne Marker fehlt nur der Schutz für den seltenen Fall eines harten Beendens.
        }
    }

    /// <summary>Schreibt die Sicherung als Textzeile in den Datenordner (Absturzschutz).</summary>
    private static void SaveBackupFile(FanBackup backup)
    {
        try
        {
            Directory.CreateDirectory(Storage.DataDir);
            File.WriteAllText(Storage.FanBackupFile, backup.Serialize());
        }
        catch
        {
            // Ohne Datei fehlt nur der Schutz nach hartem Beenden; die feste Drehzahl selbst funktioniert trotzdem.
        }
    }

    /// <summary>Löscht die Sicherungsdatei, falls vorhanden.</summary>
    private static void DeleteBackupFile()
    {
        try
        {
            if (File.Exists(Storage.FanBackupFile))
            {
                File.Delete(Storage.FanBackupFile);
            }
        }
        catch
        {
            // Eine nicht löschbare Datei wird beim nächsten Start erneut geprüft und dann gelöscht.
        }
    }

    /// <summary>Beendet die Überwachung und stellt die Lüfter zurück.</summary>
    public void Dispose()
    {
        _cts.Cancel();
        Restore();
        _cts.Dispose();
    }
}
