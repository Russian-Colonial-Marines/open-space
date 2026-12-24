using System.Linq;
using Content.Arcane.Common.Paper;
using Content.Arcane.Shared.Photography;
using Content.Shared.Interaction;
using Content.Shared.Paper;
using Content.Shared.Tag;
using Content.Trauma.Common.Chat;
using Robust.Shared.Audio.Systems;

namespace Content.Arcane.Server.Photography;

public sealed partial class ScenePhotoSystem
{
    private static readonly ProtoId<TagPrototype> PenTag = "Pen";

    [Dependency] private MetaDataSystem _metaData = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private TagSystem _tags = default!;

    private void InitializeInscription()
    {
        SubscribeLocalEvent<ScenePhotoInscriptionComponent, ComponentStartup>(OnInscriptionStartup);
        SubscribeLocalEvent<ScenePhotoInscriptionComponent, InteractUsingEvent>(OnInscriptionTool);
        Subs.BuiEvents<ScenePhotoInscriptionComponent>(ScenePhotoUiKey.EditCaption,
            s => s.Event<ScenePhotoSaveCaptionMessage>(OnSaveCaption));
    }

    private void OnInscriptionStartup(Entity<ScenePhotoInscriptionComponent> photo, ref ComponentStartup args)
    {
        if (photo.Comp.IsFinalized)
            EnsureComp<FinalizedScenePhotoComponent>(photo.Owner);

        UpdateInscriptionUi(photo.Owner);
    }

    private void OnInscriptionTool(Entity<ScenePhotoInscriptionComponent> photo, ref InteractUsingEvent args)
    {
        if (args.Handled)
            return;

        var isStamp = TryComp<StampComponent>(args.Used, out var stamp);
        if (!isStamp && !_tags.HasTag(args.Used, PenTag))
            return;

        args.Handled = true;
        if (!CanUseInscriptionTool(photo, args.User, args.Used))
            return;

        if (photo.Comp.IsFinalized)
        {
            _popup.PopupEntity(Loc.GetString("scene-photo-inscription-locked"), photo, args.User);
            return;
        }

        if (isStamp && stamp != null)
        {
            photo.Comp.StampName = stamp.StampedName;
            FinalizeInscription(photo);

            var imprinted = new StampImprintedEvent();
            RaiseLocalEvent(args.Used, ref imprinted);
            _audio.PlayPvs(stamp.Sound, photo.Owner);
            _popup.PopupEntity(Loc.GetString("scene-photo-stamped"), photo, args.User);
            return;
        }

        if (!TryCanWriteCaption(photo.Owner, args.User))
            return;

        if (!_ui.HasUi(photo.Owner, ScenePhotoUiKey.EditCaption))
            _ui.SetUi(photo.Owner, ScenePhotoUiKey.EditCaption, new InterfaceData("ScenePhotoCaptionBoundUserInterface"));

        if (!_ui.IsUiOpen(photo.Owner, ScenePhotoUiKey.EditCaption, args.User) &&
            _ui.TryOpenUi(photo.Owner, ScenePhotoUiKey.EditCaption, args.User))
            photo.Comp.Editors[args.User] = args.Used;
    }

    private void OnSaveCaption(Entity<ScenePhotoInscriptionComponent> photo, ref ScenePhotoSaveCaptionMessage args)
    {
        if (!_ui.IsUiOpen(photo.Owner, ScenePhotoUiKey.EditCaption, args.Actor) ||
            !photo.Comp.Editors.TryGetValue(args.Actor, out var pen))
            return;

        if (photo.Comp.IsFinalized || !CanUseInscriptionTool(photo, args.Actor, pen) || !_tags.HasTag(pen, PenTag) ||
            !TryCanWriteCaption(photo.Owner, args.Actor))
        {
            _ui.CloseUi(photo.Owner, ScenePhotoUiKey.EditCaption, args.Actor);
            return;
        }

        if (string.IsNullOrWhiteSpace(args.Caption) ||
            args.Caption.Length > ScenePhotoInscriptionComponent.MaxCaptionLength || args.Caption.Any(char.IsControl))
        {
            _popup.PopupEntity(
                Loc.GetString("scene-photo-caption-invalid", ("max", ScenePhotoInscriptionComponent.MaxCaptionLength)),
                photo,
                args.Actor);
            return;
        }

        var caption = args.Caption.Trim();
        var message = new UserMessageAttemptEvent(args.Actor, caption);
        RaiseLocalEvent(pen, ref message, true);
        if (message.Cancelled)
            return;

        photo.Comp.Caption = caption;
        _metaData.SetEntityName(photo.Owner, caption);
        FinalizeInscription(photo);
        _popup.PopupEntity(Loc.GetString("scene-photo-caption-written"), photo, args.Actor);
    }

    private bool TryCanWriteCaption(EntityUid photo, EntityUid user)
    {
        var attempt = new PaperWriteAttemptEvent(photo);
        RaiseLocalEvent(user, ref attempt);
        if (!attempt.Cancelled)
            return true;

        if (attempt.FailReason is { } reason)
            _popup.PopupEntity(Loc.GetString(reason), photo, user);

        return false;
    }

    private bool CanUseInscriptionTool(EntityUid photo, EntityUid actor, EntityUid tool)
        => !TerminatingOrDeleted(photo) && !TerminatingOrDeleted(tool) &&
           _hands.GetActiveItem(actor) == tool && _blocker.CanUseHeldEntity(actor, tool) && CanView(actor, photo);

    private void FinalizeInscription(Entity<ScenePhotoInscriptionComponent> photo)
    {
        EnsureComp<FinalizedScenePhotoComponent>(photo.Owner);
        _ui.CloseUi(photo.Owner, ScenePhotoUiKey.EditCaption);
        photo.Comp.Editors.Clear();
        UpdateInscriptionUi(photo.Owner);
    }

    private void UpdateInscriptionUi(EntityUid photo)
    {
        if (_ui.HasUi(photo, ScenePhotoUiKey.Key) && TryComp<ScenePhotoInscriptionComponent>(photo, out var inscription))
            _ui.SetUiState(photo, ScenePhotoUiKey.Key, new ScenePhotoInscriptionState(inscription.Caption, inscription.StampName));
    }
}
