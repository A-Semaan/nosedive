using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nosedive.Core.Protocol;

// Payload records for protocol v1. Property names map to the schema's snake_case
// through ProtocolJson.Options; null properties are omitted on the wire.
// Tests (ProtocolSchemaTests) check these records against the schema in both directions.

// ---------- shared ----------

/// <summary>A display as <c>session.create</c> reports it. Nosedive reports physical pixels with scale 1.</summary>
public sealed record Display(uint Id, double WidthPt, double HeightPt, double Scale, double[] Origin);

public sealed record PointValue(double X, double Y);

// ---------- client -> brain ----------

public sealed record SessionCreate
{
    public string? Client { get; init; }
    public IReadOnlyList<Display>? Displays { get; init; }
    public required IReadOnlyList<SessionMode> Modes { get; init; }
    public required SessionMode Mode { get; init; }
    public string? InputBackend { get; init; }
    public string? TargetApp { get; init; }
    public IReadOnlyList<string>? Capabilities { get; init; }
    public bool? DriveConsent { get; init; }
    public CaptureKind? Capture { get; init; }
    /// <summary>Nosedive always sends <c>true</c>: confirmations can't be turned off.</summary>
    public bool? Confirmations { get; init; }
    public string? Platform { get; init; }
    public bool? AppNotes { get; init; }
    public string? OwnerNonce { get; init; }
    public string? OwnerProof { get; init; }
}

public sealed record InputTextAppend(string Text)
{
    public bool? RoutineOnly { get; init; }
    public bool? Replay { get; init; }
}

public sealed record EmptyPayload;

/// <summary>input.audio.end. Wake marks hands-free speech (Nosedive): the brain only acts on a transcript that starts with it.</summary>
public sealed record AudioEnd
{
    public string? Wake { get; init; }
    public PointValue? Pointer { get; init; }
}

public sealed record CommandResult
{
    public required string CmdId { get; init; }
    public required bool Ok { get; init; }
    public required double At { get; init; }
    public string? Error { get; init; }
    public JsonObject? Observed { get; init; }
}

public sealed record CommandResults(IReadOnlyList<CommandResult> Results);

public sealed record InputNack(NackScope Scope, IReadOnlyList<string> CmdIds, IReadOnlyList<string> Released);

public sealed record TaskAction(TaskId TaskId);

public sealed record ConfirmReply(string ConfirmId, bool Approved);

public sealed record AxFocus(string Role, string Title)
{
    public string? Context { get; init; }
    public string? AfterCmd { get; init; }
}

public sealed record ClientState
{
    public required IReadOnlyList<string> Held { get; init; }
    public string? FrontmostApp { get; init; }
    public string? FrontmostBundle { get; init; }
    public required PointValue Pointer { get; init; }
    public bool? DriveConsent { get; init; }
    public AxFocus? AxFocus { get; init; }
    public string? FramesHeld { get; init; }
    public double? FramesHeldSince { get; init; }
}

public sealed record FrameMeta
{
    public required int Seq { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public uint? Display { get; init; }
    public double? Scale { get; init; }
    public int[]? ChangedRect { get; init; }
    /// <summary>The area the frame shows in global physical pixels <c>[x, y, w, h]</c> (Private mode).</summary>
    public double[]? Region { get; init; }
    public int? Windows { get; init; }
    public double? Captured { get; init; }
}

public sealed record LiveStart
{
    public string? Provider { get; init; }
    public bool? Speak { get; init; }
}

public sealed record AxElement
{
    public int? N { get; init; }
    public required string Role { get; init; }
    public string? Title { get; init; }
    public string? Label { get; init; }
    public string? Placeholder { get; init; }
    public string? Id { get; init; }
    public string? Value { get; init; }
    public bool? Enabled { get; init; }
    public string? Help { get; init; }
    public string? Ancestor { get; init; }
    public string? Dialog { get; init; }
    public string? Layer { get; init; }
    public required int X { get; init; }
    public required int Y { get; init; }
    public required int W { get; init; }
    public required int H { get; init; }
}

public sealed record AxResult
{
    public required string QueryId { get; init; }
    public string? App { get; init; }
    public required IReadOnlyList<AxElement> Elements { get; init; }
    public IReadOnlyList<int[]>? Windows { get; init; }
    public int[]? Frame { get; init; }
}

public sealed record AxElements
{
    public required string Table { get; init; }
    public required int FrameSeq { get; init; }
    public required int[] Frame { get; init; }
    public IReadOnlyList<AxElement>? Elements { get; init; }
    public bool? Truncated { get; init; }
    public bool? Unchanged { get; init; }
}

public sealed record MemorySet(string Text);

public sealed record AnswerInsert(string Text);

public sealed record DrawEvent(string Kind)
{
    public IReadOnlyList<string>? Ids { get; init; }
    public string? By { get; init; }
}

// ---------- brain -> client ----------

public sealed record SessionCreated
{
    public required string Session { get; init; }
    public required string Brain { get; init; }
    public string? Provider { get; init; }
    public string? Decider { get; init; }
    public bool? Routines { get; init; }
    public bool? VoiceLocal { get; init; }
    public string? OwnerProof { get; init; }
}

public sealed record LabelUpdated(string Label)
{
    public string? Detail { get; init; }
}

public sealed record CommandTarget(double X, double Y)
{
    public uint? Display { get; init; }
}

public sealed record ElementRef(string Table, int N);

public sealed record CommandImage(string Png)
{
    public int? Width { get; init; }
    public int? Height { get; init; }
}

public sealed record WireCommand
{
    public required string CmdId { get; init; }
    public required string Line { get; init; }
    public int? Seq { get; init; }
    public int? FrameSeq { get; init; }
    public SessionMode? Mode { get; init; }
    public CommandTarget? Target { get; init; }
    public ElementRef? Element { get; init; }
    public bool? AxOnly { get; init; }
    public CommandImage? Image { get; init; }
}

public sealed record CommandBatch
{
    public required IReadOnlyList<WireCommand> Cmds { get; init; }
    public string? Turn { get; init; }
    public int? FrameSeq { get; init; }
}

public sealed record SafetyEvent
{
    public required string CmdId { get; init; }
    public double? Risk { get; init; }
    public SafetyOutcome? Outcome { get; init; }
    public string? Reason { get; init; }
    public CommandTarget? Target { get; init; }
    public int? FrameSeq { get; init; }
    public bool? Withdrawn { get; init; }
}

public sealed record ConfirmRequest
{
    public required string ConfirmId { get; init; }
    public string? CmdId { get; init; }
    public required string Summary { get; init; }
    public required double CountdownS { get; init; }
}

public sealed record InkDraw
{
    public required string Shape { get; init; }
    public required JsonObject Params { get; init; }
    public string? Color { get; init; }
    public int? TtlMs { get; init; }
}

public sealed record Say(string Text);

public sealed record RoutineStep(string Action)
{
    public string? Role { get; init; }
    public string? Label { get; init; }
    public int? Word { get; init; }
}

public sealed record RoutinePlan(string Request, string Target, IReadOnlyList<RoutineStep> Steps);

public sealed record TaskUpdated
{
    public required TaskId TaskId { get; init; }
    public required TaskState State { get; init; }
    public required string Title { get; init; }
    /// <summary>A list of strings or one string.</summary>
    public JsonElement? Notes { get; init; }
    public RoutinePlan? Routine { get; init; }
    public string? Origin { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string> NoteLines => Notes switch
    {
        { ValueKind: JsonValueKind.Array } a => [.. a.EnumerateArray().Select(e => e.GetString() ?? "")],
        { ValueKind: JsonValueKind.String } s => [s.GetString() ?? ""],
        _ => [],
    };
}

public sealed record ClockReport
{
    public required string CmdId { get; init; }
    public double? Obs { get; init; }
    public double? Net { get; init; }
    public double? Inf { get; init; }
    public double? Line { get; init; }
    public double? Disp { get; init; }
    public double? App { get; init; }
    public double? Fb { get; init; }
}

public sealed record ErrorPayload(string Code, string Message);

public sealed record LiveState(bool On)
{
    public string? Provider { get; init; }
    public double? Fps { get; init; }
    public int? AudioRate { get; init; }
    public string? Error { get; init; }
}

public sealed record LiveTranscript(string Role, string Text)
{
    public bool? Final { get; init; }
}

public sealed record LiveActivity(string Who, bool Active)
{
    public bool? Interrupted { get; init; }
}

public sealed record AxQuery(string QueryId)
{
    public string? App { get; init; }
}
