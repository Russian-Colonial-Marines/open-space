using Content.Arcane.Shared.Forensics;
using JetBrains.Annotations;
using Robust.Shared.Timing;
using CancellationTokenSource = System.Threading.CancellationTokenSource;

namespace Content.Arcane.Client.Forensics;

[UsedImplicitly]
public sealed class ArcaneForensicHistoryBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private const int MaxSyncAttempts = 20;
    private int _syncAttempts;
    private ArcaneForensicHistoryWindow? _window;
    private CancellationTokenSource? _initialSync;

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<ArcaneForensicHistoryWindow>();
        _window.Command += SendMessage;
        _window.OnClose += StopSync;
        _syncAttempts = 0;
        _initialSync = new CancellationTokenSource();
        Timer.SpawnRepeating(500, RequestInitialHistory, _initialSync.Token);
        RequestInitialHistory();
    }

    private void RequestInitialHistory()
    {
        if (_initialSync == null)
            return;

        SendMessage(new ForensicHistoryCommand(ForensicHistoryAction.Select));
        if (++_syncAttempts >= MaxSyncAttempts)
            StopSync();
    }

    private void StopSync()
    {
        _initialSync?.Cancel();
        _initialSync?.Dispose();
        _initialSync = null;
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        if (message is ForensicHistoryView history)
        {
            StopSync();
            _window?.UpdateHistory(history);
        }
        else if (message is ForensicHistorySelectionRejected rejected)
        {
            _window?.SelectionRejected(rejected.Request);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && _window != null)
        {
            StopSync();
            _window.Command -= SendMessage;
            _window.OnClose -= StopSync;
            _window = null;
        }
        base.Dispose(disposing);
    }
}
