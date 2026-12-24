// <Trauma>
using Content.Trauma.Common.Language;
using Robust.Shared.Prototypes;
// </Trauma>
namespace Content.Shared.Speech;

public sealed class ListenEvent : EntityEventArgs
{
    public string Message; // Trauma - removed readonly
    public readonly EntityUid Source;
    public readonly ProtoId<LanguagePrototype> Language; // Trauma
    public readonly bool IsRadioTransmission; // Arcane

    public ListenEvent(string message, EntityUid source,
        ProtoId<LanguagePrototype> language, bool isRadioTransmission = false) // Arcane-Edit: language) > language, bool isRadioTransmission = false)
    {
        Message = message;
        Source = source;
        Language = language; // Trauma
        IsRadioTransmission = isRadioTransmission; // Arcane
    }
}

public sealed class ListenAttemptEvent : CancellableEntityEventArgs
{
    public readonly EntityUid Source;

    public ListenAttemptEvent(EntityUid source)
    {
        Source = source;
    }
}
