using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Nosedive.Core.Accessibility;
using Nosedive.Core.Commands;
using Nosedive.Core.Geometry;
using Nosedive.Core.Logging;
using Nosedive.Core.Protocol;
using Nosedive.Core.Safety;

namespace Nosedive.Core.Session;

/// <summary>
/// One session with the brain. A single loop owns all session state: brain messages, user
/// input from the hooks, capture ticks and UI requests all arrive on one channel and are
/// handled in order, so there are no locks around the rules below.
///
/// Rules (the safe defaults): dry-run plans and posts nothing; guide never acts; every command
/// passes the mode gate and the confirmation ledger; Esc twice stops everything immediately
/// (from the hook thread, without waiting for the loop) and disconnects; held input is always
/// let go on stop, failure and exit.
/// </summary>
public sealed class ClientSession : IAsyncDisposable
{
    /// <summary>
    /// How many frames' coordinate mappings are kept, so a command planned on an older frame can
    /// still be mapped. Each entry is a sequence number and a rectangle, not an image. 1200 covers
    /// two minutes at the 10 fps maximum: a slow model (ChatGPT can take 10 s or more) used to come
    /// back after its frame had been dropped and every line was refused with no_frame_mapping.
    /// The brain still refuses targets that went stale on screen.
    /// </summary>
    internal const int KeepFrames = 1200;
    private const int KeepTables = 8;

    private readonly SessionOptions _options;
    private readonly IBrainTransport _transport;
    private readonly IScreenSource _screen;
    private readonly IInputSink? _input;
    private readonly IAccessibilitySource? _accessibility;
    private readonly IAppLauncher? _launcher;
    private readonly ISessionObserver _observer;
    private readonly TrafficLog _log;
    private readonly ConfirmationLedger _ledger = new();
    private readonly ConfirmationBroker _broker;
    private readonly InputArbiter _arbiter = new();
    private readonly Channel<LoopItem> _inbox = Channel.CreateUnbounded<LoopItem>(new UnboundedChannelOptions { SingleReader = true });
    private readonly ConcurrentQueue<UserInputEvent> _userEvents = new();
    private readonly CancellationTokenSource _kill = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Queue<int> _frameOrder = new();
    private readonly Dictionary<int, FrameMapping> _frames = new();
    private FrameMapping? _lastFrame;
    private readonly LinkedList<(string Table, IReadOnlyList<AxElement> Elements, IReadOnlyList<AxNode?> Nodes)> _tables = new();
    private readonly Queue<WireCommand> _queue = new();
    private readonly List<CommandResult> _finished = [];

    private long _ids;
    private int _frameSeq;
    private uint _audioSeq;
    private int _tableSerial;
    private IReadOnlyList<AxElement>? _lastTable;
    private DateTime? _wake;
    private DisplayLayout? _layout;
    private bool _capturing;
    private int _stopped; // 0 = running, 1 = stopped (Esc twice or brain gone)

    public ClientSession(
        SessionOptions options,
        IBrainTransport transport,
        IScreenSource screen,
        ISessionObserver observer,
        TrafficLog log,
        IConfirmationPrompter? prompter,
        IInputSink? input = null,
        IAccessibilitySource? accessibility = null,
        IAppLauncher? launcher = null)
    {
        _options = options;
        _transport = transport;
        _screen = screen;
        _observer = observer;
        _log = log;
        _input = input;
        _accessibility = accessibility;
        _launcher = launcher;
        _broker = new ConfirmationBroker(prompter, _ledger) { Timeout = options.ConfirmTimeout };
    }

    public string? SessionId { get; private set; }

    public SessionCreated? Created { get; private set; }

    public bool Stopped => Volatile.Read(ref _stopped) == 1;

    /// <summary>True once the kill switch (or the app's Stop) stopped this session: nothing may reconnect it.</summary>
    public bool EmergencyStopped { get; private set; }

    public SessionMode Mode => _options.Mode;

    /// <summary>Results sent so far (for tests and the activity window).</summary>
    public List<CommandResult> SentResults { get; } = [];

    private double Now => _clock.Elapsed.TotalSeconds;

    private TargetApp? Target => _options.Scope.Target;

    // ---------------- public API (thread-safe: everything goes through the inbox) ----------------

    /// <summary>Send <c>session.create</c> and wait for <c>session.created</c> (verifying the owner proof).</summary>
    public async Task<SessionCreated> StartAsync(CancellationToken ct)
    {
        _layout = _screen.GetLayout();
        var nonce = _options.OwnerToken is null ? null : OwnerProof.NewNonce();
        var displays = _layout.Displays.Select(d => d.ToWire()).ToList();
        if (_options.Scope is MonitorScope m && displays.FindIndex(d => d.Id == m.DisplayId) is var i and > 0)
        {
            // The brain uses the first display until frame metadata arrives: put the captured one first.
            var chosen = displays[i];
            displays.RemoveAt(i);
            displays.Insert(0, chosen);
        }

        var capabilities = new List<string> { Capabilities.AxQuery };
        if (Target is not null)
        {
            capabilities.Add(Capabilities.AxElements); // element tables need a bound target
        }

        var modes = new List<SessionMode> { SessionMode.DryRun };
        if (_options.Mode != SessionMode.DryRun)
        {
            modes.Add(_options.Mode);
        }

        var create = new SessionCreate
        {
            Client = _options.ClientName,
            Displays = displays,
            Modes = modes,
            Mode = _options.Mode,
            InputBackend = _options.Mode.PostsNothing() || _input is null ? "dry-run" : _input.Name,
            TargetApp = Target?.Name,
            Capabilities = capabilities,
            DriveConsent = _options.Mode == SessionMode.Drive ? _options.DriveConsent : null,
            Capture = Target is null ? CaptureKind.Screen : CaptureKind.App,
            Confirmations = true, // never turned off by Nosedive
            Platform = "windows",
            OwnerNonce = nonce,
            OwnerProof = nonce is null ? null : OwnerProof.AppProof(_options.OwnerToken!, nonce),
        };
        await SendAsync(EventTypes.SessionCreate, create, ct, $"{_options.Mode.ToWire()}, capture {_options.Scope.Describe()}").ConfigureAwait(false);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        while (true)
        {
            var msg = await _transport.ReceiveAsync(timeout.Token).ConfigureAwait(false);
            switch (msg)
            {
                case IncomingClosed c:
                    throw new BrainConnectionException("the brain closed the connection" + (c.Reason is null ? "" : $": {c.Reason}"));
                case IncomingText t:
                    var decoded = ProtocolJson.Decode(t.Text);
                    if (decoded.Payload is SessionCreated created)
                    {
                        if (nonce is not null && !OwnerProof.VerifyBrain(_options.OwnerToken!, nonce, created.OwnerProof))
                        {
                            throw new BrainConnectionException("the brain on this port is not the one Nosedive started (owner proof failed)");
                        }

                        SessionId = created.Session;
                        Created = created;
                        _log.Destination = created.Provider is { } p ? p + (p.StartsWith("fake", StringComparison.Ordinal) ? " (offline demo)" : "") : "the brain's default model";
                        _log.Add(TrafficDirection.FromBrain, EventTypes.SessionCreated, $"provider {created.Provider ?? "default"}, decider {created.Decider ?? "default"}");
                        _observer.OnConnected(created);
                        return created;
                    }

                    if (decoded.Payload is ErrorPayload err)
                    {
                        _observer.OnError(err.Code, err.Message);
                    }

                    break;
            }
        }
    }

    /// <summary>Run until the brain closes, the session is stopped or <paramref name="ct"/> fires.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _kill.Token);
        var token = linked.Token;
        var reader = Task.Run(() => ReadLoopAsync(token), token);
        var ticker = Task.Run(() => CaptureTickerAsync(token), token);
        try
        {
            while (!token.IsCancellationRequested)
            {
                var timeout = _wake is { } w ? w - DateTime.UtcNow : Timeout.InfiniteTimeSpan;
                LoopItem? item = null;
                if (timeout == Timeout.InfiniteTimeSpan || timeout > TimeSpan.Zero)
                {
                    using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                    if (timeout != Timeout.InfiniteTimeSpan)
                    {
                        waitCts.CancelAfter(timeout);
                    }

                    try
                    {
                        item = await _inbox.Reader.ReadAsync(waitCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        item = null; // a wait is over
                    }
                }

                if (item is BrainClosedItem closed)
                {
                    StopLocally(closed.Reason ?? "the brain closed the session");
                    break;
                }

                if (item is not null)
                {
                    await HandleAsync(item, token).ConfigureAwait(false);
                }

                await RunQueueAsync(token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception e) when ((Stopped || token.IsCancellationRequested) && e is System.Net.WebSockets.WebSocketException or IOException or ObjectDisposedException)
        {
            // A stop drops the socket; a send that was already under way fails with it. Expected.
        }
        finally
        {
            ReleaseInput();
            await Task.WhenAll(Swallow(reader), Swallow(ticker)).ConfigureAwait(false);
        }
    }

    /// <summary>Start a task from typed text.</summary>
    public void SubmitText(string text) => _inbox.Writer.TryWrite(new SendTextItem(text));

    /// <summary>A chunk of mic audio, already PCM16 24 kHz mono.</summary>
    public void SubmitAudio(byte[] pcm16) => _inbox.Writer.TryWrite(new AudioItem(pcm16));

    /// <summary>End of an utterance: push-to-talk, or hands-free speech with its wake phrase.</summary>
    public void EndAudio(string? wake = null) => _inbox.Writer.TryWrite(new AudioEndItem(wake));

    public void SubmitTaskAction(string type, TaskId id) => _inbox.Writer.TryWrite(new TaskActionItem(type, id));

    /// <summary>Capture and send one frame now (also called by the ticker).</summary>
    public void RequestFrame() => _inbox.Writer.TryWrite(new CaptureItem());

    /// <summary>
    /// Called from the low-level hook thread for every user input event. Esc twice stops
    /// everything right here: actions are cancelled and the socket is aborted before the loop sees it.
    /// </summary>
    public void OnUserInput(UserInputEvent e)
    {
        _userEvents.Enqueue(e);
        if (e.IsEscape && e.Kind == UserInputKind.KeyDown && e.Tag != InputArbiter.EventTag)
        {
            lock (_arbiter)
            {
                // Peek the kill switch without consuming the arbiter's own state in the loop.
                if (_escapePeek.OnEscape(e.T))
                {
                    EmergencyStop("Esc pressed twice");
                    return;
                }
            }
        }

        _inbox.Writer.TryWrite(new UserInputItem());
    }

    private readonly KillSwitch _escapePeek = new();

    /// <summary>Stop now, from any thread: cancel actions, let go of input, disconnect. Idempotent.</summary>
    public void EmergencyStop(string reason)
    {
        EmergencyStopped = true;
        if (Interlocked.Exchange(ref _stopped, 1) == 1)
        {
            return;
        }

        try
        {
            _kill.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        ReleaseInput();
        // Tell the brain why, best effort, then drop the socket.
        try
        {
            var ids = _queue.Select(c => c.CmdId).ToList();
            var nack = ProtocolJson.Encode(EventTypes.InputNack, SessionId, Now, NextId(), new InputNack(NackScope.Escape, ids, []));
            _transport.SendTextAsync(nack, CancellationToken.None).Wait(TimeSpan.FromMilliseconds(200));
        }
#pragma warning disable CA1031 // the socket may already be gone: stopping must never throw
        catch (Exception)
        {
        }
#pragma warning restore CA1031

        _transport.Abort();
        _log.Add(TrafficDirection.Local, "stop", reason);
        _observer.OnStopped(reason);
    }

    public async ValueTask DisposeAsync()
    {
        ReleaseInput();
        await _transport.DisposeAsync().ConfigureAwait(false);
        _kill.Dispose();
    }

    // ---------------- loop ----------------

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            IncomingMessage msg;
            try
            {
                msg = await _transport.ReceiveAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e) when (e is System.Net.WebSockets.WebSocketException or IOException or ObjectDisposedException)
            {
                _inbox.Writer.TryWrite(new BrainClosedItem("connection lost: " + e.Message));
                return;
            }

            switch (msg)
            {
                case IncomingText t:
                    _inbox.Writer.TryWrite(new BrainTextItem(t.Text));
                    break;
                case IncomingBinary:
                    break; // agent voice (kind 3) is not played yet
                case IncomingClosed c:
                    _inbox.Writer.TryWrite(new BrainClosedItem(c.Reason));
                    return;
            }
        }
    }

    private async Task CaptureTickerAsync(CancellationToken ct)
    {
        var period = TimeSpan.FromSeconds(1 / Math.Clamp(_options.MaxFramesPerSecond, 0.1, 10));
        using var timer = new PeriodicTimer(period);
        _inbox.Writer.TryWrite(new CaptureItem());
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            _inbox.Writer.TryWrite(new CaptureItem());
        }
    }

    private async Task HandleAsync(LoopItem item, CancellationToken ct)
    {
        switch (item)
        {
            case BrainTextItem t:
                await HandleBrainAsync(t.Text, ct).ConfigureAwait(false);
                break;
            case UserInputItem:
                await PollUserAsync(ct).ConfigureAwait(false);
                break;
            case CaptureItem:
                await CaptureOnceAsync(ct).ConfigureAwait(false);
                break;
            case SendTextItem s:
                await SendAsync(EventTypes.InputTextAppend, new InputTextAppend(s.Text), ct, Quote(s.Text)).ConfigureAwait(false);
                break;
            case AudioItem a:
                var frame = MediaFrame.Encode(MediaKind.AudioIn, Now, ++_audioSeq, a.Pcm16);
                await _transport.SendBinaryAsync(frame, ct).ConfigureAwait(false);
                _log.Add(TrafficDirection.ToBrain, "audio_in", $"{a.Pcm16.Length / 48} ms of microphone audio", a.Pcm16.Length);
                break;
            case AudioEndItem end:
                await SendAsync(EventTypes.InputAudioEnd, new AudioEnd { Wake = end.Wake }, ct, end.Wake is null ? "end of utterance" : $"end of hands-free speech (acts only on \"{end.Wake}, …\")").ConfigureAwait(false);
                break;
            case TaskActionItem ta:
                await SendAsync(ta.Type, new TaskAction(ta.Id), ct, $"task {ta.Id}").ConfigureAwait(false);
                break;
            case ConfirmAnsweredItem c:
                await SendAsync(EventTypes.ConfirmReply, new ConfirmReply(c.ConfirmId, c.Approved), ct, c.Approved ? "approved by you" : "denied").ConfigureAwait(false);
                break;
        }
    }

    private async Task HandleBrainAsync(string text, CancellationToken ct)
    {
        BrainMessage msg;
        try
        {
            msg = ProtocolJson.Decode(text);
        }
        catch (Exception e) when (e is ProtocolException or System.Text.Json.JsonException)
        {
            _observer.OnError("bad_brain_message", e.Message);
            return;
        }

        switch (msg.Payload)
        {
            case LabelUpdated l:
                if (l.Label is "Paused" or "Listening")
                {
                    // The task ended: what is left never runs, and nothing stays held.
                    _queue.Clear();
                    _wake = null;
                    ReleaseInput();
                }

                _observer.OnLabel(l.Label, l.Detail);
                break;
            case Say s:
                _log.Add(TrafficDirection.FromBrain, "say", Quote(s.Text));
                _observer.OnSay(s.Text);
                break;
            case TaskUpdated tu:
                _observer.OnTask(tu);
                break;
            case ErrorPayload e:
                _log.Add(TrafficDirection.FromBrain, "error", $"{e.Code}: {e.Message}");
                _observer.OnError(e.Code, e.Message);
                break;
            case CommandBatch c:
                foreach (var cmd in c.Cmds)
                {
                    _log.Add(TrafficDirection.FromBrain, "command", $"{cmd.CmdId}: {cmd.Line}");
                    _queue.Enqueue(cmd);
                }

                break;
            case SafetyEvent se:
                if (msg.Type == EventTypes.SafetyFinished)
                {
                    _ledger.OnVerdict(se);
                    if (se.Outcome is SafetyOutcome.Confirm or SafetyOutcome.Block)
                    {
                        _log.Add(TrafficDirection.FromBrain, "safety", $"{se.CmdId}: {se.Outcome} ({se.Reason})");
                    }
                }
                else if (se.Target is { } t && se.FrameSeq is { } fs && MappingFor(fs) is { } map)
                {
                    try
                    {
                        _observer.OnTarget(CoordinateMapper.FrameToPhysical(map, (long)t.X, (long)t.Y));
                    }
                    catch (CoordinateException)
                    {
                    }
                }

                break;
            case ConfirmRequest r:
                _log.Add(TrafficDirection.FromBrain, "confirm.request", r.Summary);
                // Ask without blocking the loop: Esc twice and other messages keep flowing.
                var stopped = Stopped;
                _ = Task.Run(
                    async () =>
                    {
                        var approved = await _broker.AskAsync(r, stopped, ct).ConfigureAwait(false);
                        _inbox.Writer.TryWrite(new ConfirmAnsweredItem(r.ConfirmId, approved && !Stopped));
                    },
                    CancellationToken.None);
                break;
            case AxQuery q:
                await AnswerAxQueryAsync(q, ct).ConfigureAwait(false);
                break;
            case InkDraw ink:
                _observer.OnInk(ink, _lastFrame);
                break;
        }
    }

    private async Task RunQueueAsync(CancellationToken ct)
    {
        while (_queue.TryPeek(out var c))
        {
            // The user moves first: a takeover or Esc twice since the last command NACKs the rest.
            if (await PollUserAsync(ct).ConfigureAwait(false) != ArbiterDecision.Ignore)
            {
                break;
            }

            if (!Stopped && CommandLine.TryParse(c.Line, out var parsed, out _) && parsed is WaitLine w)
            {
                var now = DateTime.UtcNow;
                _wake ??= now.AddMilliseconds(w.Milliseconds);
                if (now < _wake)
                {
                    break;
                }

                _wake = null;
            }

            var result = await ExecuteAsync(c, ct).ConfigureAwait(false);
            _finished.Add(result);
            _queue.Dequeue();
            _ledger.Forget(c.CmdId);
        }

        await SendResultsAsync(ct).ConfigureAwait(false);
    }

    private async Task SendResultsAsync(CancellationToken ct)
    {
        if (_finished.Count == 0)
        {
            return;
        }

        var results = _finished.ToList();
        _finished.Clear();
        SentResults.AddRange(results);
        await SendAsync(EventTypes.CommandResults, new CommandResults(results), ct, string.Join(", ", results.Select(r => $"{r.CmdId} {(r.Ok ? "ok" : r.Error)}"))).ConfigureAwait(false);
    }

    private async Task<CommandResult> ExecuteAsync(WireCommand c, CancellationToken ct)
    {
        try
        {
            var observed = await RunAsync(c, ct).ConfigureAwait(false);
            return new CommandResult { CmdId = c.CmdId, Ok = true, At = Now, Observed = observed };
        }
        catch (InputRefusedException e)
        {
            return Fail(c, e.Message.StartsWith(e.Code, StringComparison.Ordinal) ? e.Message : e.Code);
        }
        catch (Exception e) when (e is CommandParseException or CoordinateException or TimeoutException)
        {
            var m = e.Message;
            var isCode = m.StartsWith("bad_command", StringComparison.Ordinal) || (m.Contains('_', StringComparison.Ordinal) && !m.Contains(' ', StringComparison.Ordinal));
            return Fail(c, isCode ? m : "bad_command: " + m);
        }
        catch (OperationCanceledException) when (Stopped)
        {
            return Fail(c, "bad_command: stopped by the user");
        }
    }

    private CommandResult Fail(WireCommand c, string error) => new() { CmdId = c.CmdId, Ok = false, At = Now, Error = error };

    private async Task<JsonObject> RunAsync(WireCommand c, CancellationToken ct)
    {
        if (Stopped)
        {
            throw new InputRefusedException("bad_command", "bad_command: stopped by the user");
        }

        var line = CommandLine.Parse(c.Line);
        if (!line.PostsInput)
        {
            return new JsonObject { ["via"] = ObservedVia.Noop };
        }

        if (ModeGate.Check(_options.Mode, c.Mode, _options.DriveConsent, Target is not null) is { } refusal)
        {
            throw new InputRefusedException(refusal.Split(':')[0], refusal);
        }

        var dryRun = _options.Mode == SessionMode.DryRun;
        if (!dryRun)
        {
            await EnforceConfirmationAsync(c, line, ct).ConfigureAwait(false);
        }

        if (line.IsElement)
        {
            return await RunElementAsync(c, line, dryRun, ct).ConfigureAwait(false);
        }

        if (line is ReleaseLine { Key: "all" })
        {
            if (dryRun)
            {
                return Planned(["release all"]);
            }

            var released = _input?.ReleaseAll() ?? [];
            return new JsonObject { ["via"] = ObservedVia.HidEvents, ["released"] = new JsonArray([.. released.Select(r => (JsonNode)r)]) };
        }

        if (line is OpenLine open)
        {
            return await OpenAsync(c, open, dryRun, ct).ConfigureAwait(false);
        }

        var seq = c.FrameSeq ?? c.Seq ?? throw new InputRefusedException(ClientErrors.NoFrameMapping);
        var map = MappingFor(seq) ?? throw new InputRefusedException(ClientErrors.NoFrameMapping);
        var events = EventPlanner.Plan(line, map);
        _observer.OnAction(new ActionPreview(c.CmdId, c.Line, line, events, null, dryRun));
        if (dryRun)
        {
            return Planned(events.Select(e => e.Describe()));
        }

        if (_input is null)
        {
            throw new InputRefusedException("bad_command", "bad_command: this client has no input backend");
        }

        try
        {
            var via = await _input.PostAsync(events, _options.Mode, Target, _kill.Token).ConfigureAwait(false);
            return new JsonObject { ["via"] = via };
        }
        catch
        {
            // Part of the events may have gone out: let go of anything held before reporting.
            ReleaseInput();
            throw;
        }
    }

    /// <summary>
    /// Before anything acts: the brain's verdict must be honoured, and the client's own
    /// sensitive-action check may ask the user too. Never skipped in an acting mode.
    /// </summary>
    private async Task EnforceConfirmationAsync(WireCommand c, ParsedLine line, CancellationToken ct)
    {
        if (_ledger.CheckBeforeActing(c.CmdId) is { } refusal)
        {
            throw new InputRefusedException("bad_command", refusal);
        }

        string? elementText = null;
        if (line is PressElementLine && c.Element is { } r && FindTableElement(r) is { } el)
        {
            elementText = string.Join(' ', new[] { el.Element.Role, el.Element.Title, el.Element.Label }.Where(s => !string.IsNullOrEmpty(s)));
        }

        string? focusText = null;
        if (line is PressLine && Target is { } target && _accessibility is not null)
        {
            var focus = await WithTimeout(_accessibility.FocusedAsync(target, ct), ct).ConfigureAwait(false);
            focusText = focus is null ? null : $"{focus.Role} {focus.Title}";
        }

        if (SensitiveActionDetector.Check(line, elementText, focusText) is { } why && !_ledger.WasApproved(c.CmdId))
        {
            var approved = await _broker.AskLocalAsync(c.CmdId, $"Nosedive is about to {why}. Allow it?", ct).ConfigureAwait(false);
            _log.Add(TrafficDirection.Local, "confirm", $"{c.CmdId}: {why} -> {(approved ? "approved" : "denied")}");
            if (!approved || Stopped)
            {
                throw new InputRefusedException("bad_command", "bad_command: the user denied this action");
            }
        }
    }

    private async Task<JsonObject> OpenAsync(WireCommand c, OpenLine open, bool dryRun, CancellationToken ct)
    {
        static string App(string s) => s.Trim().ToLowerInvariant().Replace(".exe", "", StringComparison.Ordinal);
        if (Target is { } t && App(open.Target) != App(t.Name))
        {
            throw new InputRefusedException("off_target_app");
        }

        _observer.OnAction(new ActionPreview(c.CmdId, c.Line, open, [], null, dryRun));
        if (dryRun)
        {
            return Planned(["open"]);
        }

        if (_launcher is null)
        {
            throw new InputRefusedException("bad_command", "bad_command: this client cannot open apps yet");
        }

        return new JsonObject { ["via"] = await _launcher.OpenAsync(open.Target, ct).ConfigureAwait(false) };
    }

    private async Task<JsonObject> RunElementAsync(WireCommand c, ParsedLine line, bool dryRun, CancellationToken ct)
    {
        var target = Target ?? throw new InputRefusedException(ClientErrors.NoTargetApp);
        var r = c.Element ?? throw new InputRefusedException("bad_command", "bad_command: element line without a table");
        var n = line switch
        {
            PressElementLine p => p.N,
            TypeElementLine t => t.N,
            FocusElementLine f => f.N,
            _ => throw new InvalidOperationException(),
        };
        if (n != r.N)
        {
            throw new InputRefusedException("bad_command", "bad_command: element id differs from the table reference");
        }

        var listed = FindTableElement(r) ?? throw new InputRefusedException(ClientErrors.StaleTarget);
        var map = _lastFrame ?? throw new InputRefusedException(ClientErrors.NoFrameMapping);

        // Re-read: the element must still be there with the same role, name and frame.
        if (_accessibility is null)
        {
            throw new InputRefusedException("bad_command", "bad_command: no accessibility backend");
        }

        var tree = await WithTimeout(_accessibility.SnapshotAsync(target, ct), ct).ConfigureAwait(false) ?? [];
        var (now, nodes) = BuildTable(tree, target, map);
        var index = now.ToList().FindIndex(e => ElementTableBuilder.SameElement(e, listed.Element));
        if (index < 0)
        {
            throw new InputRefusedException(ClientErrors.StaleTarget);
        }

        var current = now[index];
        var action = line switch
        {
            PressElementLine => new AxAction(AxActionKind.Press),
            FocusElementLine => new AxAction(AxActionKind.Focus),
            TypeElementLine t => new AxAction(AxActionKind.Insert, t.Text),
            _ => throw new InvalidOperationException(),
        };
        if (current.Enabled == false && action.Kind != AxActionKind.Focus)
        {
            throw new InputRefusedException(ClientErrors.ElementDisabled);
        }

        // Background mode must not steal the foreground.
        if (_options.Mode == SessionMode.Background &&
            (action.Kind == AxActionKind.Focus || (action.Kind == AxActionKind.Press && UiaRoles.IsTextInput(current.Role))))
        {
            throw new InputRefusedException(ClientErrors.BackgroundFocus, "background_focus: focusing would steal the foreground in Background mode; use coordinates or Drive mode");
        }

        var bounds = new PhysicalRect(
            map.Region.X + (current.X * map.Region.Width / map.Width),
            map.Region.Y + (current.Y * map.Region.Height / map.Height),
            current.W * map.Region.Width / map.Width,
            current.H * map.Region.Height / map.Height);
        _observer.OnAction(new ActionPreview(c.CmdId, c.Line, line, [], bounds, dryRun));
        var readBack = new JsonObject { ["role"] = current.Role, ["title"] = current.Title, ["label"] = current.Label };
        if (dryRun)
        {
            var verb = action.Kind switch { AxActionKind.Press => "press", AxActionKind.Focus => "focus", _ => "insert" };
            return new JsonObject { ["via"] = ObservedVia.DryRun, ["planned"] = new JsonArray($"ax {verb} #{n}"), ["element"] = readBack };
        }

        var node = nodes[index] ?? throw new InputRefusedException(ClientErrors.StaleTarget);
        var via = await _accessibility.ActAsync(target, node, action, _options.Mode == SessionMode.Background, _kill.Token).ConfigureAwait(false);
        return new JsonObject { ["via"] = via, ["element"] = readBack };
    }

    private (string Table, AxElement Element)? FindTableElement(ElementRef r)
    {
        foreach (var t in _tables)
        {
            if (t.Table == r.Table)
            {
                var el = t.Elements.FirstOrDefault(e => e.N == r.N);
                return el is null ? null : (t.Table, el);
            }
        }

        return null;
    }

    private async Task<ArbiterDecision> PollUserAsync(CancellationToken ct)
    {
        var strongest = ArbiterDecision.Ignore;
        var interrupts = _options.Mode is not (SessionMode.Background or SessionMode.Guide);
        while (_userEvents.TryDequeue(out var e))
        {
            var busy = interrupts && (_queue.Count > 0 || (_input?.Held.Count ?? 0) > 0);
            var d = _arbiter.Observe(e, busy);
            if (d == ArbiterDecision.KillAll || (d == ArbiterDecision.Interrupt && strongest == ArbiterDecision.Ignore))
            {
                strongest = d;
            }
        }

        if (strongest == ArbiterDecision.Ignore)
        {
            return strongest;
        }

        var released = ReleaseInput();
        _wake = null;
        var ids = _queue.Select(c => c.CmdId).ToList();
        _queue.Clear();
        _finished.AddRange(ids.Select(id => new CommandResult { CmdId = id, Ok = false, At = Now, Error = "bad_command: interrupted by the user" }));
        var scope = strongest == ArbiterDecision.KillAll ? NackScope.Escape : NackScope.UserInput;
        if (!Stopped || scope == NackScope.UserInput)
        {
            await SendAsync(EventTypes.InputNack, new InputNack(scope, ids, released), ct, scope == NackScope.Escape ? "Esc twice: stop everything" : "you took over").ConfigureAwait(false);
            await SendResultsAsync(ct).ConfigureAwait(false);
        }

        if (strongest == ArbiterDecision.KillAll)
        {
            EmergencyStop("Esc pressed twice");
        }

        return strongest;
    }

    private async Task CaptureOnceAsync(CancellationToken ct)
    {
        if (Stopped || _capturing)
        {
            return;
        }

        _capturing = true;
        try
        {
            _layout = _screen.GetLayout();
            var captured = Now;
            var frame = await _screen.CaptureAsync(_options.Scope, _options.MaxFrameLongEdge, ct).ConfigureAwait(false);
            if (frame is null)
            {
                return;
            }

            var seq = ++_frameSeq;
            await _transport.SendBinaryAsync(MediaFrame.Encode(MediaKind.ScreenFrame, Now, (uint)seq, frame.Jpeg), ct).ConfigureAwait(false);
            var isWindow = _options.Scope is WindowScope;
            var meta = new FrameMeta
            {
                Seq = seq,
                Width = frame.Width,
                Height = frame.Height,
                Display = frame.DisplayId,
                Scale = frame.Width / frame.Region.Width,
                Region = isWindow || _options.Scope is AllMonitorsScope ? frame.Region.ToArray() : null,
                Windows = isWindow ? frame.Windows : null,
                Captured = captured,
            };
            await SendAsync(EventTypes.FrameMeta, meta, ct, null).ConfigureAwait(false);
            _log.Add(TrafficDirection.ToBrain, "screen_frame", $"#{seq} {frame.Width}x{frame.Height} JPEG of {_options.Scope.Describe()}", frame.Jpeg.Length);
            var map = new FrameMapping(frame.Region, frame.Width, frame.Height);
            _frames[seq] = map;
            _frameOrder.Enqueue(seq);
            _lastFrame = map;
            while (_frameOrder.Count > KeepFrames)
            {
                _frames.Remove(_frameOrder.Dequeue());
            }

            if (Target is { } target && _accessibility is not null)
            {
                await SendTableAsync(target, seq, map, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _capturing = false;
        }
    }

    private (IReadOnlyList<AxElement> Elements, IReadOnlyList<AxNode?> Nodes) BuildTable(IReadOnlyList<AxNode> tree, TargetApp target, FrameMapping map)
    {
        var (elements, _) = ElementTableBuilder.Build(tree, target.ProcessId, map);
        // Keep the nodes in table order so acting finds the live UIA element.
        var flat = new List<AxNode>();
        void Walk(AxNode n)
        {
            if (n.IsSecure || n.ProcessId != target.ProcessId)
            {
                return;
            }

            flat.Add(n);
            foreach (var ch in n.Children)
            {
                Walk(ch);
            }
        }

        foreach (var r in tree)
        {
            Walk(r);
        }

        var nodes = elements.Select(e => flat.FirstOrDefault(n =>
        {
            var rect = CoordinateMapper.PhysicalToFrameRect(map, n.Bounds);
            return n.Role == e.Role && rect.X == e.X && rect.Y == e.Y && rect.W == e.W && rect.H == e.H;
        })).ToList();
        return (elements, nodes);
    }

    private async Task SendTableAsync(TargetApp target, int seq, FrameMapping map, CancellationToken ct)
    {
        var tree = await WithTimeout(_accessibility!.SnapshotAsync(target, ct), ct).ConfigureAwait(false) ?? [];
        var (elements, truncated) = ElementTableBuilder.Build(tree, target.ProcessId, map);
        var size = new[] { map.Width, map.Height };
        if (_lastTable is not null && _lastTable.SequenceEqual(elements) && _tables.Last is { } last)
        {
            await SendAsync(EventTypes.AxElements, new AxElements { Table = last.Value.Table, FrameSeq = seq, Frame = size, Unchanged = true }, ct, null).ConfigureAwait(false);
            return;
        }

        var (_, nodes) = BuildTable(tree, target, map);
        var table = $"t{++_tableSerial}";
        _tables.AddLast((table, elements, nodes));
        while (_tables.Count > KeepTables)
        {
            _tables.RemoveFirst();
        }

        _lastTable = elements;
        await SendAsync(EventTypes.AxElements, new AxElements { Table = table, FrameSeq = seq, Frame = size, Elements = elements, Truncated = truncated ? true : null }, ct, null).ConfigureAwait(false);
        _log.Add(TrafficDirection.ToBrain, "ax.elements", $"{table}: {elements.Count} elements of {target.Name}{(truncated ? " (truncated)" : "")}, no passwords");
    }

    private async Task AnswerAxQueryAsync(AxQuery q, CancellationToken ct)
    {
        // Only the bound target's elements; without one, nothing (no other app is read).
        IReadOnlyList<AxElement> elements = [];
        int[]? frame = null;
        if (Target is { } target && _accessibility is not null && _lastFrame is { } last)
        {
            var tree = await WithTimeout(_accessibility.SnapshotAsync(target, ct), ct).ConfigureAwait(false) ?? [];
            elements = ElementTableBuilder.Build(tree, target.ProcessId, last).Elements;
            frame = [last.Width, last.Height];
        }

        await SendAsync(EventTypes.AxResult, new AxResult { QueryId = q.QueryId, App = Target?.Name, Elements = elements, Frame = frame }, ct, $"{elements.Count} elements").ConfigureAwait(false);
    }

    private async Task<T?> WithTimeout<T>(Task<T> task, CancellationToken ct)
        where T : class?
    {
        var done = await Task.WhenAny(task, Task.Delay(_options.AccessibilityTimeout, ct)).ConfigureAwait(false);
        if (done == task)
        {
            return await task.ConfigureAwait(false);
        }

        _observer.OnNotice("The app's accessibility tree is slow to answer (common in Electron and Chromium apps); using coordinates.");
        return null;
    }

    private FrameMapping? MappingFor(int seq)
    {
        return _frames.GetValueOrDefault(seq);
    }

    private IReadOnlyList<string> ReleaseInput()
    {
        if (_options.Mode.PostsNothing() || _input is null)
        {
            return [];
        }

        try
        {
            return _input.LetGo();
        }
#pragma warning disable CA1031 // releasing must never throw
        catch (Exception e)
        {
            _observer.OnNotice("Releasing held keys failed: " + e.Message);
            return [];
        }
#pragma warning restore CA1031
    }

    private void StopLocally(string reason)
    {
        if (Interlocked.Exchange(ref _stopped, 1) == 0)
        {
            ReleaseInput();
            _observer.OnStopped(reason);
        }
    }

    private async Task SendAsync<T>(string type, T data, CancellationToken ct, string? summary)
    {
        var text = ProtocolJson.Encode(type, SessionId, Now, NextId(), data);
        await _transport.SendTextAsync(text, ct).ConfigureAwait(false);
        if (summary is not null)
        {
            _log.Add(TrafficDirection.ToBrain, type, summary, text.Length);
        }
    }

    private string NextId() => "c" + Interlocked.Increment(ref _ids).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static JsonObject Planned(IEnumerable<string> planned) =>
        new() { ["via"] = ObservedVia.DryRun, ["planned"] = new JsonArray([.. planned.Select(p => (JsonNode)p)]) };

    private static string Quote(string s) => "\"" + (s.Length > 120 ? s[..120] + "…" : s) + "\"";

    private static async Task Swallow(Task t)
    {
        try
        {
            await t.ConfigureAwait(false);
        }
#pragma warning disable CA1031
        catch (Exception)
        {
        }
#pragma warning restore CA1031
    }

    private abstract record LoopItem;

    private sealed record BrainTextItem(string Text) : LoopItem;

    private sealed record BrainClosedItem(string? Reason) : LoopItem;

    private sealed record UserInputItem : LoopItem;

    private sealed record CaptureItem : LoopItem;

    private sealed record SendTextItem(string Text) : LoopItem;

    private sealed record AudioItem(byte[] Pcm16) : LoopItem;

    private sealed record AudioEndItem(string? Wake) : LoopItem;

    private sealed record TaskActionItem(string Type, TaskId Id) : LoopItem;

    private sealed record ConfirmAnsweredItem(string ConfirmId, bool Approved) : LoopItem;
}

public sealed class BrainConnectionException(string message) : Exception(message);
