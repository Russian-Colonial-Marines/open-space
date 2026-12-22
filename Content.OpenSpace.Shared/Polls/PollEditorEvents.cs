namespace Content.OpenSpace.Shared.Polls;

/// <summary>
/// An unused editor ticket, or the read-only status of a previously submitted publication.
/// </summary>
[Serializable, NetSerializable]
public sealed class PollEditorOpenEvent(Guid requestId, PollEditorCreateEvent? publication = null) : EntityEventArgs
{
    public Guid RequestId { get; } = requestId;
    public PollEditorCreateEvent? Publication { get; } = publication;
}

[Serializable, NetSerializable]
public sealed class PollEditorCreateEvent(Guid requestId, string title, string description, string[] options,
    DateTime? endsAtUtc, bool allowMultiple, Guid? attemptId = null) : EntityEventArgs
{
    public Guid RequestId { get; } = requestId;
    public Guid AttemptId { get; } = attemptId ?? Guid.NewGuid();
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

/// <summary>
/// Returns a known localization key, never a backend exception or user input.
/// </summary>
[Serializable, NetSerializable]
public sealed class PollEditorResultEvent(Guid requestId, string? errorKey, int? pollId = null,
    Guid attemptId = default) : EntityEventArgs
{
    public Guid RequestId { get; } = requestId;
    public Guid AttemptId { get; } = attemptId;
    public string? ErrorKey { get; } = errorKey;
    public int? PollId { get; } = pollId;
}

/// <summary>
/// Confirms receipt of a terminal result before another publication is allowed.
/// </summary>
[Serializable, NetSerializable]
public sealed class PollEditorAcknowledgeEvent(Guid requestId) : EntityEventArgs
{
    public Guid RequestId { get; } = requestId;
}
