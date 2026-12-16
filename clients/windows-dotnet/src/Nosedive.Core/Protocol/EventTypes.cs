namespace Nosedive.Core.Protocol;

/// <summary>
/// Event names of protocol v1 (<c>protocol/freefall-protocol.v1.json</c>, <c>$defs/Envelope</c>).
/// </summary>
public static class EventTypes
{
    // Client -> brain
    public const string SessionCreate = "session.create";
    public const string InputTextAppend = "input.text.append";
    public const string InputAudioEnd = "input.audio.end";
    public const string CommandResults = "computer.command.results";
    public const string InputNack = "computer.input.nack";
    public const string TaskActivate = "task.activate";
    public const string TaskDismiss = "task.dismiss";
    public const string TaskFinish = "task.finish";
    public const string ConfirmReply = "confirm.reply";
    public const string ClientState = "client.state";
    public const string FrameMeta = "media.frame.meta";
    public const string LiveStart = "live.start";
    public const string LiveStop = "live.stop";
    public const string AxResult = "ax.result";
    public const string AxElements = "ax.elements";
    public const string MemorySet = "memory.set";
    public const string AnswerInsert = "answer.insert";
    public const string DrawEvent = "draw.event";
    public const string RoutinesSet = "routines.set";

    // Brain -> client
    public const string SessionCreated = "session.created";
    public const string LabelUpdated = "computer.label.updated";
    public const string Commands = "computer.commands";
    public const string SafetyStarted = "computer.safety.started";
    public const string SafetyFinished = "computer.safety.finished";
    public const string ConfirmRequest = "confirm.request";
    public const string InkDraw = "ink.draw";
    public const string Say = "say";
    public const string TaskUpdated = "task.updated";
    public const string ClockReport = "clock.report";
    public const string Error = "error";
    public const string LiveState = "live.state";
    public const string LiveTranscript = "live.transcript";
    public const string LiveActivity = "live.activity";
    public const string AxQuery = "ax.query";

    public static readonly IReadOnlyList<string> ClientToBrain =
    [
        SessionCreate, InputTextAppend, InputAudioEnd, CommandResults, InputNack, TaskActivate, TaskDismiss,
        TaskFinish, ConfirmReply, ClientState, FrameMeta, LiveStart, LiveStop, AxResult, AxElements, MemorySet,
        AnswerInsert, DrawEvent, RoutinesSet,
    ];

    public static readonly IReadOnlyList<string> BrainToClient =
    [
        SessionCreated, LabelUpdated, Commands, SafetyStarted, SafetyFinished, ConfirmRequest, InkDraw, Say,
        TaskUpdated, ClockReport, Error, LiveState, LiveTranscript, LiveActivity, AxQuery,
    ];
}

/// <summary>Capability names a client may advertise in <c>session.create</c> (<c>x-capabilities</c>).</summary>
public static class Capabilities
{
    public const string AxQuery = "ax.query";
    public const string AxElements = "ax.elements";
    public const string Live = "live";
    public const string VoiceOut = "voice.out";
    public const string Draw = "draw";
    public const string DrawVisible = "draw.visible";
    public const string Routines = "routines";
}

/// <summary>Error codes a client reports in <c>CommandResult.error</c> (<c>x-client-errors</c>).</summary>
public static class ClientErrors
{
    public const string StaleTarget = "stale_target";
    public const string NoFrameMapping = "no_frame_mapping";
    public const string NoTargetApp = "no_target_app";
    public const string OffTargetWindow = "off_target_window";
    public const string OffTargetElement = "off_target_element";
    public const string ElementDisabled = "element_disabled";
    public const string BackgroundFocus = "background_focus";
    public const string BadCommand = "bad_command";
}

/// <summary>Values of <c>observed.via</c> (<c>x-observed-via</c>).</summary>
public static class ObservedVia
{
    public const string AxPress = "ax-press";
    public const string AxFocus = "ax-focus";
    public const string AxInsert = "ax-insert";
    public const string AxValue = "ax-value";
    public const string HidEvents = "hid-events";
    public const string PidEvents = "pid-events";
    public const string DryRun = "dry-run";
    public const string Noop = "noop";
    public const string Overlay = "overlay";
}
