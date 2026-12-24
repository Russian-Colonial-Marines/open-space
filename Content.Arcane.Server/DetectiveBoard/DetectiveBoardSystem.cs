using System.Linq;
using System.Text;
using Content.Arcane.Server.Forensics;
using Content.Arcane.Shared.DetectiveBoard;
using Content.Arcane.Shared.Forensics;
using Content.Arcane.Shared.Photography;
using Content.Arcane.Shared.Paint;
using Content.Goobstation.Shared.TapeRecorder;
using Content.Server.Administration.Logs;
using Content.Shared.ActionBlocker;
using Content.Shared.CartridgeLoader.Cartridges;
using Content.Shared.Database;
using Content.Shared.GameTicking;
using Content.Shared.Forensics.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Paper;
using Content.Shared.Photography;
using Content.Shared.UserInterface;
using Robust.Shared.Containers;
using Robust.Shared.Timing;

namespace Content.Arcane.Server.DetectiveBoard;

public sealed partial class DetectiveBoardSystem : EntitySystem
{
    private static readonly EntProtoId FolderPrototype = "ArcaneDetectiveCase";
    private static readonly EntProtoId PlainPaper = "Paper";
    private static readonly EntProtoId OfficePaper = "PaperOffice";
    private static readonly EntProtoId ForensicReport = "ForensicReportPaper";
    private static readonly TimeSpan CommandWindow = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SyncInterval = TimeSpan.FromMilliseconds(500);
    private const int CommandsPerWindow = 12;

    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private IAdminLogManager _logs = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;
    [Dependency] private PaperSystem _paper = default!;
    [Dependency] private MetaDataSystem _meta = default!;

    private readonly Dictionary<(EntityUid Workspace, EntityUid Viewer), View> _views = new();
    private int _roundCreatedCases;
    private sealed class View
    {
        public EntityUid? Selected;
        public bool Ready;
        public TimeSpan WindowEnd;
        public TimeSpan NextSync;
        public int Commands;
        public EntityUid? PreviewFolder;
        public HashSet<int> Previews = new();
    }

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<DetectiveBoardComponent, InteractUsingEvent>(OnBoardUse);
        SubscribeLocalEvent<DetectiveBoardComponent, BoundUIOpenedEvent>(OnBoardOpen);
        SubscribeLocalEvent<DetectiveCaseComponent, BoundUIOpenedEvent>(OnCaseOpen);
        SubscribeLocalEvent<DetectiveBoardComponent, BoundUIClosedEvent>(OnBoardClose);
        SubscribeLocalEvent<DetectiveCaseComponent, BoundUIClosedEvent>(OnCaseClose);
        SubscribeLocalEvent<DetectiveCaseComponent, EntRemovedFromContainerMessage>(OnEvidenceRemoved);
        SubscribeLocalEvent<DetectiveBoardComponent, EntRemovedFromContainerMessage>(OnFolderRemoved);
        SubscribeLocalEvent<DetectiveCaseComponent, EntityTerminatingEvent>(OnCaseTerminating);
        SubscribeLocalEvent<DetectiveBoardComponent, EntityTerminatingEvent>(OnBoardTerminating);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ =>
        {
            _views.Clear();
            _roundCreatedCases = 0;
        });
        Subs.BuiEvents<DetectiveBoardComponent>(DetectiveBoardKey.Key, s => s.Event<DetectiveBoardCommandMessage>(OnBoardCommand));
        Subs.BuiEvents<DetectiveCaseComponent>(DetectiveBoardKey.Key, s => s.Event<DetectiveBoardCommandMessage>(OnCaseCommand));
    }

    private bool CanReach(EntityUid user, EntityUid owner)
        => !TerminatingOrDeleted(owner) && !TerminatingOrDeleted(user) &&
           _blocker.CanInteract(user, owner) && _interaction.IsAccessible(user, owner) &&
           _interaction.InRangeUnobstructed(user, owner);

    private bool FindContainer(EntityUid uid, string name, out BaseContainer container)
        => _containers.TryGetContainer(uid, name, out container!);

    private void OnBoardOpen(Entity<DetectiveBoardComponent> ent, ref BoundUIOpenedEvent ev) => Open(ent.Owner, ev);
    private void OnCaseOpen(Entity<DetectiveCaseComponent> ent, ref BoundUIOpenedEvent ev)
        => Open(ent.Owner, ev, caseFolder: true);
    private void OnBoardClose(Entity<DetectiveBoardComponent> ent, ref BoundUIClosedEvent ev) => Close(ent.Owner, ev);
    private void OnCaseClose(Entity<DetectiveCaseComponent> ent, ref BoundUIClosedEvent ev) => Close(ent.Owner, ev);

    private void Open(EntityUid owner, BoundUIOpenedEvent ev, bool caseFolder = false)
    {
        if (!Equals(ev.UiKey, DetectiveBoardKey.Key))
            return;

        if (!CanReach(ev.Actor, owner) || caseFolder && !_hands.IsHolding(ev.Actor, owner))
        {
            _ui.CloseUi(owner, DetectiveBoardKey.Key, ev.Actor);
            return;
        }

        _views[(owner, ev.Actor)] = new View();
    }

    private void Close(EntityUid owner, BoundUIClosedEvent ev)
    {
        if (Equals(ev.UiKey, DetectiveBoardKey.Key))
            _views.Remove((owner, ev.Actor));
    }

    private void OnBoardUse(Entity<DetectiveBoardComponent> board, ref InteractUsingEvent ev)
    {
        if (ev.Handled || !CanReach(ev.User, board.Owner) || _hands.GetActiveItem(ev.User) != ev.Used ||
            !FindContainer(board.Owner, DetectiveBoardComponent.CasesContainer, out var cases))
            return;

        if (HasComp<DetectiveCaseComponent>(ev.Used))
        {
            ev.Handled = true;
            if (cases.ContainedEntities.Count >= DetectiveBoardRules.CaseLimit || !_hands.CanDrop(ev.User, ev.Used) ||
                !_containers.Insert(ev.Used, cases))
                return;

            _ui.TryOpenUi(board.Owner, DetectiveBoardKey.Key, ev.User);
            if (_views.TryGetValue((board.Owner, ev.User), out var view))
                view.Selected = ev.Used;

            Record(ev.User, board.Owner, "inserted", ev.Used);
            Refresh(board.Owner);
            return;
        }

        if (Classify(ev.Used) == null)
            return;

        ev.Handled = true;
        if (!_ui.TryOpenUi(board.Owner, DetectiveBoardKey.Key, ev.User) ||
            !_views.TryGetValue((board.Owner, ev.User), out var opened))
            return;

        var folder = opened.Selected;
        if (folder == null && cases.ContainedEntities.Count == 1)
            folder = cases.ContainedEntities[0];

        // Never redirect evidence to another case when the selected one is sealed.
        if (folder is { } chosen && cases.Contains(chosen) && TryComp<DetectiveCaseComponent>(chosen, out var data) &&
            !data.Sealed)
        {
            opened.Selected = chosen;
            Attach((chosen, data), ev.User, ev.Used);
        }
    }

    private void OnBoardCommand(Entity<DetectiveBoardComponent> ent, ref DetectiveBoardCommandMessage ev)
        => Handle(ent.Owner, ev, true);

    private void OnCaseCommand(Entity<DetectiveCaseComponent> ent, ref DetectiveBoardCommandMessage ev)
        => Handle(ent.Owner, ev, false);

    private void Handle(EntityUid owner, DetectiveBoardCommandMessage ev, bool isBoard)
    {
        var user = ev.Actor;
        if (!_views.TryGetValue((owner, user), out var view) ||
            !_ui.IsUiOpen(owner, DetectiveBoardKey.Key, user) || !CanReach(user, owner) ||
            (!isBoard && !_hands.IsHolding(user, owner)) || ev.Text == null || ev.Text.Length > DetectiveBoardRules.NoteLimit)
            return;

        var now = _timing.RealTime;
        if (ev.Command == DetectiveCommand.Sync)
        {
            if (now < view.NextSync)
                return;

            view.Ready = true;
            view.NextSync = now + SyncInterval;
            SendSnapshot(owner, user);
            return;
        }

        if (!view.Ready)
            return;

        if (now >= view.WindowEnd)
        {
            view.WindowEnd = now + CommandWindow;
            view.Commands = 0;
        }

        if (view.Commands >= CommandsPerWindow)
            return;

        view.Commands++;

        if (isBoard && ev.Command == DetectiveCommand.NewCase)
        {
            if (FreeCasesRemaining(owner) <= 0)
            {
                SendSnapshot(owner, user);
                return;
            }

            if (!TryComp<DetectiveBoardComponent>(owner, out var boardComp) ||
                !FindContainer(owner, DetectiveBoardComponent.CasesContainer, out var cases) ||
                cases.ContainedEntities.Count >= DetectiveBoardRules.CaseLimit)
                return;

            var created = Spawn(FolderPrototype, Transform(owner).Coordinates);
            if (!_containers.Insert(created, cases))
            {
                QueueDel(created);
                return;
            }

            boardComp.CreatedCases++;
            _roundCreatedCases++;
            Rename((created, Comp<DetectiveCaseComponent>(created)), ev.Text);
            view.Selected = created;
            Record(user, owner, "created", created);
            Refresh(owner);
            // Only the transition to zero changes case creation in other open windows.
            if (_roundCreatedCases == DetectiveBoardRules.RoundCaseCreationLimit)
            {
                foreach (var board in _views.Keys.Select(k => k.Workspace).Distinct().ToArray())
                {
                    if (board != owner && HasComp<DetectiveBoardComponent>(board))
                        Refresh(board);
                }
            }
            return;
        }

        if (!TryGetEntity(ev.Folder, out var folderUid) || TerminatingOrDeleted(folderUid) ||
            EntityManager.IsQueuedForDeletion(folderUid.Value) ||
            !TryComp<DetectiveCaseComponent>(folderUid, out var data) ||
            !MatchesWorkspace(owner, folderUid.Value, isBoard))
            return;

        var folder = (folderUid.Value, data);
        if (ev.Command == DetectiveCommand.SelectCase)
        {
            view.Selected = folderUid;
            SendSnapshot(owner, user);
            return;
        }

        if (view.Selected != folderUid)
            return;

        // Inspection remains available in a handheld folder or sealed archive.
        if (ev.Command == DetectiveCommand.Inspect)
        {
            Inspect(owner, user, folder, ev.Card, ev.Other);
            return;
        }

        // Taking a folder transfers it without changing its evidence or seal.
        if (isBoard && ev.Command == DetectiveCommand.TakeCase)
        {
            if (EjectFolder(owner, folder.Item1, user))
                Record(user, owner, "took", folder.Item1);
            return;
        }

        if (!isBoard || data.Sealed)
            return;

        switch (ev.Command)
        {
            case DetectiveCommand.Rename:
                Rename(folder, ev.Text);
                RefreshCase(folder.Item1);
                break;
            case DetectiveCommand.DeleteCase:
                data.Sealed = true;
                Record(user, owner, "sealed", folder.Item1);
                RefreshCase(folder.Item1);
                break;
            case DetectiveCommand.Note:
                WriteNote(folder, user, ev.Text);
                break;
            case DetectiveCommand.AttachHeld when _hands.GetActiveItem(user) is { } item:
                Attach(folder, user, item);
                break;
            case DetectiveCommand.TakeBlank:
                TakeBlank(folder, user);
                break;
            case DetectiveCommand.Move when data.Cards.TryGetValue(ev.Card, out var card):
                card.Position = DetectiveBoardRules.Clamp(ev.Position, card.Size);
                RefreshCase(folder.Item1);
                break;
            case DetectiveCommand.Resize when data.Cards.TryGetValue(ev.Card, out var resized):
                resized.Size = DetectiveBoardRules.ClampSize(ev.Size);
                resized.Position = DetectiveBoardRules.Clamp(ev.Position, resized.Size);
                RefreshCase(folder.Item1);
                break;
            case DetectiveCommand.RenameCard when data.Cards.TryGetValue(ev.Card, out var renamed):
                var title = ev.Text.Trim();
                if (title.Length > DetectiveBoardRules.TitleLimit || title.Any(char.IsControl))
                    break;
                renamed.CustomTitle = title;
                RefreshCase(folder.Item1);
                break;
            case DetectiveCommand.Link:
            case DetectiveCommand.Unlink:
                ChangeLink(folder, ev.Card, ev.Other, ev.Command == DetectiveCommand.Link, ev.FirstRight, ev.SecondRight);
                break;
            case DetectiveCommand.Remove:
                RemoveCard(folder, user, ev.Card);
                break;
        }
    }

    private int FreeCasesRemaining(EntityUid board)
    {
        if (!TryComp<DetectiveBoardComponent>(board, out var comp))
            return 0;

        return Math.Max(0, Math.Min(
            DetectiveBoardRules.BoardCaseCreationLimit - comp.CreatedCases,
            DetectiveBoardRules.RoundCaseCreationLimit - _roundCreatedCases));
    }

    private bool MatchesWorkspace(EntityUid owner, EntityUid folder, bool isBoard)
        => isBoard
            ? FindContainer(owner, DetectiveBoardComponent.CasesContainer, out var cases) && cases.Contains(folder)
            : owner == folder;

    private void Rename(Entity<DetectiveCaseComponent> folder, string value)
    {
        var title = value.Trim();
        if (title.Length > DetectiveBoardRules.TitleLimit || title.Any(char.IsControl))
            return;

        folder.Comp.Title = title;
        if (title.Length != 0)
            _meta.SetEntityName(folder.Owner, title);
        else if (Prototype(folder.Owner) is { } prototype)
            _meta.SetEntityName(folder.Owner, prototype.Name);
    }

    private bool EjectFolder(EntityUid board, EntityUid folder, EntityUid user)
    {
        if (!FindContainer(board, DetectiveBoardComponent.CasesContainer, out var cases) ||
            !cases.Contains(folder) || !_containers.Remove(folder, cases, destination: DropLocation(user)))
            return false;

        _hands.PickupOrDrop(user, folder);
        return true;
    }

    private static bool IsPlainBlank(PaperComponent paper)
        => !paper.EditingDisabled && paper.StampedBy.Count == 0 && string.IsNullOrWhiteSpace(paper.Content);

    private bool IsStockPaper(EntityUid item)
    {
        var prototype = MetaData(item).EntityPrototype?.ID;
        return (PlainPaper.Equals(prototype) || OfficePaper.Equals(prototype)) &&
               !HasComp<PhotographComponent>(item) && !HasComp<NanoTaskPrintedComponent>(item) &&
               TryComp<PaperComponent>(item, out var paper) && IsPlainBlank(paper);
    }

    private IEnumerable<EntityUid> BlankSheets(Entity<DetectiveCaseComponent> folder, BaseContainer evidence)
        => evidence.ContainedEntities.Where(item => !TerminatingOrDeleted(item) && IsStockPaper(item) &&
            !folder.Comp.Cards.Values.Any(card => card.Item == item));

    private void Attach(Entity<DetectiveCaseComponent> folder, EntityUid actor, EntityUid item)
    {
        if (folder.Comp.Sealed || _hands.GetActiveItem(actor) != item || Classify(item) == null ||
            !HasComp<Content.Shared.Item.ItemComponent>(item) || !_hands.CanDrop(actor, item) ||
            !FindContainer(folder.Owner, DetectiveCaseComponent.EvidenceContainer, out var evidence))
            return;

        if (IsStockPaper(item))
        {
            if (BlankSheets(folder, evidence).Count() >= DetectiveBoardRules.PaperLimit ||
                !_containers.Insert(item, evidence))
                return;

            Record(actor, folder.Owner, "inserted blank paper", item);
            RefreshCase(folder.Owner);
            return;
        }

        if (folder.Comp.Cards.Count >= DetectiveBoardRules.CardLimit || !_containers.Insert(item, evidence))
            return;

        AddCard(folder.Comp, new DetectiveCard { Item = item });
        Record(actor, folder.Owner, "attached", item);
        RefreshCase(folder.Owner);
    }

    private void WriteNote(Entity<DetectiveCaseComponent> folder, EntityUid user, string text)
    {
        var note = text.Trim();
        if (note.Length == 0 || note.Any(c => char.IsControl(c) && c is not ('\t' or '\n' or '\r')) ||
            folder.Comp.Cards.Count >= DetectiveBoardRules.CardLimit ||
            !FindContainer(folder.Owner, DetectiveCaseComponent.EvidenceContainer, out var evidence))
            return;

        var item = BlankSheets(folder, evidence).FirstOrDefault();
        if (!item.IsValid() || !TryComp<PaperComponent>(item, out var sheet) || note.Length > sheet.ContentSize)
            return;

        var attempt = new PaperWriteAttemptEvent(item);
        RaiseLocalEvent(user, ref attempt);
        if (attempt.Cancelled)
            return;

        // A supply sheet becomes the note itself. The same entity remains in the physical case.
        _paper.SetContent((item, sheet), note, user);
        AddCard(folder.Comp, new DetectiveCard { Item = item, IsNote = true });
        Record(user, folder.Owner, "wrote a note on", item);
        RefreshCase(folder.Owner);
    }

    private void TakeBlank(Entity<DetectiveCaseComponent> folder, EntityUid user)
    {
        if (!FindContainer(folder.Owner, DetectiveCaseComponent.EvidenceContainer, out var evidence))
            return;

        var item = BlankSheets(folder, evidence).FirstOrDefault();
        if (!item.IsValid() || !_containers.Remove(item, evidence, destination: DropLocation(user)))
            return;

        _hands.PickupOrDrop(user, item);
        Record(user, folder.Owner, "took blank paper", item);
    }

    private static void AddCard(DetectiveCaseComponent data, DetectiveCard card)
    {
        card.Position = FindUnoccupiedPosition(data.Cards.Values, card.Size);
        data.Cards.Add(++data.NextCard, card);
    }

    private static Vector2i FindUnoccupiedPosition(IReadOnlyCollection<DetectiveCard> cards, Vector2i size)
    {
        bool IsFree(Vector2i point)
        {
            foreach (var card in cards)
            {
                if (point.X < card.Position.X + card.Size.X && point.X + size.X > card.Position.X &&
                    point.Y < card.Position.Y + card.Size.Y && point.Y + size.Y > card.Position.Y)
                    return false;
            }

            return true;
        }

        // Keep the compact four-column layout unless cards have been moved over its slots.
        for (var index = 0; index < DetectiveBoardRules.CardLimit; index++)
        {
            var point = DetectiveBoardRules.Clamp(new Vector2i(12 + index % 4 * 175, 12 + index / 4 * 122), size);
            if (IsFree(point))
                return point;
        }

        var max = DetectiveBoardRules.CanvasSize - size;
        for (var y = 0; y <= max.Y; y += size.Y)
        for (var x = 0; x <= max.X; x += size.X)
        {
            var point = new Vector2i(x, y);
            if (IsFree(point))
                return point;
        }

        return Vector2i.Zero;
    }

    private void ChangeLink(Entity<DetectiveCaseComponent> folder, int one, int two, bool attach,
        bool firstRight, bool secondRight)
    {
        var data = folder.Comp;
        if (one == two || !data.Cards.ContainsKey(one) || !data.Cards.ContainsKey(two))
            return;

        var link = new DetectiveLink(one, two, firstRight, secondRight);
        var index = data.Links.FindIndex(existing => existing.First == link.First && existing.Second == link.Second);
        if (attach)
        {
            if (data.Links.Count >= DetectiveBoardRules.LinkLimit || index != -1)
                return;
            data.Links.Add(link);
        }
        else
        {
            if (index == -1)
                return;
            data.Links.RemoveAt(index);
        }

        RefreshCase(folder.Owner);
    }

    private void RemoveCard(Entity<DetectiveCaseComponent> folder, EntityUid user, int id)
    {
        if (!folder.Comp.Cards.TryGetValue(id, out var card))
            return;

        if (card.Item is not { } item ||
            !FindContainer(folder.Owner, DetectiveCaseComponent.EvidenceContainer, out var evidence) ||
            !evidence.Contains(item))
        {
            DiscardCard(folder.Comp, id);
            RefreshCase(folder.Owner);
            return;
        }

        // Successful removal updates cards, links and viewers synchronously in OnEvidenceRemoved.
        if (!_containers.Remove(item, evidence, destination: DropLocation(user)) || TerminatingOrDeleted(item))
            return;

        _hands.PickupOrDrop(user, item);
        Record(user, folder.Owner, "removed", item);
    }

    private static void DiscardCard(DetectiveCaseComponent data, int id)
    {
        data.Cards.Remove(id);
        data.Links.RemoveAll(link => link.First == id || link.Second == id);
    }

    private void OnEvidenceRemoved(Entity<DetectiveCaseComponent> folder, ref EntRemovedFromContainerMessage ev)
    {
        if (ev.Container.ID != DetectiveCaseComponent.EvidenceContainer)
            return;

        foreach (var (id, card) in folder.Comp.Cards)
        {
            if (card.Item != ev.Entity)
                continue;

            DiscardCard(folder.Comp, id);
            break;
        }

        RefreshCase(folder.Owner);
    }

    private void OnFolderRemoved(Entity<DetectiveBoardComponent> board, ref EntRemovedFromContainerMessage ev)
    {
        if (ev.Container.ID == DetectiveBoardComponent.CasesContainer)
            Refresh(board.Owner);
    }

    private void OnCaseTerminating(Entity<DetectiveCaseComponent> folder, ref EntityTerminatingEvent ev)
        => ReleaseEvidence(folder.Owner);

    private void OnBoardTerminating(Entity<DetectiveBoardComponent> board, ref EntityTerminatingEvent ev)
    {
        var drop = DropLocation(board.Owner);
        if (!TerminatingOrDeleted(drop.EntityId) &&
            FindContainer(board.Owner, DetectiveBoardComponent.CasesContainer, out var cases))
            _containers.EmptyContainer(cases, force: true, destination: drop);
    }

    private void ReleaseEvidence(EntityUid folder)
    {
        var drop = DropLocation(folder);
        if (!TerminatingOrDeleted(drop.EntityId) &&
            FindContainer(folder, DetectiveCaseComponent.EvidenceContainer, out var evidence))
            _containers.EmptyContainer(evidence, force: true, destination: drop);
    }

    private Robust.Shared.Map.EntityCoordinates DropLocation(EntityUid origin)
        => _transform.GetMoverCoordinates(origin);

    private void Record(EntityUid actor, EntityUid workspace, string action, EntityUid item)
        => _logs.Add(LogType.Action, LogImpact.Low, $"Detective case: {ToPrettyString(actor)} {action} {ToPrettyString(item)} at {ToPrettyString(workspace)}");

    private void RefreshCase(EntityUid folder)
    {
        Refresh(folder);
        if (_containers.TryGetContainingContainer(folder, out var cases) &&
            cases.ID == DetectiveBoardComponent.CasesContainer)
            Refresh(cases.Owner);
    }

    private void Refresh(EntityUid owner)
    {
        if (TerminatingOrDeleted(owner))
            return;

        foreach (var actor in _ui.GetActors(owner, DetectiveBoardKey.Key).ToArray())
            SendSnapshot(owner, actor);
    }

    private void SendSnapshot(EntityUid owner, EntityUid user)
    {
        if (!_views.TryGetValue((owner, user), out var view))
            return;

        var isBoard = HasComp<DetectiveBoardComponent>(owner);
        if (!CanReach(user, owner) || (!isBoard && !_hands.IsHolding(user, owner)))
        {
            // Access changed before this update; close rather than leaving a stale case on screen.
            _ui.CloseUi(owner, DetectiveBoardKey.Key, user);
            return;
        }

        if (!view.Ready)
            return;

        List<EntityUid> accessible = isBoard
            ? FindContainer(owner, DetectiveBoardComponent.CasesContainer, out var cases)
                ? cases.ContainedEntities.Where(it => HasComp<DetectiveCaseComponent>(it) && !TerminatingOrDeleted(it)).ToList()
                : []
            : [owner];

        if (view.Selected is not { } chosen || !accessible.Contains(chosen))
            view.Selected = accessible.Count == 1 ? accessible[0] : null;

        if (view.PreviewFolder != view.Selected)
        {
            view.PreviewFolder = view.Selected;
            view.Previews.Clear();
        }

        var folders = accessible.Select(uid => new DetectiveCaseEntry(GetNetEntity(uid), Comp<DetectiveCaseComponent>(uid).Title)).ToArray();
        var cards = new List<DetectiveCardEntry>();
        DetectiveLink[] links = [];
        var isSealed = false;
        if (view.Selected is { } folder && TryComp<DetectiveCaseComponent>(folder, out var data))
        {
            isSealed = data.Sealed;
            foreach (var (id, card) in data.Cards)
            {
                if (card.Item is not { } item || !SourceStillPresent(folder, item) || Classify(item) is not { } kind)
                    continue;

                var title = card.IsNote ? "" : Name(item);
                cards.Add(new DetectiveCardEntry(id, card.Position, card.IsNote ? DetectiveEvidenceKind.Note : kind,
                    title, card.Size, card.CustomTitle));
            }

            var listed = cards.Select(card => card.Id).ToHashSet();
            links = data.Links.Where(link => listed.Contains(link.First) && listed.Contains(link.Second)).ToArray();
        }

        var stockCount = view.Selected is { } current && TryComp<DetectiveCaseComponent>(current, out var selectedCase) &&
            FindContainer(current, DetectiveCaseComponent.EvidenceContainer, out var stock)
            ? BlankSheets((current, selectedCase), stock).Count()
            : 0;
        var freeCases = isBoard ? FreeCasesRemaining(owner) : 0;
        _ui.ServerSendUiMessage(owner, DetectiveBoardKey.Key, new DetectiveBoardSnapshot(isBoard, folders,
            view.Selected is { } selected ? GetNetEntity(selected) : NetEntity.Invalid, cards.ToArray(), links,
            stockCount, isSealed, freeCases), user);

        if (view.Selected is not { } photoFolder || !TryComp<DetectiveCaseComponent>(photoFolder, out var contents))
            return;

        view.Previews.RemoveWhere(id => !contents.Cards.ContainsKey(id));
        foreach (var card in cards)
        {
            if (card.Kind != DetectiveEvidenceKind.Photo || view.Previews.Contains(card.Id) ||
                contents.Cards[card.Id].Item is not { } item ||
                !TryComp<ScenePhotoComponent>(item, out var photo) ||
                photo.Pixels is not { Length: ScenePhotoRules.PixelBytes } pixels)
                continue;

            view.Previews.Add(card.Id);
            var thumbnail = CreatePreview(pixels);
            _ui.ServerSendUiMessage(owner, DetectiveBoardKey.Key,
                new DetectivePhotoPreview(GetNetEntity(photoFolder), card.Id, thumbnail), user);
        }
    }

    private static byte[] CreatePreview(byte[] pixels)
    {
        const int stride = ScenePhotoRules.Side / DetectivePhotoPreview.Side;
        var thumbnail = new byte[DetectivePhotoPreview.Size];
        for (var y = 0; y < DetectivePhotoPreview.Side; y++)
        for (var x = 0; x < DetectivePhotoPreview.Side; x++)
        {
            var source = ((y * stride + stride / 2) * ScenePhotoRules.Side + x * stride + stride / 2) * 3;
            var target = (y * DetectivePhotoPreview.Side + x) * 3;
            Array.Copy(pixels, source, thumbnail, target, 3);
        }

        return thumbnail;
    }

    private bool SourceStillPresent(EntityUid folder, EntityUid item)
        => !TerminatingOrDeleted(item) && FindContainer(folder, DetectiveCaseComponent.EvidenceContainer, out var evidence) &&
           evidence.Contains(item);

    private DetectiveEvidenceKind? Classify(EntityUid item)
    {
        if (TryComp<ScenePhotoComponent>(item, out var photo) && ScenePhotoRules.ValidImage(photo.Pixels))
            return DetectiveEvidenceKind.Photo;
        if (HasComp<TapeCassetteComponent>(item))
            return DetectiveEvidenceKind.Tape;
        if (TryComp<ForensicPadComponent>(item, out var pad))
            return pad.Used ? DetectiveEvidenceKind.Fingerprint : null;
        if (HasComp<ArcaneFieldSampleComponent>(item))
            return HasComp<ArcaneCollectedSampleComponent>(item) ? DetectiveEvidenceKind.FieldSample : null;
        if (TryComp<PaintSurfaceComponent>(item, out var surface) && surface.Image is { } image && image.IsValid())
            return DetectiveEvidenceKind.Drawing;
        if (TryComp<PaperComponent>(item, out _))
            return ForensicReport.Equals(MetaData(item).EntityPrototype?.ID)
                ? DetectiveEvidenceKind.Forensics
                : DetectiveEvidenceKind.Paper;
        return null;
    }

    private bool CanReadPaper(EntityUid item, EntityUid user)
    {
        var userAttempt = new UserOpenActivatableUIAttemptEvent(user, item, silent: true);
        RaiseLocalEvent(user, userAttempt);
        if (userAttempt.Cancelled)
            return false;

        var paperAttempt = new ActivatableUIOpenAttemptEvent(user, silent: true);
        RaiseLocalEvent(item, paperAttempt);
        return !paperAttempt.Cancelled;
    }

    private void Inspect(EntityUid workspace, EntityUid user, Entity<DetectiveCaseComponent> folder, int id, int page)
    {
        if (!folder.Comp.Cards.TryGetValue(id, out var card) || card.Item is not { } item ||
            !SourceStillPresent(folder.Owner, item) || Classify(item) is not { } kind)
            return;

        var title = card.CustomTitle.Length != 0
            ? card.CustomTitle
            : card.IsNote ? "" : Name(item);
        var text = "";
        var truncated = false;
        byte[]? pixels = null;
        PaintImage? drawing = null;
        PaperComponent.PaperBoundUserInterfaceState? paper = null;
        string? paperPrototype = null;
        ForensicSampleIdentity? fieldSample = null;
        ScenePhotoInscriptionState? photoInscription = null;
        switch (kind)
        {
            case DetectiveEvidenceKind.Photo:
                pixels = Comp<ScenePhotoComponent>(item).Pixels;
                if (TryComp<ScenePhotoInscriptionComponent>(item, out var inscription))
                    photoInscription = new ScenePhotoInscriptionState(inscription.Caption, inscription.StampName);
                break;
            case DetectiveEvidenceKind.Drawing:
                drawing = LimitDrawing(Comp<PaintSurfaceComponent>(item).Image!);
                break;
            case DetectiveEvidenceKind.Fingerprint:
                text = Comp<ForensicPadComponent>(item).Sample;
                break;
            case DetectiveEvidenceKind.FieldSample:
                fieldSample = Comp<ArcaneCollectedSampleComponent>(item).Sample.Summary.IdentifySample();
                break;
            case DetectiveEvidenceKind.Tape:
                var tapePages = BuildTapePages(Comp<TapeCassetteComponent>(item).RecordedData, out var tapeTruncated);
                page = Math.Clamp(page, 0, tapePages.Count - 1);
                var (transcript, cues) = tapePages[page];
                _ui.ServerSendUiMessage(workspace, DetectiveBoardKey.Key,
                    new DetectiveEvidenceDetail(GetNetEntity(folder.Owner), id, title, transcript, null, page,
                        tapePages.Count, truncated: tapeTruncated, tapeCues: cues), user);
                return;
            default:
                if (!CanReadPaper(item, user))
                    break;

                var sheet = Comp<PaperComponent>(item);
                truncated = sheet.Content.Length > DetectiveBoardRules.PaperTextLimit;
                var content = truncated
                    ? sheet.Content[..DetectiveBoardRules.PaperTextLimit]
                    : sheet.Content;
                paper = new PaperComponent.PaperBoundUserInterfaceState(content, new List<StampDisplayInfo>(sheet.StampedBy),
                    PaperComponent.PaperAction.Read);
                paperPrototype = MetaData(item).EntityPrototype?.ID;
                break;
        }

        const int length = DetectiveBoardRules.DetailPageLimit;
        var pages = Math.Max(1, (text.Length + length - 1) / length);
        page = Math.Clamp(page, 0, pages - 1);
        var start = page * length;
        var body = text.Substring(start, Math.Min(length, text.Length - start));
        _ui.ServerSendUiMessage(workspace, DetectiveBoardKey.Key,
            new DetectiveEvidenceDetail(GetNetEntity(folder.Owner), id, title, body, pixels, page, pages,
                paper, paperPrototype, drawing, truncated, fieldSample, photoInscription: photoInscription), user);
    }

    private static List<(string Text, DetectiveTapeCue[]? Cues)> BuildTapePages(
        IEnumerable<TapeCassetteRecordedMessage> entries, out bool truncated)
    {
        const int pageLimit = DetectiveBoardRules.DetailPageLimit;
        const int cueLimit = DetectiveBoardRules.TapeCueLabelLimit;
        const int totalLimit = DetectiveBoardRules.TapeTranscriptLimit;
        var pages = new List<(string, DetectiveTapeCue[]?)>();
        var body = new StringBuilder();
        var cues = new List<DetectiveTapeCue>();
        var used = 0;
        var total = 0;
        truncated = false;

        void FinishPage()
        {
            pages.Add((body.ToString(), cues.Count > 0 ? cues.ToArray() : null));
            body.Clear();
            cues.Clear();
            used = 0;
        }

        foreach (var entry in entries.OrderBy(entry => entry.Timestamp))
        {
            var timestamp = $"[{entry.Timestamp:0.0}] ";
            if (entry.CueText is { } cue)
            {
                // Reserve bounded presentation space, and keep each cue on a single page.
                var size = timestamp.Length + cueLimit + Environment.NewLine.Length;
                if (size > totalLimit - total)
                {
                    truncated = true;
                    break;
                }

                if (size > pageLimit - used)
                    FinishPage();

                body.Append(timestamp);
                cues.Add(new DetectiveTapeCue(body.Length, cue));
                body.AppendLine();
                total += size;
                used += size;
                continue;
            }

            var literal = $"{timestamp}{entry.Name ?? "?"}: {entry.Message}{Environment.NewLine}";
            if (literal.Length > totalLimit - total)
            {
                truncated = true;
                break;
            }

            total += literal.Length;
            for (var start = 0; start < literal.Length;)
            {
                var count = Math.Min(pageLimit - used, literal.Length - start);
                if (count > 0 && start + count < literal.Length &&
                    char.IsHighSurrogate(literal[start + count - 1]) && char.IsLowSurrogate(literal[start + count]))
                    count--;

                if (count == 0)
                {
                    FinishPage();
                    continue;
                }

                body.Append(literal, start, count);
                start += count;
                used += count;
            }
        }

        if (used > 0 || pages.Count == 0)
            FinishPage();

        return pages;
    }

    private static PaintImage LimitDrawing(PaintImage original)
    {
        var scale = Math.Min(1f, (float) DetectiveBoardRules.DrawingSizeLimit / Math.Max(original.Width, original.Height));
        var width = Math.Max(1, (int) (original.Width * scale));
        var height = Math.Max(1, (int) (original.Height * scale));
        var pixels = new byte[width * height];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            pixels[y * width + x] = original.Pixels[(y * original.Height / height) * original.Width + x * original.Width / width];

        return new PaintImage(width, height, new List<Color>(original.Palette), pixels);
    }
}
