using System.Collections.Concurrent;

namespace Nosedive.Core.Logging;

public enum TrafficDirection
{
    ToBrain,
    FromBrain,
    Local,
}

/// <summary>
/// One line of the visible activity log: what left this app, and which model it is going to.
/// The brain forwards frames, text, audio and element tables to <see cref="Destination"/>
/// (the provider <c>session.created</c> named), so every outgoing entry names it.
/// </summary>
public sealed record TrafficEntry(DateTimeOffset Time, TrafficDirection Direction, string Kind, string Summary, long Bytes, string Destination);

/// <summary>A bounded, thread-safe log shown in the Activity window. Never contains key material.</summary>
public sealed class TrafficLog
{
    private readonly ConcurrentQueue<TrafficEntry> _entries = new();
    private readonly int _capacity;

    public TrafficLog(int capacity = 2_000) => _capacity = capacity;

    public event Action<TrafficEntry>? Added;

    /// <summary>The model the brain sends things to, e.g. <c>ollama:qwen3-vl</c> or <c>fake:demo (offline)</c>.</summary>
    public string Destination { get; set; } = "brain (not connected)";

    public IReadOnlyList<TrafficEntry> Snapshot() => [.. _entries];

    public void Add(TrafficDirection direction, string kind, string summary, long bytes = 0)
    {
        var entry = new TrafficEntry(DateTimeOffset.Now, direction, kind, summary, bytes, direction == TrafficDirection.ToBrain ? Destination : "");
        _entries.Enqueue(entry);
        while (_entries.Count > _capacity && _entries.TryDequeue(out _))
        {
        }

        Added?.Invoke(entry);
    }
}
