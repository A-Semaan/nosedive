using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Nosedive.Windows.Views;

/// <summary>
/// "What do you want to call your assistant?": the name hands-free listening answers to. Asked in
/// Nosedive itself because OpenAI's sign-in page also shows a name box, but that name only labels
/// the app in the ChatGPT account and is never sent back to apps.
/// </summary>
internal sealed class NameDialog : Window
{
    private readonly TextBox _name;
    private readonly TextBlock _error;

    public NameDialog(string current, bool beforeSignIn)
    {
        Title = "Name your assistant";
        Width = 440;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = "What do you want to call your assistant?", FontWeight = FontWeights.SemiBold, FontSize = 14 });
        panel.Children.Add(new TextBlock
        {
            Text = "Start a request with this name when you talk to it hands-free, for example \"Nosedive, open Notepad\". Names of 5 or more letters are heard more reliably. You can change it later in Settings → Voice.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.Gray,
            Margin = new Thickness(0, 4, 0, 8),
        });
        // Empty on purpose: a stray Enter must not accept a name nobody typed. Keeping the current
        // name is its own button, which Enter never presses.
        _name = new TextBox { MaxLength = 40, Padding = new Thickness(4, 2, 4, 2) };
        panel.Children.Add(_name);
        if (beforeSignIn)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "OpenAI's sign-in page will also show a name. That one only labels Nosedive in your ChatGPT account and isn't shared back, so you can leave it as it is.",
                TextWrapping = TextWrapping.Wrap,
                Foreground = Brushes.Gray,
                FontSize = 11,
                Margin = new Thickness(0, 8, 0, 0),
            });
        }

        _error = new TextBlock { Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        panel.Children.Add(_error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var keep = new Button { Content = $"Keep \"{current}\"", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 0, 8, 0) };
        keep.Click += (_, _) => Finish(current);
        buttons.Children.Add(keep);
        var ok = new Button { Content = beforeSignIn ? "Continue" : "Save", Width = 90, IsDefault = true };
        ok.Click += (_, _) => Accept();
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);
        Content = panel;
        Loaded += (_, _) =>
        {
            if (ShowActivated)
            {
                _name.Focus();
            }
        };
    }

    public string ChosenName { get; private set; } = "";

    private void Accept()
    {
        var name = _name.Text.Trim();
        if (name.Length == 0 || !name.Any(char.IsLetter))
        {
            _error.Text = "Type a name first, or keep the current one.";
            return;
        }

        Finish(name);
    }

    private void Finish(string name)
    {
        ChosenName = name;
        DialogResult = true;
    }
}
