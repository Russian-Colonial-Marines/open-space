namespace Content.OpenSpace.Shared.Radio;

[Serializable, NetSerializable]
public enum HandheldRadioUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public readonly record struct HandheldRadioFrequencyRow(int Frequency, int Count, bool Reserved);

/// <summary>
/// Inclusive bounds of a frequency range available to this viewer's radio.
/// </summary>
[Serializable, NetSerializable]
public readonly record struct HandheldRadioFrequencyRange(int Start, int End);

/// <summary>
/// Device state with only the frequency ranges and occupied frequencies the device may use.
/// Allowed ranges describe the device's tuning permissions even while its power is off.
/// </summary>
[Serializable, NetSerializable]
public sealed record HandheldRadioUiState(
    bool Powered,
    int Frequency,
    HandheldRadioFrequencyRange[] AllowedRanges,
    HandheldRadioFrequencyRow[] Frequencies,
    bool Emagged = false);

/// <summary>
/// Sent only to the authorized radio viewer, never stored in replicated BUI state.
/// </summary>
[Serializable, NetSerializable]
public sealed class HandheldRadioSnapshotMessage(HandheldRadioUiState state) : BoundUserInterfaceMessage
{
    public readonly HandheldRadioUiState State = state;
}

[Serializable, NetSerializable]
public sealed class HandheldRadioRequestStateMessage : BoundUserInterfaceMessage;

[Serializable, NetSerializable]
public sealed class HandheldRadioSetPowerMessage(bool powered, int requestId = 0) : BoundUserInterfaceMessage
{
    public readonly bool Powered = powered;
    public readonly int RequestId = requestId;
}

[Serializable, NetSerializable]
public sealed class HandheldRadioTuneMessage(int frequency, int requestId = 0) : BoundUserInterfaceMessage
{
    public readonly int Frequency = frequency;
    public readonly int RequestId = requestId;
}

/// <summary>
/// Private result of one processed mutation, correlated with the initiating UI request.
/// </summary>
[Serializable, NetSerializable]
public sealed class HandheldRadioMutationResultMessage(int requestId, bool accepted, HandheldRadioUiState state) : BoundUserInterfaceMessage
{
    public readonly int RequestId = requestId;
    public readonly bool Accepted = accepted;
    public readonly HandheldRadioUiState State = state;
}
