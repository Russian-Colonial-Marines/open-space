using Content.Arcane.Shared.Clipboard;
using Content.Arcane.Shared.NoticeBoard;
using Content.Shared.Interaction;
using Content.Shared.Paper;

namespace Content.Arcane.Shared.Paper;

/// <summary>
/// Checks the range of an open paper UI through the notice board or clipboard holding the paper.
/// </summary>
public sealed partial class SharedArcanePaperUiRangeSystem : EntitySystem
{
    [Dependency] private SharedNoticeBoardInteractionSystem _noticeBoards = default!;
    [Dependency] private SharedPaperClipboardSystem _clipboards = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PaperComponent, BoundUiRangeTargetEvent>(OnPaperUiRangeTarget);
    }

    private void OnPaperUiRangeTarget(Entity<PaperComponent> paper, ref BoundUiRangeTargetEvent args)
    {
        _noticeBoards.SetPaperUiRangeTarget(paper, ref args);
        if (args.RangeTarget == null)
            _clipboards.SetPaperUiRangeTarget(paper, ref args);
    }
}
