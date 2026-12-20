namespace FanMonitor.Domain;

/// <summary>
/// Zeitbegrenzung für Cooler Boost (Lüfter auf Maximum): Nach der eingestellten Zahl von Minuten soll die
/// automatische Lüfterregelung wieder übernehmen, damit die Lüfter nicht versehentlich stundenlang laufen.
/// <para>
/// Die Klasse enthält nur Zeitlogik und kennt weder Hardware noch Oberfläche. Die aktuelle Zeit wird immer
/// übergeben – dadurch ist sie ohne Warten testbar. Alle Methoden sind thread-sicher, weil der Überwachungstakt
/// (Hintergrundthread) und die Oberfläche (UI-Thread) gleichzeitig zugreifen.
/// </para>
/// </summary>
public sealed class BoostTimer
{
    /// <summary>Kleinste einstellbare Dauer; 0 bedeutet „unbegrenzt“.</summary>
    public const int MinMinutes = 0;

    /// <summary>Größte einstellbare Dauer in Minuten.</summary>
    public const int MaxMinutes = 59;

    /// <summary>Voreinstellung, wenn noch nichts gespeichert wurde.</summary>
    public const int DefaultMinutes = 10;

    private readonly object _lock = new();
    private int _minutes = DefaultMinutes;
    private DateTime? _endsAt;

    /// <summary>Eingestellte Dauer in Minuten (0 = unbegrenzt). Werte außerhalb von 0..59 werden begrenzt.</summary>
    public int Minutes
    {
        get { lock (_lock) { return _minutes; } }
        set { lock (_lock) { _minutes = Math.Clamp(value, MinMinutes, MaxMinutes); } }
    }

    /// <summary>Wahr, solange ein Countdown läuft (Cooler Boost ist an und die Dauer ist begrenzt).</summary>
    public bool IsRunning
    {
        get { lock (_lock) { return _endsAt is not null; } }
    }

    /// <summary>
    /// Startet den Countdown mit der eingestellten Dauer (oder startet ihn neu). Bei 0 Minuten („unbegrenzt“)
    /// läuft kein Countdown; ein laufender wird dann beendet.
    /// </summary>
    /// <param name="now">Aktuelle Zeit.</param>
    public void Start(DateTime now)
    {
        lock (_lock)
        {
            _endsAt = _minutes > 0 ? now.AddMinutes(_minutes) : null;
        }
    }

    /// <summary>Beendet den Countdown (Cooler Boost wurde ausgeschaltet).</summary>
    public void Stop()
    {
        lock (_lock) { _endsAt = null; }
    }

    /// <summary>Restzeit des laufenden Countdowns; null, wenn keiner läuft. Wird nie negativ.</summary>
    /// <param name="now">Aktuelle Zeit.</param>
    public TimeSpan? Remaining(DateTime now)
    {
        lock (_lock)
        {
            if (_endsAt is not { } end)
            {
                return null;
            }
            var left = end - now;
            return left < TimeSpan.Zero ? TimeSpan.Zero : left;
        }
    }

    /// <summary>Wahr, wenn ein Countdown läuft und seine Zeit abgelaufen ist.</summary>
    /// <param name="now">Aktuelle Zeit.</param>
    public bool IsExpired(DateTime now) => Remaining(now) == TimeSpan.Zero;

    /// <summary>
    /// Formatiert eine Restzeit als „MM:SS“ (Minuten:Sekunden), z. B. „09:41“. Angefangene Sekunden werden
    /// aufgerundet, damit die Anzeige erst bei „00:00“ endet, wenn die Zeit wirklich abgelaufen ist.
    /// </summary>
    /// <param name="remaining">Die Restzeit.</param>
    public static string Format(TimeSpan remaining)
    {
        var totalSeconds = (int)Math.Ceiling(Math.Max(0, remaining.TotalSeconds));
        return $"{totalSeconds / 60:00}:{totalSeconds % 60:00}";
    }
}
