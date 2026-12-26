namespace Content.Client.Doors;

/// <summary>
/// Raised once the airlock's idle states and animation tracks have been initialized.
/// </summary>
[ByRefEvent]
public readonly record struct AirlockVisualStatesInitializedEvent(EntityUid Entity);
