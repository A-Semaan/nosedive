using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Nosedive.Windows.Views;

/// <summary>A plain read-only text window (About → open-source licenses, the activity log).</summary>
internal sealed class TextWindow : Window
{
    private readonly TextBox _box;

    public TextWindow(string title, string text)
    {
        Title = title;
        Width = 760;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _box = new TextBox
        {
            Text = text,
            IsReadOnly = true,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10),
        };
        Content = _box;
    }

    public void Append(string line)
    {
        _box.AppendText(line + Environment.NewLine);
        _box.ScrollToEnd();
    }

    public static string Resource(string name)
    {
        using var s = typeof(TextWindow).Assembly.GetManifestResourceStream(name);
        return s is null ? $"({name} is missing from this build)" : new StreamReader(s).ReadToEnd();
    }
}
