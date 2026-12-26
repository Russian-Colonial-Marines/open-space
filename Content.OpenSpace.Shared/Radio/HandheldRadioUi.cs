namespace Content.OpenSpace.Shared.Radio;

[Serializable, NetSerializable]
public enum HandheldRadioUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public readonly record struct HandheldRadioFrequencyRow(int Frequency, int Count, bool Reserved);

[Serializable, NetSerializable]
public sealed record HandheldRadioUiState(
    bool Powered,
    int Frequency,
    int Minimum,
    int Maximum,
    HandheldRadioFrequencyRow[] Frequencies,
    bool Emagged = false);

/// <summary>Sent only to the authorized radio viewer, never stored in replicated BUI state.</summary>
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

/// <summary>Private result of one processed mutation, correlated with the initiating UI request.</summary>
[Serializable, NetSerializable]
public sealed class HandheldRadioMutationResultMessage(int requestId, bool accepted, HandheldRadioUiState state) : BoundUserInterfaceMessage
{
    public readonly int RequestId = requestId;
    public readonly bool Accepted = accepted;
    public readonly HandheldRadioUiState State = state;
}
