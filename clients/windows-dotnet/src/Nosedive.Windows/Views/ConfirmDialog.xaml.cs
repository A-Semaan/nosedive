using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Nosedive.Core.Safety;

namespace Nosedive.Windows.Views;

/// <summary>
/// The native confirmation. Approving takes an explicit mouse click on "Allow once": the button
/// can't be focused, ignores Enter and Space, and ignores clicks in the first 600 ms (so a click
/// already in flight can't land on it). Deny is the default; Esc, closing and the countdown deny.
/// Agent input is ignored: the session is waiting on this answer and posts nothing meanwhile.
/// </summary>
public partial class ConfirmDialog : Window
{
    private static readonly TimeSpan ArmDelay = TimeSpan.FromMilliseconds(600);
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DateTime _shownAt = DateTime.UtcNow;
    private TimeSpan _left;

    public ConfirmDialog(ConfirmationPrompt prompt)
    {
        InitializeComponent();
        SummaryText.Text = prompt.Summary;
        SourceText.Text = prompt.Source == "brain" ? "The safety check asked for your confirmation." : "Nosedive's own check flagged this (send, delete, buy or pay).";
        _left = prompt.Timeout;
        UpdateCountdown();
        _timer.Tick += (_, _) =>
        {
            _left -= TimeSpan.FromSeconds(1);
            if (_left <= TimeSpan.Zero)
            {
                Finish(false);
            }

            UpdateCountdown();
        };
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    public bool Approved { get; private set; }

    private void UpdateCountdown() => CountdownText.Text = $"Denied automatically in {Math.Max(0, (int)_left.TotalSeconds)} s.";

    private void OnDeny(object sender, RoutedEventArgs e) => Finish(false);

    private void OnApproveClick(object sender, MouseButtonEventArgs e)
    {
        if (e.StylusDevice is null && DateTime.UtcNow - _shownAt >= ArmDelay && ApproveButton.IsMouseOver)
        {
            Finish(true);
        }

        e.Handled = true;
    }

    private void Finish(bool approved)
    {
        Approved = approved;
        _timer.Stop();
        if (IsLoaded)
        {
            DialogResult = approved;
        }
    }
}

/// <summary>Shows <see cref="ConfirmDialog"/> on the UI thread for the session's broker.</summary>
public sealed class DialogPrompter(Dispatcher dispatcher, Action<string>? log = null) : IConfirmationPrompter
{
    public async Task<bool> AskAsync(ConfirmationPrompt prompt, CancellationToken cancellationToken)
    {
        log?.Invoke($"asking you: {prompt.Summary}");
        return await dispatcher.InvokeAsync(() =>
        {
            var dialog = new ConfirmDialog(prompt);
            using var reg = cancellationToken.Register(() => dialog.Dispatcher.BeginInvoke(() =>
            {
                if (dialog.IsLoaded)
                {
                    dialog.DialogResult = false;
                }
            }));
            dialog.ShowDialog();
            return dialog.Approved;
        });
    }
}
