using Content.Shared.Chat;
using Content.Shared.Preferences;
using Content.Shared.Roles;
using Robust.Shared.Prototypes;

namespace Content.Server.GameTicking;

public sealed partial class ServerGameTicker
{
    private void AnnounceCommandArrival(EntityUid station, ProtoId<JobPrototype> jobId, HumanoidCharacterProfile character,
        bool notifyCrew, string body, ProtoId<JobAlternateTitlePrototype>? alternateTitle)
    {
        ArrivalHairGradient? hairGradient = null;
        if (character.Customization.HairGradientEnabled)
        {
            var colors = character.Customization.HairGradientColors;
            var root = colors.Count > 0 ? colors[0] : Color.Black;
            var tip = colors.Count > 1 ? colors[1] : root;
            hairGradient = new ArrivalHairGradient(root, tip,
                character.Customization.HairGradientStyle,
                character.Customization.HairGradientOffset);
        }

        var portrait = new ArrivalPortraitSnapshot(character.Species, character.Sex, character.Appearance, jobId, hairGradient,
            alternateTitle, alternateTitle != null ? character.Gender : null,
            character.Customization.WingTipsEnabled ? character.Customization.WingTipColor : null);
        var arrivalColor = notifyCrew ? Color.Gold : (Color?) null;
        if (jobId == "Captain")
            arrivalColor = Color.FromHex("#FFE056");

        _chatSystem.DispatchStationAnnouncement(station, AnnouncementKind.Station,
            body,
            Loc.GetString("latejoin-arrival-sender"),
            playDefaultSound: false,
            colorOverride: arrivalColor,
            senderLocId: "latejoin-arrival-sender",
            arrivalPortrait: portrait);
    }
}
