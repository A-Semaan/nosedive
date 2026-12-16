using Nosedive.Core.Protocol;

namespace Nosedive.Core.Safety;

/// <summary>
/// Client-side enforcement of the brain's safety verdicts. The brain reports a verdict for
/// each command (<c>computer.safety.finished</c>); for <c>confirm</c> it should ask with
/// <c>confirm.request</c> before sending the command. This ledger makes sure that happened:
/// a command marked <c>confirm</c> runs only after the user approved it in the native dialog,
/// and a command marked <c>block</c> never runs. There is deliberately no way to turn this off.
/// </summary>
public sealed class ConfirmationLedger
{
    private readonly Dictionary<string, SafetyOutcome> _verdicts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _approved = new(StringComparer.Ordinal);
    private readonly HashSet<string> _denied = new(StringComparer.Ordinal);

    public void OnVerdict(SafetyEvent e)
    {
        if (e.Withdrawn == true)
        {
            _verdicts.Remove(e.CmdId);
            return;
        }

        if (e.Outcome is { } o)
        {
            _verdicts[e.CmdId] = o;
        }
    }

    /// <summary>Record the user's answer to a confirmation that names a command.</summary>
    public void OnUserAnswer(string? cmdId, bool approved)
    {
        if (cmdId is null)
        {
            return;
        }

        if (approved)
        {
            _approved.Add(cmdId);
            _denied.Remove(cmdId);
        }
        else
        {
            _denied.Add(cmdId);
            _approved.Remove(cmdId);
        }
    }

    public bool WasApproved(string cmdId) => _approved.Contains(cmdId);

    /// <summary>
    /// Whether a command may run in a mode that acts. Returns null when it may, else the error.
    /// Dry-run and guide never post anything, so they never need this.
    /// </summary>
    public string? CheckBeforeActing(string cmdId)
    {
        if (_denied.Contains(cmdId))
        {
            return "bad_command: the user denied this action";
        }

        return _verdicts.TryGetValue(cmdId, out var v) switch
        {
            true when v == SafetyOutcome.Block => "bad_command: blocked by the safety gate",
            true when v == SafetyOutcome.Confirm && !_approved.Contains(cmdId) =>
                "bad_command: needs your confirmation, which was not given",
            _ => null,
        };
    }

    public void Forget(string cmdId)
    {
        _verdicts.Remove(cmdId);
        _approved.Remove(cmdId);
        _denied.Remove(cmdId);
    }
}
