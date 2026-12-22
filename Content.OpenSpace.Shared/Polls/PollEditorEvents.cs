namespace Content.OpenSpace.Shared.Polls;

/// <summary>A server-issued publication token bound to the current editor connection.</summary>
[Serializable, NetSerializable]
public sealed class PollEditorOpenEvent(Guid requestId) : EntityEventArgs
{
    public Guid RequestId { get; } = requestId;
}

[Serializable, NetSerializable]
public sealed class PollEditorCreateEvent(Guid requestId, string title, string description, string[] options,
    DateTime? endsAtUtc, bool allowMultiple) : EntityEventArgs
{
    public Guid RequestId { get; } = requestId;
    public string Title { get; } = title;
    public string Description { get; } = description;
    public string[] Options { get; } = options;
    // Send UTC ticks explicitly rather than depending on DateTime.Kind preservation on the wire.
    // Malformed ticks map to an expired date, never to a valid indefinite poll.
    private readonly long? _endsAtUtcTicks = endsAtUtc is { Kind: not DateTimeKind.Utc } ? 0L : endsAtUtc?.Ticks;
    public DateTime? EndsAtUtc => _endsAtUtcTicks is not { } ticks ? null
        : ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks ? DateTime.UnixEpoch
        : new DateTime(ticks, DateTimeKind.Utc);
    public bool AllowMultiple { get; } = allowMultiple;
}

/// <summary>Returns a known localization key, never a backend exception or user input.</summary>
[Serializable, NetSerializable]
public sealed class PollEditorResultEvent(Guid requestId, string? errorKey, int? pollId = null) : EntityEventArgs
{
    public Guid RequestId { get; } = requestId;
    public string? ErrorKey { get; } = errorKey;
    public int? PollId { get; } = pollId;
}
