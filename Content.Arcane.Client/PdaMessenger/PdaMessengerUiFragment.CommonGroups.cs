using System.Linq;
using Content.Arcane.Shared.PdaMessenger;

namespace Content.Arcane.Client.PdaMessenger;

public sealed partial class PdaMessengerUiFragment
{
    private sealed record CommonGroupsLookup(Guid Id, string Viewer, string Peer, string? Origin,
        Action<List<PdaMessengerCommonGroup>> Display);

    private CommonGroupsLookup? _commonGroupsLookup;

    private void RequestCommonGroups(string peer, Action<List<PdaMessengerCommonGroup>> display)
    {
        _commonGroupsLookup = null;
        if (_state is not { Status: PdaMessengerStatus.Connected, Self: { } viewer } || viewer.UserId == peer)
        {
            display([]);
            return;
        }

        var requestId = Guid.NewGuid();
        _commonGroupsLookup = new CommonGroupsLookup(requestId, viewer.UserId, peer, _state.ActiveConversationId, display);
        OnAction?.Invoke(new PdaMessengerCommonGroupsRequest(requestId, peer));
    }

    internal void ReceiveCommonGroups(PdaMessengerCommonGroupsReply reply)
    {
        if (!IsInsideTree || _commonGroupsLookup is not { } expected ||
            _state is not { Status: PdaMessengerStatus.Connected, Self: { } viewer } state ||
            expected.Id != reply.RequestId || expected.Viewer != viewer.UserId || expected.Viewer != reply.ViewerId ||
            expected.Peer != reply.PeerId || expected.Origin != state.ActiveConversationId)
            return;

        _commonGroupsLookup = null;
        var current = state.Conversations.Where(thread => thread.IsGroup).Select(thread => thread.ConversationId).ToHashSet();
        expected.Display(reply.Groups.FindAll(group => current.Contains(group.ConversationId)));
    }

    private void RefreshCommonGroupsShortcut(string peer, BoxContainer section, Action profile)
    {
        section.Visible = false;
        section.RemoveAllChildren();
        RequestCommonGroups(peer, groups =>
        {
            if (groups.Count == 0)
                return;

            var text = Loc.GetString("pda-messenger-ui-common-groups-count", ("count", groups.Count));
            var button = new Button { Text = text, ClipText = true, HorizontalExpand = true, StyleBoxOverride = _toolbarNormal,
                ToolTip = T("common-groups") };
            button.Label.FontColorOverride = _palette.Fg;
            button.OnPressed += _ => ShowCommonGroups(peer, profile);
            section.AddChild(button);
            section.Visible = true;
        });
    }

    private void ShowCommonGroups(string peer, Action profile)
    {
        BeginAux(T("common-groups"), () => ShowCommonGroups(peer, profile), profile, iconBack: true);
        var list = ListArea();
        var previous = _state;

        void Reload()
        {
            list.RemoveAllChildren();
            list.AddChild(new Label { Text = T("common-groups-loading"), FontColorOverride = _palette.FgMuted });
            RequestCommonGroups(peer, groups =>
            {
                list.RemoveAllChildren();
                if (groups.Count == 0)
                {
                    list.AddChild(new Label { Text = T("common-groups-empty"), FontColorOverride = _palette.FgMuted });
                    return;
                }

                foreach (var group in groups.OrderBy(entry => entry.Title, StringComparer.CurrentCultureIgnoreCase))
                {
                    var item = new Button { Text = group.Title, ToolTip = group.Title, ClipText = true,
                        HorizontalExpand = true, StyleBoxOverride = _toolbarNormal };
                    item.Label.FontColorOverride = _palette.Fg;
                    item.OnPressed += _ =>
                    {
                        if (_state is { } state && state.Conversations.Find(entry => entry.IsGroup &&
                            entry.ConversationId == group.ConversationId) is { ConversationId: not null } current)
                        {
                            CloseAux();
                            SelectPeer(current.Peer);
                        }
                        else
                            Reload();
                    };
                    list.AddChild(item);
                }
            });
        }

        _refreshAux = next =>
        {
            if (previous == null || CommonGroupScopeChanged(previous, next))
                Reload();
            previous = next;
        };
        Reload();
    }

    private static bool CommonGroupScopeChanged(PdaMessengerUiState previous, PdaMessengerUiState next)
        => previous.Status != next.Status || previous.ActiveConversationId != next.ActiveConversationId ||
           !GroupScope(previous).SequenceEqual(GroupScope(next));

    private static IEnumerable<(string Id, string Name, int Size)> GroupScope(PdaMessengerUiState state)
        => state.Conversations.Where(entry => entry.IsGroup)
            .OrderBy(entry => entry.ConversationId, StringComparer.Ordinal)
            .Select(entry => (entry.ConversationId, entry.Peer.Name, entry.ParticipantCount));
}
