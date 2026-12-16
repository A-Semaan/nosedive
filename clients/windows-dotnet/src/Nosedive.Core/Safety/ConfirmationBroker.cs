using Nosedive.Core.Protocol;

namespace Nosedive.Core.Safety;

/// <summary>What the user is asked in the native confirmation dialog.</summary>
public sealed record ConfirmationPrompt(string ConfirmId, string? CmdId, string Summary, TimeSpan Timeout, string Source);

/// <summary>Shows the native dialog. Implementations must return true only after an explicit click on Approve.</summary>
public interface IConfirmationPrompter
{
    Task<bool> AskAsync(ConfirmationPrompt prompt, CancellationToken cancellationToken);
}

/// <summary>
/// Answers every confirmation through the user, never automatically. No answer within the
/// timeout, a stop, a crash in the dialog or a missing prompter all mean "no".
/// </summary>
public sealed class ConfirmationBroker(IConfirmationPrompter? prompter, ConfirmationLedger ledger)
{
    /// <summary>The client asks for 10 s by default (the brain's own countdown is a 60 s backstop).</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    public static readonly TimeSpan MaxTimeout = TimeSpan.FromSeconds(60);

    public TimeSpan Timeout { get; init; } = DefaultTimeout;

    public async Task<bool> AskAsync(ConfirmRequest request, bool stopped, CancellationToken ct)
    {
        var approved = false;
        if (!stopped && prompter is not null)
        {
            var timeout = TimeSpan.FromSeconds(Math.Min(Timeout.TotalSeconds, Math.Clamp(request.CountdownS, 1, MaxTimeout.TotalSeconds)));
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            try
            {
                approved = await prompter.AskAsync(new ConfirmationPrompt(request.ConfirmId, request.CmdId, request.Summary, timeout, "brain"), cts.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                approved = false;
            }
#pragma warning disable CA1031 // a broken dialog must deny, never crash the session
            catch (Exception)
            {
                approved = false;
            }
#pragma warning restore CA1031
        }

        ledger.OnUserAnswer(request.CmdId, approved);
        return approved;
    }

    /// <summary>The client's own question (see <see cref="SensitiveActionDetector"/>), same rules.</summary>
    public async Task<bool> AskLocalAsync(string cmdId, string summary, CancellationToken ct)
    {
        var request = new ConfirmRequest { ConfirmId = "local-" + cmdId, CmdId = cmdId, Summary = summary, CountdownS = Timeout.TotalSeconds };
        var approved = false;
        if (prompter is not null)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Timeout);
            try
            {
                approved = await prompter.AskAsync(new ConfirmationPrompt(request.ConfirmId, cmdId, summary, Timeout, "nosedive"), cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                approved = false;
            }
#pragma warning disable CA1031
            catch (Exception)
            {
                approved = false;
            }
#pragma warning restore CA1031
        }

        ledger.OnUserAnswer(cmdId, approved);
        return approved;
    }
}
