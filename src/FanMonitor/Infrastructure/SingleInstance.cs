using System.Security.AccessControl;
using System.Security.Principal;

namespace FanMonitor.Infrastructure;

/// <summary>
/// Sorgt dafür, dass das Programm nur einmal läuft (Singleton). Die erste Instanz hält eine benannte Sperre (Mutex) und
/// lauscht auf ein Signal; ein zweiter Start erkennt die Sperre, schickt das Signal („Fenster anzeigen“) und beendet sich.
/// <para>
/// Die Sperre gilt pro Windows-Anmeldung (Namensraum „Local“). Sie wird ausdrücklich für den angemeldeten Benutzer
/// freigegeben, damit sie auch zwischen einer normalen und einer mit Administratorrechten gestarteten Instanz
/// funktioniert.
/// </para>
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _showSignal;
    private readonly CancellationTokenSource _stop = new();

    /// <summary>Wird ausgelöst (in einem Hintergrund-Thread), wenn ein weiterer Start darum bittet, das Fenster zu zeigen.</summary>
    public event Action? ShowRequested;

    private SingleInstance(Mutex mutex, EventWaitHandle showSignal)
    {
        _mutex = mutex;
        _showSignal = showSignal;
        new Thread(Listen) { IsBackground = true, Name = "SingleInstance" }.Start();
    }

    /// <summary>
    /// Versucht, die Sperre zu übernehmen.
    /// </summary>
    /// <param name="name">Eindeutiger Name des Programms.</param>
    /// <param name="wait">So lange auf die Freigabe warten (nötig beim Neustart des Programms durch sich selbst); sonst null.</param>
    /// <returns>Die Sperre, wenn dies die erste Instanz ist. Null, wenn schon eine läuft – dann wurde sie bereits benachrichtigt.</returns>
    public static SingleInstance? TryAcquire(string name, TimeSpan? wait = null)
    {
        var user = WindowsIdentity.GetCurrent().User!;
        try
        {
            var mutexSecurity = new MutexSecurity();
            mutexSecurity.AddAccessRule(new MutexAccessRule(user, MutexRights.FullControl, AccessControlType.Allow));
            var mutex = MutexAcl.Create(true, $@"Local\{name}", out var created, mutexSecurity);

            if (!created && wait is { } timeout)
            {
                // Beim Neustart gibt die alte Instanz die Sperre gleich frei: kurz warten.
                try
                {
                    created = mutex.WaitOne(timeout);
                }
                catch (AbandonedMutexException)
                {
                    created = true;   // Die alte Instanz ist abgestürzt; die Sperre gehört jetzt uns.
                }
            }
            if (!created)
            {
                mutex.Dispose();
                Notify(name);
                return null;
            }

            var eventSecurity = new EventWaitHandleSecurity();
            eventSecurity.AddAccessRule(new EventWaitHandleAccessRule(user, EventWaitHandleRights.FullControl, AccessControlType.Allow));
            var signal = EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, $@"Local\{name}.Show", out _, eventSecurity);
            return new SingleInstance(mutex, signal);
        }
        catch (UnauthorizedAccessException)
        {
            // Eine Instanz mit anderen Rechten hält die Sperre und hat sie nicht für uns freigegeben.
            Notify(name);
            return null;
        }
    }

    /// <summary>Bittet die laufende Instanz, ihr Fenster zu zeigen; scheitert still, wenn das nicht möglich ist.</summary>
    private static void Notify(string name)
    {
        try
        {
            using var signal = EventWaitHandle.OpenExisting($@"Local\{name}.Show");
            signal.Set();
        }
        catch
        {
            // Die laufende Instanz ist nicht erreichbar (z. B. startet sie gerade); der zweite Start beendet sich trotzdem.
        }
    }

    /// <summary>Wartet im Hintergrund auf Signale weiterer Starts und meldet sie.</summary>
    private void Listen()
    {
        var handles = new[] { _showSignal, _stop.Token.WaitHandle };
        while (WaitHandle.WaitAny(handles) == 0)
        {
            ShowRequested?.Invoke();
        }
    }

    /// <summary>
    /// Gibt die Sperre frei, damit ein neu gestartetes Programm sie übernehmen kann (Neustart mit anderen Rechten).
    /// Danach ist diese Instanz nicht mehr geschützt und sollte sich beenden.
    /// </summary>
    public void Release()
    {
        _stop.Cancel();
        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Die Sperre gehört einem anderen Thread: nichts freizugeben.
        }
    }

    /// <summary>Beendet das Lauschen und gibt die Sperre frei.</summary>
    public void Dispose()
    {
        Release();
        _showSignal.Dispose();
        _mutex.Dispose();
        _stop.Dispose();
    }
}
