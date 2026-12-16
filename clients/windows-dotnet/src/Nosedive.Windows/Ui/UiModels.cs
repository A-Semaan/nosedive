namespace Nosedive.Windows.Ui;

/// <summary>What a line in the Home conversation is (ui/src/host.ts FeedKind).</summary>
internal enum FeedKind
{
    User,
    Assistant,
    Action,
    Task,
    Note,
    Error,
    System,
}

internal sealed record FeedItem(int Id, string Kind, string Text, string Time, bool? DryRun);

/// <summary>Everything the window shows about the connection (ui/src/host.ts Status).</summary>
internal sealed record UiStatus
{
    public bool Connected { get; init; }
    public bool Connecting { get; init; }
    public string Label { get; init; } = "Not connected";
    public string Mode { get; init; } = "dryRun";
    public string Provider { get; init; } = "";
    public string Sees { get; init; } = "";
    public string Name { get; init; } = "Nosedive";
    public bool Listening { get; init; }
    public bool Muted { get; init; }
    public string PushToTalk { get; init; } = "";
    public bool StopSwitch { get; init; }
}

internal sealed record UiActivity(string Time, string Direction, string Kind, string Destination, string Summary, long Bytes);

internal sealed record UiHotkey(uint Modifiers, uint Key, string Label, bool Free);

internal sealed record UiSpeechState(bool Known, bool Ready, string Text);
