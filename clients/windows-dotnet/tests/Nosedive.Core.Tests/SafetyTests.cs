using Nosedive.Core.Commands;
using Nosedive.Core.Protocol;
using Nosedive.Core.Safety;

namespace Nosedive.Core.Tests;

public sealed class SafetyTests
{
    private static UserInputEvent Key(bool esc, double t, long tag = 0) => new(UserInputKind.KeyDown, esc, tag, t);

    [Fact]
    public void Escape_twice_within_a_second_kills()
    {
        var a = new InputArbiter();
        Assert.Equal(ArbiterDecision.Ignore, a.Observe(Key(true, 0.0), false));
        Assert.Equal(ArbiterDecision.Ignore, a.Observe(Key(true, 1.5), false)); // too slow: starts again
        Assert.Equal(ArbiterDecision.KillAll, a.Observe(Key(true, 2.2), true));
        Assert.True(a.Kill.Tripped);
    }

    [Fact]
    public void The_agents_own_escape_never_counts()
    {
        var a = new InputArbiter();
        Assert.Equal(ArbiterDecision.Ignore, a.Observe(Key(true, 0, InputArbiter.EventTag), true));
        Assert.Equal(ArbiterDecision.Ignore, a.Observe(Key(true, 0.1, InputArbiter.EventTag), true));
        Assert.False(a.Kill.Tripped);
    }

    [Fact]
    public void User_input_interrupts_only_while_busy_and_a_nudge_is_not_a_takeover()
    {
        var a = new InputArbiter();
        Assert.Equal(ArbiterDecision.Ignore, a.Observe(new UserInputEvent(UserInputKind.MouseDown, false, 0, 0), false));
        Assert.Equal(ArbiterDecision.Interrupt, a.Observe(new UserInputEvent(UserInputKind.MouseDown, false, 0, 0), true));
        Assert.Equal(ArbiterDecision.Interrupt, a.Observe(new UserInputEvent(UserInputKind.KeyDown, false, 0, 0), true));
        Assert.Equal(ArbiterDecision.Ignore, a.Observe(new UserInputEvent(UserInputKind.MouseMove, false, 0, 1.0), true));
        Assert.Equal(ArbiterDecision.Ignore, a.Observe(new UserInputEvent(UserInputKind.MouseMove, false, 0, 1.1), true));
        Assert.Equal(ArbiterDecision.Interrupt, a.Observe(new UserInputEvent(UserInputKind.MouseMove, false, 0, 1.2), true));
        Assert.Equal(ArbiterDecision.Ignore, a.Observe(new UserInputEvent(UserInputKind.MouseUp, false, 0, 1.3), true));
    }

    [Theory]
    [InlineData(SessionMode.DryRun, null, false, false, null)]
    [InlineData(SessionMode.Guide, null, false, true, "bad_command: guide mode never acts")]
    [InlineData(SessionMode.Background, null, false, false, "no_target_app")]
    [InlineData(SessionMode.Background, null, false, true, null)]
    [InlineData(SessionMode.Drive, null, false, true, "bad_command: drive needs consent")]
    [InlineData(SessionMode.Drive, null, true, false, null)]
    [InlineData(SessionMode.DryRun, SessionMode.Drive, true, true, "bad_command: mode drive in a dry-run session")]
    public void Mode_gate(SessionMode session, SessionMode? cmd, bool consent, bool bound, string? expected) =>
        Assert.Equal(expected, ModeGate.Check(session, cmd, consent, bound));

    [Fact]
    public void Ledger_refuses_confirm_without_approval_and_block_always()
    {
        var l = new ConfirmationLedger();
        l.OnVerdict(new SafetyEvent { CmdId = "a", Outcome = SafetyOutcome.Confirm });
        l.OnVerdict(new SafetyEvent { CmdId = "b", Outcome = SafetyOutcome.Block });
        l.OnVerdict(new SafetyEvent { CmdId = "c", Outcome = SafetyOutcome.Allow });
        Assert.NotNull(l.CheckBeforeActing("a"));
        Assert.NotNull(l.CheckBeforeActing("b"));
        Assert.Null(l.CheckBeforeActing("c"));
        Assert.Null(l.CheckBeforeActing("unknown"));
        l.OnUserAnswer("a", approved: true);
        Assert.Null(l.CheckBeforeActing("a"));
        l.OnUserAnswer("b", approved: true);
        Assert.NotNull(l.CheckBeforeActing("b")); // a user click never unblocks a blocked line
        l.OnUserAnswer("c", approved: false);
        Assert.NotNull(l.CheckBeforeActing("c"));
        l.OnVerdict(new SafetyEvent { CmdId = "a", Withdrawn = true });
        l.Forget("a");
        Assert.Null(l.CheckBeforeActing("a"));
    }

    [Fact]
    public async Task Broker_denies_on_timeout_on_stop_and_without_a_prompter()
    {
        var ledger = new ConfirmationLedger();
        var request = new ConfirmRequest { ConfirmId = "k", CmdId = "c1", Summary = "press return (send)", CountdownS = 60 };

        var slow = new FakePrompter(async ct => { await Task.Delay(Timeout.Infinite, ct); return true; });
        var broker = new ConfirmationBroker(slow, ledger) { Timeout = TimeSpan.FromMilliseconds(100) };
        Assert.False(await broker.AskAsync(request, stopped: false, CancellationToken.None));
        Assert.NotNull(ledger.CheckBeforeActing("c1"));

        var yes = new FakePrompter(_ => Task.FromResult(true));
        Assert.False(await new ConfirmationBroker(yes, ledger).AskAsync(request, stopped: true, CancellationToken.None));
        Assert.Equal(0, yes.Calls);
        Assert.False(await new ConfirmationBroker(null, ledger).AskAsync(request, stopped: false, CancellationToken.None));

        var broken = new FakePrompter(_ => throw new InvalidOperationException("dialog crashed"));
        Assert.False(await new ConfirmationBroker(broken, ledger).AskAsync(request, false, CancellationToken.None));

        Assert.True(await new ConfirmationBroker(yes, ledger).AskAsync(request, stopped: false, CancellationToken.None));
        Assert.Equal(1, yes.Calls);
        Assert.Null(ledger.CheckBeforeActing("c1"));
    }

    [Theory]
    [InlineData("press #3", "button Send", null, true)]
    [InlineData("press #3", "button Delete selected", null, true)]
    [InlineData("press #3", "button Buy now", null, true)]
    [InlineData("press #3", "link Pay with card", null, true)]
    [InlineData("press #3", "button Open", null, false)]
    [InlineData("press shift+delete", null, null, true)]
    [InlineData("press ctrl+enter", null, null, true)]
    [InlineData("press enter", null, "button Send", true)]
    [InlineData("press enter", null, "field Search", false)]
    [InlineData("press ctrl+c", null, null, false)]
    [InlineData("click 10 10", null, null, false)]
    public void Sensitive_actions_ask(string line, string? element, string? focus, bool asks) =>
        Assert.Equal(asks, SensitiveActionDetector.Check(CommandLine.Parse(line), element, focus) is not null);

    [Fact]
    public void Kill_switch_stays_tripped_until_reset()
    {
        var k = new KillSwitch();
        Assert.False(k.OnEscape(0));
        Assert.True(k.OnEscape(0.5));
        Assert.True(k.Tripped);
        Assert.False(k.OnEscape(10));
        Assert.True(k.Tripped);
        k.Reset();
        Assert.False(k.Tripped);
    }

    private sealed class FakePrompter(Func<CancellationToken, Task<bool>> answer) : IConfirmationPrompter
    {
        public int Calls { get; private set; }

        public Task<bool> AskAsync(ConfirmationPrompt prompt, CancellationToken cancellationToken)
        {
            Calls++;
            return answer(cancellationToken);
        }
    }
}
