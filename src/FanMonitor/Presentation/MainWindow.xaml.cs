using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FanMonitor.Domain;
using FanMonitor.Infrastructure;
using FanMonitor.Services;

namespace FanMonitor.Presentation;

/// <summary>
/// Kleines Fenster nur für die Lüfter: zeigt Drehzahlen und Temperaturen und bietet die feste Drehzahl (60 bis 100 %),
/// Cooler Boost, ein Zeitlimit und die Rückkehr zur Automatik. Die Logik liegt im <see cref="FanService"/>; hier steht nur die Anzeige.
/// </summary>
public partial class MainWindow : Window
{
    private readonly FanService _service = new();

    /// <summary>Zuletzt gemeldeter Lüfterzustand.</summary>
    private FanState? _state;

    /// <summary>Wahr, solange ein Schaltvorgang läuft (dauert bis zu einer Sekunde); sperrt Knopf und Auswahl.</summary>
    private bool _busy;

    /// <summary>Wahr im Prüfmodus <c>--snapshot-demo</c>: Das Fenster zeigt feste Beispielwerte statt der echten Lüfter.</summary>
    private bool _demo;

    /// <summary>Fehlertext des letzten Schaltvorgangs; leer, wenn er gelang.</summary>
    private string _actionError = "";

    /// <summary>Wahr, solange die Auswahlfelder gefüllt werden (die Änderungsereignisse sollen dann nichts auslösen).</summary>
    private bool _filling;

    /// <summary>Wahr, wenn „Als Administrator neu starten“ nötig ist (Programm läuft ohne Administratorrechte).</summary>
    private static bool IsAdministrator
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>Baut das Fenster auf, füllt die Auswahlfelder und hängt sich an die Lüfterüberwachung.</summary>
    public MainWindow()
    {
        InitializeComponent();
        FillPercent();
        FillMinutes();
        MainButton.Content = FanDisplay.ButtonText(null, SelectedPercent);   // bis die ersten Werte da sind (Knopf ist dann noch grau)
        _service.FansUpdated += state => Dispatcher.BeginInvoke(() => { if (!_demo) { Apply(state); } });
    }

    /// <summary>Stellt Position und „Immer sichtbar“ wieder her und startet die Überwachung.</summary>
    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        var saved = Storage.LoadWindow();
        Topmost = saved?.Topmost ?? true;
        if (saved is { } s && IsOnScreen(s.Left, s.Top))
        {
            Left = s.Left;
            Top = s.Top;
        }
        else
        {
            PlaceTopRight();
        }
        _service.Start();
    }

    /// <summary>Wahr, wenn die linke obere Ecke auf dem (virtuellen) Bildschirm liegt – sonst wäre das Fenster verschwunden.</summary>
    private bool IsOnScreen(double left, double top) =>
        !double.IsNaN(left) && !double.IsNaN(top)
        && left >= SystemParameters.VirtualScreenLeft - 20 && left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 40
        && top >= SystemParameters.VirtualScreenTop - 20 && top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 40;

    /// <summary>Setzt das Fenster oben rechts in den Arbeitsbereich.</summary>
    private void PlaceTopRight()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth - 20;
        Top = area.Top + 20;
    }

    /// <summary>Merkt die Position und stellt die Lüfter zurück, wenn das Fenster geschlossen wird.</summary>
    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        _info?.Close();
        Storage.SaveWindow(Left, Top, Topmost);
        _service.Dispose();
    }

    /// <summary>Stellt die Lüfter auf den vorherigen Zustand zurück (für Abstürze und das Beenden); wirft nie eine Ausnahme.</summary>
    public void RestoreFans() => _service.Restore();

    /// <summary>Verschieben: Ziehen an einer freien Stelle des Fensters.</summary>
    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not (ComboBox or ComboBoxItem or Button))
        {
            try
            {
                DragMove();
                Storage.SaveWindow(Left, Top, Topmost);
            }
            catch (InvalidOperationException)
            {
                // DragMove wirft, wenn die Maustaste schon wieder losgelassen ist: ohne Bedeutung.
            }
        }
    }

    // ---- Auswahlfelder ----------------------------------------------------------------------------

    /// <summary>Die gewählte Drehzahl in Prozent.</summary>
    private int SelectedPercent => PercentBox.SelectedItem is ComboBoxItem { Tag: int percent } ? percent : FanPlan.DefaultPercent;

    /// <summary>Füllt die Drehzahl-Auswahl (100 % bis 60 % in Schritten) und wählt die zuletzt benutzte.</summary>
    private void FillPercent()
    {
        _filling = true;
        foreach (var percent in FanPlan.Steps)
        {
            PercentBox.Items.Add(new ComboBoxItem { Content = FanDisplay.PercentItem(percent), Tag = percent });
        }
        var saved = Storage.LoadPercent();
        PercentBox.SelectedIndex = Math.Max(0, FanPlan.Steps.ToList().IndexOf(saved ?? FanPlan.DefaultPercent));
        _filling = false;
    }

    /// <summary>Füllt die Auswahl des Zeitlimits (unbegrenzt, 1 bis 59 Minuten) und wählt die gemerkte Dauer.</summary>
    private void FillMinutes()
    {
        _filling = true;
        for (var minutes = BoostTimer.MinMinutes; minutes <= BoostTimer.MaxMinutes; minutes++)
        {
            MinutesBox.Items.Add(new ComboBoxItem { Content = FanDisplay.MinutesItem(minutes), Tag = minutes });
        }
        MinutesBox.SelectedIndex = Math.Clamp(_service.Minutes, BoostTimer.MinMinutes, BoostTimer.MaxMinutes);
        _filling = false;
    }

    /// <summary>Ändert das Zeitlimit; läuft gerade ein Eingriff, beginnt der Countdown mit der neuen Dauer von vorn.</summary>
    private void MinutesBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || MinutesBox.SelectedItem is not ComboBoxItem { Tag: int minutes })
        {
            return;
        }
        _service.SetMinutes(minutes, FanDisplay.IsOverrideActive(_state));
    }

    /// <summary>Ändert die Drehzahl; ist die Übersteuerung schon aktiv, wird sofort der neue Wert eingestellt.</summary>
    private async void PercentBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || _busy || PercentBox.SelectedItem is not ComboBoxItem { Tag: int percent })
        {
            return;
        }
        if (!FanDisplay.IsOverrideActive(_state))
        {
            if (_state is { } idle)
            {
                Apply(idle);   // nur die Knopfbeschriftung aktualisieren
            }
            return;
        }
        await RunAsync(() => _service.SetPercent(percent, out var error) ? "" : error);
    }

    // ---- Schalten ---------------------------------------------------------------------------------

    /// <summary>Hauptknopf: Lüfter festsetzen oder zurück auf Automatik.</summary>
    private async void MainButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _state is not { } state)
        {
            return;
        }
        var percent = SelectedPercent;
        var active = FanDisplay.IsOverrideActive(state);
        await RunAsync(() =>
        {
            var ok = active ? _service.SetAuto(out var autoError) : _service.SetPercent(percent, out autoError);
            return ok ? "" : autoError;
        });
    }

    /// <summary>
    /// Führt einen Schaltvorgang im Hintergrund aus (der Controller braucht bis zu einer Sekunde) und zeigt danach den Fehler,
    /// falls einer auftrat.
    /// </summary>
    /// <param name="action">Der Vorgang; liefert den Fehlertext oder leer bei Erfolg.</param>
    private async Task RunAsync(Func<string> action)
    {
        _busy = true;
        MainButton.IsEnabled = false;
        PercentBox.IsEnabled = false;
        _actionError = await Task.Run(action);
        _busy = false;
        ShowMessage(_actionError, "Bad");
        if (_state is { } latest)
        {
            Apply(latest);
        }
    }

    // ---- Anzeige ----------------------------------------------------------------------------------

    /// <summary>Zeigt den neuesten Lüfterzustand an.</summary>
    private void Apply(FanState state)
    {
        _state = state;
        CpuRpm.Text = FanDisplay.Rpm(state.CpuRpm);
        GpuRpm.Text = FanDisplay.Rpm(state.GpuRpm);
        CpuPercent.Text = FanDisplay.Percent(state.CpuPercent);
        GpuPercent.Text = FanDisplay.Percent(state.GpuPercent);
        CpuBar.Value = state.CpuPercent ?? 0;
        GpuBar.Value = state.GpuPercent ?? 0;
        ShowTemperature(CpuTemp, state.CpuTemperature);
        ShowTemperature(GpuTemp, state.GpuTemperature);

        // Zustandsmarke oben rechts und die Zeile zum Zeitlimit.
        var active = FanDisplay.IsOverrideActive(state);
        ModeText.Text = FanDisplay.ModeShort(state);
        ModePill.Visibility = Visibility.Visible;
        var (pillBack, pillText) = !state.Available || state.CoolerBoost is null ? ("#FF2E3A4B", "Muted")
            : state.CoolerBoost == true ? ("#FF5A2A2A", "Bad")
            : state.FixedPercent is not null ? ("#FF5A4020", "Warn")
            : ("#FF1F4D36", "Good");
        ModePill.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(pillBack));
        ModeText.Foreground = (Brush)FindResource(pillText);
        var limit = FanDisplay.Limit(state, _service.Remaining);
        LimitText.Text = limit;
        LimitText.Visibility = limit.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Schutzabfrage für die Firmware: Auf nicht getesteten Controllern bleibt nur 100 % (Cooler Boost) wählbar.
        var support = FanSupport.Evaluate(state.Firmware, Storage.LoadApprovedFirmware());
        if (!_busy)
        {
            var percentAllowed = support.AllowsPercentControl;
            if (state.Available && PercentBox.IsEnabled != percentAllowed)
            {
                PercentBox.IsEnabled = percentAllowed;
                if (!percentAllowed)
                {
                    _filling = true;
                    PercentBox.SelectedIndex = 0;   // 100 %
                    _filling = false;
                }
            }
            PercentBox.IsEnabled = state.Available && (percentAllowed || SelectedPercent == FanPlan.MaxPercent);
            MainButton.IsEnabled = state.Available && state.CoolerBoost is not null;
            MainButton.Content = FanDisplay.ButtonText(state, SelectedPercent);
            MainButton.Background = (Brush)FindResource(active ? "StopButton" : "AccentButton");
        }

        // Meldung: Grund, wenn die Lüfter nicht erreichbar sind (meist fehlen Administratorrechte), sonst der Fehler des letzten Schaltens.
        if (!_busy)
        {
            ShowMessage(state.Available ? _actionError : state.Message, "Bad");
        }
        ElevateButton.Visibility = !state.Available && !IsAdministrator ? Visibility.Visible : Visibility.Collapsed;
        ShowFirmwareNote(state, support);
    }

    /// <summary>Zeigt eine Temperatur und färbt sie nach Stufe: grün (unauffällig), orange (warm), rot (heiß).</summary>
    private void ShowTemperature(TextBlock target, int? celsius)
    {
        target.Text = FanDisplay.Temperature(celsius);
        target.Foreground = (Brush)FindResource(FanDisplay.LevelOf(celsius) switch
        {
            FanDisplay.TemperatureLevel.Normal => "Good",
            FanDisplay.TemperatureLevel.Warm => "Warn",
            FanDisplay.TemperatureLevel.Hot => "Bad",
            _ => "Muted"
        });
    }

    /// <summary>Zeigt die Meldungszeile; bei leerem Text wird sie ausgeblendet.</summary>
    /// <param name="text">Der Text.</param>
    /// <param name="brushKey">Name der Farbe in den Ressourcen (Muted, Bad ...).</param>
    private void ShowMessage(string text, string brushKey)
    {
        MessageText.Text = text;
        MessageText.Foreground = (Brush)FindResource(brushKey);
        MessageText.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Zeigt unten, ob die Controller-Firmware getestet ist (grün), eingeschränkt (orange) oder gesperrt (rot).</summary>
    private void ShowFirmwareNote(FanState state, FanSupportResult support)
    {
        // Im Normalfall (getestete Firmware) bleibt die Zeile weg; nur Einschränkungen und Sperren werden gemeldet.
        if (!state.Available || state.Firmware.Length == 0 || support.Level == FanSupportLevel.Verified)
        {
            FirmwareText.Visibility = Visibility.Collapsed;
            return;
        }
        (FirmwareText.Text, FirmwareText.Foreground) = support.Level switch
        {
            FanSupportLevel.SameFamily => (support.Message, (Brush)FindResource("Warn")),
            _ => (support.Message, (Brush)FindResource("Bad"))
        };
        FirmwareText.Visibility = Visibility.Visible;
    }

    // ---- Menü -------------------------------------------------------------------------------------

    /// <summary>Setzt die Menüeinträge passend zum Zustand.</summary>
    private void MainMenu_Opened(object sender, RoutedEventArgs e)
    {
        FirmwareItem.Header = FanDisplay.FirmwareInfo(_state, Storage.LoadApprovedFirmware());
        TopmostItem.IsChecked = Topmost;
        ElevateItem.IsEnabled = !IsAdministrator;
    }

    /// <summary>Schaltet „Immer sichtbar“ um und merkt es.</summary>
    private void Topmost_Click(object sender, RoutedEventArgs e)
    {
        Topmost = TopmostItem.IsChecked;
        Storage.SaveWindow(Left, Top, Topmost);
    }

    /// <summary>Platziert das Fenster wieder oben rechts.</summary>
    private void ResetPosition_Click(object sender, RoutedEventArgs e)
    {
        PlaceTopRight();
        Storage.SaveWindow(Left, Top, Topmost);
    }

    /// <summary>Das Infofenster, solange es offen ist.</summary>
    private InfoWindow? _info;

    /// <summary>Menü „Info …“: öffnet die Erklärungen unter dem Hauptfenster; ist das Fenster offen, wird es geschlossen.</summary>
    private void Info_Click(object sender, RoutedEventArgs e)
    {
        if (_info is not null)
        {
            _info.Close();
            return;
        }
        var window = new InfoWindow { Topmost = Topmost };
        _info = window;
        window.Closed += (_, _) => _info = null;
        var area = SystemParameters.WorkArea;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = Math.Max(area.Left, Math.Min(Left + ActualWidth - window.Width, area.Right - window.Width));
        window.Top = Math.Min(Top + ActualHeight + 6, Math.Max(area.Top, area.Bottom - 520));
        window.Show();
    }

    /// <summary>Beendet das Programm; die Lüfter gehen dabei zurück auf Automatik.</summary>
    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>Startet das Programm neu und fordert dabei Administratorrechte an (Windows fragt nach).</summary>
    private void Elevate_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // „--restart“: Die neue (Administrator-)Instanz wartet kurz, bis dieses Fenster geschlossen und die Einzelinstanz-Sperre frei ist.
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--restart") { UseShellExecute = true, Verb = "runas" });
            Close();
        }
        catch (Win32Exception)
        {
            // Der Benutzer hat die Rückfrage von Windows abgelehnt: einfach weiterlaufen.
        }
    }

    /// <summary>Zeigt feste Beispielwerte (nur für den Bildmodus, damit das Aussehen ohne Administratorrechte prüfbar ist).</summary>
    /// <param name="fixedPercent">Beispiel für eine feste Drehzahl; null = Automatik.</param>
    public void ShowDemo(int? fixedPercent)
    {
        _demo = true;
        var state = new FanState(true, 2857, 2840, false, "", CpuTemperature: 72, GpuTemperature: 58, Firmware: "1824EMS1.108",
            CpuPercent: 50, GpuPercent: 50, FixedPercent: fixedPercent);
        Apply(state);
    }

    /// <summary>Speichert das Fenster als Bild (Prüfmodus <c>--snapshot</c>), nachdem die ersten Werte angekommen sind.</summary>
    public async Task SaveSnapshotAsync(string file)
    {
        await Task.Delay(TimeSpan.FromSeconds(3));
        UpdateLayout();
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)Math.Ceiling(Root.ActualWidth), (int)Math.Ceiling(Root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        // Auf dunklen Grund zeichnen, damit der halbtransparente Hintergrund im Bild lesbar bleibt.
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x30, 0x38, 0x44)), null, new Rect(0, 0, Root.ActualWidth, Root.ActualHeight));
        }
        bitmap.Render(visual);
        bitmap.Render(Root);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using (var stream = System.IO.File.Create(file))
        {
            encoder.Save(stream);
        }
        Application.Current.Shutdown();
    }
}
