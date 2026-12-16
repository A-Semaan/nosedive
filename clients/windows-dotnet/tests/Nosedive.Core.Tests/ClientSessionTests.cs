using Nosedive.Core.Logging;
using Nosedive.Core.Protocol;
using Nosedive.Core.Safety;
using Nosedive.Core.Session;

namespace Nosedive.Core.Tests;

public sealed class ClientSessionTests
{
    private static async Task<(ClientSession Session, FakeTransport T, RecordingInput Input, RecordingObserver Obs, ScriptedPrompter Prompter, Task Run, CancellationTokenSource Cts)> Start(
        SessionMode mode = SessionMode.DryRun, bool approve = false, bool consent = false)
    {
        var t = new FakeTransport();
        var input = new RecordingInput();
        var obs = new RecordingObserver();
        var prompter = new ScriptedPrompter(approve);
        var session = new ClientSession(new SessionOptions { Mode = mode, DriveConsent = consent, MaxFramesPerSecond = 10 }, t, new FakeScreen(), obs, new TrafficLog(), prompter, input);
        t.Push(EventTypes.SessionCreated, new SessionCreated { Session = "s_1", Brain = "freefall/0.2", Provider = "fake:demo" });
        await session.StartAsync(CancellationToken.None);
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var run = Task.Run(() => session.RunAsync(cts.Token));
        await Wait.Until(() => t.SentBinary.Count > 0); // the first frame went out
        return (session, t, input, obs, prompter, run, cts);
    }

    [Fact]
    public async Task Session_create_is_dry_run_windows_and_never_turns_confirmations_off()
    {
        var (_, t, _, _, _, run, cts) = await Start();
        var create = t.Sent(EventTypes.SessionCreate).Single().RawData;
        Assert.Equal("dry-run", create.GetProperty("mode").GetString());
        Assert.Equal("windows", create.GetProperty("platform").GetString());
        Assert.True(create.GetProperty("confirmations").GetBoolean());
        Assert.Equal("dry-run", create.GetProperty("input_backend").GetString());
        Assert.False(create.TryGetProperty("owner_proof", out _));
        await cts.CancelAsync();
        await run;
    }

    [Fact]
    public async Task Dry_run_plans_renders_and_posts_nothing()
    {
        var (_, t, input, obs, _, run, cts) = await Start();
        t.Push(EventTypes.Commands, new CommandBatch { Cmds = [new WireCommand { CmdId = "1", Line = "click 640 360", FrameSeq = 1, Mode = SessionMode.DryRun }, new WireCommand { CmdId = "2", Line = "type \"hi\"", FrameSeq = 1 }] });
        await Wait.Until(() => t.Sent(EventTypes.CommandResults).Count() >= 1 && obs.Actions.Count == 2);
        var results = t.Sent(EventTypes.CommandResults).SelectMany(r => r.RawData.GetProperty("results").EnumerateArray()).ToList();
        Assert.All(results, r => Assert.True(r.GetProperty("ok").GetBoolean()));
        Assert.All(results, r => Assert.Equal("dry-run", r.GetProperty("observed").GetProperty("via").GetString()));
        Assert.Equal("mouse_move 640.5 360.5", results[0].GetProperty("observed").GetProperty("planned")[0].GetString());
        Assert.Empty(input.Posted);
        Assert.All(obs.Actions, a => Assert.True(a.DryRun));
        await cts.CancelAsync();
        await run;
    }

    [Fact]
    public async Task A_slow_reply_planned_on_an_old_frame_is_still_mapped()
    {
        // ChatGPT took ~9 s; at 2 fps its frame had already left a 16-frame history (no_frame_mapping).
        var (_, t, _, _, _, run, cts) = await Start();
        await Wait.Until(() => t.SentBinary.Count > 20, 20_000);
        t.Push(EventTypes.Commands, new CommandBatch { Cmds = [new WireCommand { CmdId = "1", Line = "press win", FrameSeq = 1, Mode = SessionMode.DryRun }] });
        await Wait.Until(() => t.Sent(EventTypes.CommandResults).Any());
        var result = t.Sent(EventTypes.CommandResults).SelectMany(r => r.RawData.GetProperty("results").EnumerateArray()).Single();
        Assert.True(result.GetProperty("ok").GetBoolean(), result.ToString());
        await cts.CancelAsync();
        await run;
    }

    [Fact]
    public async Task Guide_refuses_acting_lines()
    {
        var (_, t, input, _, _, run, cts) = await Start(SessionMode.Guide);
        t.Push(EventTypes.Commands, new CommandBatch { Cmds = [new WireCommand { CmdId = "1", Line = "click 1 1", FrameSeq = 1 }, new WireCommand { CmdId = "2", Line = "say \"look here\"", FrameSeq = 1 }] });
        await Wait.Until(() => t.Sent(EventTypes.CommandResults).Any());
        var results = t.Sent(EventTypes.CommandResults).SelectMany(r => r.RawData.GetProperty("results").EnumerateArray()).ToList();
        Assert.Equal("bad_command: guide mode never acts", results[0].GetProperty("error").GetString());
        Assert.True(results[1].GetProperty("ok").GetBoolean());
        Assert.Empty(input.Posted);
        await cts.CancelAsync();
        await run;
    }

    [Fact]
    public async Task Brain_confirmations_go_to_the_user_and_a_denial_is_sent()
    {
        var (_, t, _, _, prompter, run, cts) = await Start(SessionMode.DryRun, approve: false);
        t.Push(EventTypes.ConfirmRequest, new ConfirmRequest { ConfirmId = "k1", CmdId = "c9", Summary = "press return (send)", CountdownS = 60 });
        await Wait.Until(() => t.Sent(EventTypes.ConfirmReply).Any());
        var reply = t.Sent(EventTypes.ConfirmReply).Single().RawData;
        Assert.Equal("k1", reply.GetProperty("confirm_id").GetString());
        Assert.False(reply.GetProperty("approved").GetBoolean());
        Assert.Equal("press return (send)", prompter.Asked.Single().Summary);
        await cts.CancelAsync();
        await run;
    }

    [Fact]
    public async Task Drive_mode_refuses_a_confirm_verdict_without_approval()
    {
        var (_, t, input, _, _, run, cts) = await Start(SessionMode.Drive, approve: false, consent: true);
        t.Push(EventTypes.SafetyFinished, new SafetyEvent { CmdId = "c1", Outcome = SafetyOutcome.Confirm, Reason = "send" });
        t.Push(EventTypes.Commands, new CommandBatch { Cmds = [new WireCommand { CmdId = "c1", Line = "press enter", FrameSeq = 1, Mode = SessionMode.Drive }] });
        await Wait.Until(() => t.Sent(EventTypes.CommandResults).Any());
        var r = t.Sent(EventTypes.CommandResults).Single().RawData.GetProperty("results")[0];
        Assert.False(r.GetProperty("ok").GetBoolean());
        Assert.Contains("confirmation", r.GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Empty(input.Posted);
        await cts.CancelAsync();
        await run;
    }

    [Fact]
    public async Task Drive_mode_asks_locally_for_destructive_chords_and_acts_only_on_approval()
    {
        var (_, t, input, _, prompter, run, cts) = await Start(SessionMode.Drive, approve: true, consent: true);
        t.Push(EventTypes.Commands, new CommandBatch { Cmds = [new WireCommand { CmdId = "c1", Line = "press shift+delete", FrameSeq = 1, Mode = SessionMode.Drive }] });
        await Wait.Until(() => t.Sent(EventTypes.CommandResults).Any());
        Assert.Single(prompter.Asked);
        Assert.Equal("nosedive", prompter.Asked.Single().Source);
        Assert.Equal(["key_down shift", "key_down delete", "key_up delete", "key_up shift"], input.Posted.Select(e => e.Describe()));
        await cts.CancelAsync();
        await run;
    }

    [Fact]
    public async Task Escape_twice_stops_disconnects_and_releases()
    {
        var (session, t, input, obs, _, run, cts) = await Start(SessionMode.Drive, consent: true);
        t.Push(EventTypes.Commands, new CommandBatch { Cmds = [new WireCommand { CmdId = "c1", Line = "hold shift", FrameSeq = 1, Mode = SessionMode.Drive }, new WireCommand { CmdId = "c2", Line = "wait 5000", FrameSeq = 1, Mode = SessionMode.Drive }] });
        await Wait.Until(() => input.Posted.Count == 1);
        session.OnUserInput(UserInputEvent.Escape(1.0));
        session.OnUserInput(UserInputEvent.Escape(1.3));
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(session.Stopped);
        Assert.True(t.Aborted);
        Assert.True(input.LetGoCalls >= 1);
        Assert.Empty(input.Held);
        Assert.Contains("Esc pressed twice", obs.Stops);
        Assert.Contains(t.Sent(EventTypes.InputNack), n => n.RawData.GetProperty("scope").GetString() == "escape");
        cts.Dispose();
    }

    [Fact]
    public async Task A_stop_during_a_send_ends_the_run_quietly()
    {
        var (session, t, input, obs, _, run, cts) = await Start(SessionMode.Drive, consent: true);
        // The stop lands while the session is sending, so that send fails on the dropped socket.
        t.BeforeSend = () => session.EmergencyStop("Esc pressed twice");
        t.Push(EventTypes.Commands, new CommandBatch { Cmds = [new WireCommand { CmdId = "c1", Line = "hold shift", FrameSeq = 1, Mode = SessionMode.Drive }] });
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(session.Stopped);
        Assert.True(t.Aborted);
        Assert.Empty(input.Held);
        Assert.Contains("Esc pressed twice", obs.Stops);
        cts.Dispose();
    }

    [Fact]
    public async Task Owner_proof_is_sent_and_a_wrong_brain_is_refused()
    {
        var t = new FakeTransport();
        var token = OwnerProof.NewToken();
        var session = new ClientSession(new SessionOptions { OwnerToken = token }, t, new FakeScreen(), new RecordingObserver(), new TrafficLog(), null);
        t.Push(EventTypes.SessionCreated, new SessionCreated { Session = "s", Brain = "freefall/0.2", OwnerProof = new string('0', 64) });
        await Assert.ThrowsAsync<BrainConnectionException>(() => session.StartAsync(CancellationToken.None));
        var create = t.Sent(EventTypes.SessionCreate).Single().RawData;
        var nonce = create.GetProperty("owner_nonce").GetString()!;
        Assert.Equal(OwnerProof.AppProof(token, nonce), create.GetProperty("owner_proof").GetString());
        Assert.DoesNotContain(token, string.Concat(t.SentText), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Paused_label_drops_the_queue_and_releases()
    {
        var (_, t, input, _, _, run, cts) = await Start(SessionMode.Drive, consent: true);
        t.Push(EventTypes.Commands, new CommandBatch { Cmds = [new WireCommand { CmdId = "c1", Line = "hold ctrl", FrameSeq = 1, Mode = SessionMode.Drive }, new WireCommand { CmdId = "c2", Line = "wait 9000", FrameSeq = 1, Mode = SessionMode.Drive }, new WireCommand { CmdId = "c3", Line = "click 1 1", FrameSeq = 1, Mode = SessionMode.Drive }] });
        await Wait.Until(() => input.Posted.Count == 1);
        t.Push(EventTypes.LabelUpdated, new LabelUpdated("Paused"));
        await Wait.Until(() => input.LetGoCalls >= 1);
        await Task.Delay(200);
        Assert.Single(input.Posted); // c3 never ran
        await cts.CancelAsync();
        await run;
    }

    [Fact]
    public async Task Frames_carry_meta_with_the_same_seq()
    {
        var (_, t, _, _, _, run, cts) = await Start();
        var frame = t.SentBinary.First();
        var (kind, _, seq, _) = MediaFrame.Decode(frame);
        Assert.Equal(MediaKind.ScreenFrame, kind);
        await Wait.Until(() => t.Sent(EventTypes.FrameMeta).Any());
        var meta = t.Sent(EventTypes.FrameMeta).First().RawData;
        Assert.Equal((int)seq, meta.GetProperty("seq").GetInt32());
        Assert.Equal(1280, meta.GetProperty("width").GetInt32());
        await cts.CancelAsync();
        await run;
    }
}
