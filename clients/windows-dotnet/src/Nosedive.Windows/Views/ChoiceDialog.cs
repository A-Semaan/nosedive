using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Nosedive.Windows.Views;

/// <summary>
/// A native yes/no question in Nosedive's style (for example "leave dry run?"). The safe answer is
/// the default: Enter, Esc and closing all pick it. The other answer needs a click on its button.
/// </summary>
internal sealed class ChoiceDialog : Window
{
    public ChoiceDialog(string title, string body, string confirm, string cancel = "Cancel", bool warning = true)
    {
        Title = "Nosedive: " + title;
        Width = 500;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

        var panel = new StackPanel { Margin = new Thickness(26, 24, 26, 22) };
        panel.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = Res("Text"),
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(new TextBlock { Text = body, Foreground = Res("Text2"), Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap, LineHeight = 20 });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        var no = new Button { Content = cancel, MinWidth = 100, IsDefault = true, IsCancel = true, Style = (Style)FindResource("NdButton") };
        no.Click += (_, _) => DialogResult = false;
        var yes = new Button { Content = confirm, MinWidth = 110, Margin = new Thickness(10, 0, 0, 0), Focusable = false, Style = (Style)FindResource(warning ? "NdWarnButton" : "NdPrimaryButton") };
        yes.Click += (_, _) => DialogResult = true;
        buttons.Children.Add(no);
        buttons.Children.Add(yes);
        panel.Children.Add(buttons);

        Content = new Border
        {
            Margin = new Thickness(18),
            CornerRadius = new CornerRadius(18),
            Background = Res("Surface"),
            BorderBrush = warning ? new SolidColorBrush(Color.FromRgb(0x5A, 0x3A, 0x22)) : Res("Line"),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 28, ShadowDepth = 6, Opacity = 0.55, Color = Colors.Black },
            Child = panel,
        };
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is Border or StackPanel or TextBlock)
            {
                DragMove();
            }
        };
    }

    public static bool Ask(Window? owner, string title, string body, string confirm, bool warning = true)
    {
        var dialog = new ChoiceDialog(title, body, confirm, warning: warning);
        if (owner is { IsVisible: true })
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }

        return dialog.ShowDialog() == true;
    }

    /// <summary>A plain message with one button.</summary>
    public static void Tell(Window? owner, string title, string body)
    {
        var dialog = new ChoiceDialog(title, body, "OK", "OK", warning: false);
        if (dialog.Content is Border { Child: StackPanel p } && p.Children[^1] is StackPanel b)
        {
            b.Children.RemoveAt(1); // one button is enough
        }

        if (owner is { IsVisible: true })
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }

        dialog.ShowDialog();
    }

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);
}
