namespace Content.Shared.Humanoid.Markings;

public sealed partial class MarkingPrototype
{
    /// <summary>
    /// Discord roles (names of <c>DiscordRole</c>) that unlock this <see cref="SponsorOnly"/> marking. Empty means
    /// any sponsor role.
    /// </summary>
    [DataField]
    public List<string> SponsorRoles { get; private set; } = new();

    /// <summary>
    /// Use the wing-tip palette and two-color foreground shader. Each base sheet needs a sibling
    /// named <c>&lt;base&gt;_tips.rsi</c> with matching states, directions and frame timings.
    /// </summary>
    [DataField]
    public bool WingTipGradient { get; private set; }

    [DataField]
    public string? RenderAfter { get; private set; }
}
