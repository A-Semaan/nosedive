using Nosedive.Core.Geometry;

namespace Nosedive.Core.Accessibility;

/// <summary>
/// One UI Automation element as the client read it, before any filtering.
/// <see cref="Bounds"/> are global physical pixels. <see cref="IsSecure"/> marks a password
/// field: it and everything under it are never listed, and its value is never read.
/// </summary>
public sealed record AxNode
{
    public required string Role { get; init; }
    public string? Title { get; init; }
    public string? Label { get; init; }
    public string? Placeholder { get; init; }
    public string? AutomationId { get; init; }
    public string? Value { get; init; }
    public bool Enabled { get; init; } = true;
    public bool IsSecure { get; init; }
    public bool IsOffscreen { get; init; }
    public int ProcessId { get; init; }
    public required PhysicalRect Bounds { get; init; }
    public IReadOnlyList<AxNode> Children { get; init; } = [];

    /// <summary>Opaque handle for acting on the element later (e.g. a FlaUI element). Never serialized.</summary>
    public object? Handle { get; init; }
}
