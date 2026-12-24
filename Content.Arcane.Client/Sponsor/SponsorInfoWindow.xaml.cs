using Content.Client.UserInterface.Controls;
using Robust.Client.UserInterface.XAML;

namespace Content.Arcane.Client.Sponsor;

public sealed partial class SponsorInfoWindow : FancyWindow
{
    public SponsorInfoWindow()
    {
        RobustXamlLoader.Load(this);
    }
}
