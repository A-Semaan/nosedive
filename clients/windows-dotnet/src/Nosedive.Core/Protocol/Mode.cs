using System.Text.Json.Serialization;

namespace Nosedive.Core.Protocol;

/// <summary>Session modes (<c>x-modes</c>). Dry-run is the default: plan every event, post nothing.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SessionMode>))]
public enum SessionMode
{
    [JsonStringEnumMemberName("dry-run")] DryRun,
    [JsonStringEnumMemberName("background")] Background,
    [JsonStringEnumMemberName("drive")] Drive,
    [JsonStringEnumMemberName("guide")] Guide,
}

public static class SessionModeExtensions
{
    public static string ToWire(this SessionMode mode) => mode switch
    {
        SessionMode.DryRun => "dry-run",
        SessionMode.Background => "background",
        SessionMode.Drive => "drive",
        SessionMode.Guide => "guide",
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    /// <summary>Modes in which the client never posts input to other apps.</summary>
    public static bool PostsNothing(this SessionMode mode) => mode is SessionMode.DryRun or SessionMode.Guide;
}

[JsonConverter(typeof(JsonStringEnumConverter<NackScope>))]
public enum NackScope
{
    [JsonStringEnumMemberName("user-input")] UserInput,
    [JsonStringEnumMemberName("escape")] Escape,
    [JsonStringEnumMemberName("permission")] Permission,
}

[JsonConverter(typeof(JsonStringEnumConverter<CaptureKind>))]
public enum CaptureKind
{
    [JsonStringEnumMemberName("screen")] Screen,
    [JsonStringEnumMemberName("app")] App,
}

[JsonConverter(typeof(JsonStringEnumConverter<SafetyOutcome>))]
public enum SafetyOutcome
{
    [JsonStringEnumMemberName("allow")] Allow,
    [JsonStringEnumMemberName("confirm")] Confirm,
    [JsonStringEnumMemberName("block")] Block,
}

[JsonConverter(typeof(JsonStringEnumConverter<TaskState>))]
public enum TaskState
{
    [JsonStringEnumMemberName("active")] Active,
    [JsonStringEnumMemberName("queued")] Queued,
    [JsonStringEnumMemberName("done")] Done,
    [JsonStringEnumMemberName("stopped")] Stopped,
}
