using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FanMonitor.Domain;

namespace FanMonitor.Presentation;

/// <summary>
/// Infofenster (Menüeintrag „Info …“): erklärt in Abschnitten, was die angezeigten Werte bedeuten.
/// Die Texte stehen in <see cref="InfoTexts"/>; hier steht nur die Anzeige.
/// </summary>
public partial class InfoWindow : Window
{
    /// <summary>Erzeugt das Fenster mit allen Abschnitten und der Programmversion.</summary>
    public InfoWindow()
    {
        InitializeComponent();
        TitleText.Text = "INFO · " + InfoTexts.AppTitle.ToUpperInvariant();
        foreach (var (heading, text) in InfoTexts.Sections)
        {
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = heading, Foreground = (Brush)FindResource("Fg"), FontSize = 12, FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            });
            stack.Children.Add(new TextBlock
            {
                Text = text, Foreground = (Brush)FindResource("Muted"), FontSize = 11, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            });
            List.Children.Add(new Border
            {
                Background = (Brush)FindResource("Card"), CornerRadius = new CornerRadius(7), Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 0, 0, 4), Child = stack
            });
        }
        var version = typeof(InfoWindow).Assembly.GetName().Version;
        VersionText.Text = version is null ? "" : $"Version {version.Major}.{version.Minor}.{version.Build}";
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>Esc schließt das Fenster.</summary>
    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
        }
    }

    /// <summary>Verschieben: Ziehen an einer freien Stelle.</summary>
    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not (Button or TextBlock { Parent: Button }))
        {
            try { DragMove(); } catch (InvalidOperationException) { /* Maustaste schon losgelassen. */ }
        }
    }
}
