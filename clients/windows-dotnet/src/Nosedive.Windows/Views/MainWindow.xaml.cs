using System.Collections.ObjectModel;
using System.Windows;

namespace Nosedive.Windows.Views;

/// <summary>The panel: status, a feed of what the agent says and does, a text box, and the controls.</summary>
public partial class MainWindow : Window
{
    private readonly AppController _app;

    internal MainWindow(AppController app)
    {
        _app = app;
        InitializeComponent();
        Feed.ItemsSource = Items;
        Closing += (_, e) =>
        {
            // Closing the panel hides it; quitting is in the tray menu.
            e.Cancel = !_app.Quitting;
            Hide();
        };
    }

    public ObservableCollection<string> Items { get; } = [];

    public void Add(string line)
    {
        Items.Add(line);
        while (Items.Count > 300)
        {
            Items.RemoveAt(0);
        }

        Feed.ScrollIntoView(Items[^1]);
    }

    public void SetStatus(string status, string provider, string scope, bool dryRun)
    {
        StatusText.Text = status;
        ProviderText.Text = provider;
        ScopeText.Text = scope;
        ModeText.Text = dryRun ? "DRY RUN" : "LIVE";
        ModeText.Foreground = dryRun ? System.Windows.Media.Brushes.DeepSkyBlue : System.Windows.Media.Brushes.OrangeRed;
    }

    private void OnSend(object sender, RoutedEventArgs e)
    {
        var text = InputBox.Text.Trim();
        if (text.Length == 0)
        {
            return;
        }

        InputBox.Clear();
        _app.SubmitText(text);
    }

    private void OnConnect(object sender, RoutedEventArgs e) => _ = _app.ConnectAsync();

    private void OnStop(object sender, RoutedEventArgs e) => _app.Stop("stopped from the panel");

    private void OnSettings(object sender, RoutedEventArgs e) => _app.ShowSettings();

    private void OnActivity(object sender, RoutedEventArgs e) => _app.ShowActivity();

    private void OnAbout(object sender, RoutedEventArgs e) => _app.ShowAbout();
}
