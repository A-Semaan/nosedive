namespace Nosedive.Core.Safety;

public enum UserInputKind
{
    KeyDown,
    KeyUp,
    MouseDown,
    MouseUp,
    MouseMove,
    Scroll,
}

/// <summary>One input event seen by the low-level hooks. <see cref="Tag"/> is <c>dwExtraInfo</c>.</summary>
public readonly record struct UserInputEvent(UserInputKind Kind, bool IsEscape, long Tag, double T)
{
    public static UserInputEvent Escape(double t) => new(UserInputKind.KeyDown, true, 0, t);
}

public enum ArbiterDecision
{
    Ignore,

    /// <summary>The user took over: NACK pending commands, release held input.</summary>
    Interrupt,

    /// <summary>Esc twice: stop everything, disconnect.</summary>
    KillAll,
}

/// <summary>
/// Decides what the user's own input means while the agent works. Agent input carries
/// <see cref="EventTag"/> and is ignored. Esc twice always kills; other input interrupts
/// only while the agent is busy (and the caller passes busy=false in background and guide modes).
/// </summary>
public sealed class InputArbiter
{
    /// <summary>Tag on every input event the agent posts (same value as the upstream clients).</summary>
    public const long EventTag = 0x05C7_D1FE;

    private readonly List<double> _moves = [];

    public KillSwitch Kill { get; } = new();

    public ArbiterDecision Observe(UserInputEvent e, bool agentBusy)
    {
        if (e.Tag == EventTag)
        {
            return ArbiterDecision.Ignore;
        }

        if (e.Kind == UserInputKind.KeyDown && e.IsEscape)
        {
            if (Kill.OnEscape(e.T))
            {
                return ArbiterDecision.KillAll;
            }

            return agentBusy ? ArbiterDecision.Interrupt : ArbiterDecision.Ignore;
        }

        if (!agentBusy)
        {
            return ArbiterDecision.Ignore;
        }

        switch (e.Kind)
        {
            case UserInputKind.KeyDown or UserInputKind.MouseDown or UserInputKind.Scroll:
                return ArbiterDecision.Interrupt;
            case UserInputKind.MouseMove:
                // A nudge isn't a takeover: three moves within 250 ms are.
                _moves.RemoveAll(t => e.T - t > 0.25);
                _moves.Add(e.T);
                return _moves.Count >= 3 ? ArbiterDecision.Interrupt : ArbiterDecision.Ignore;
            default:
                return ArbiterDecision.Ignore;
        }
    }
}
