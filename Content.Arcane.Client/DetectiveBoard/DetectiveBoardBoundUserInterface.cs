using Content.Arcane.Shared.DetectiveBoard;
using JetBrains.Annotations;
using Robust.Shared.Timing;
using CancellationTokenSource = System.Threading.CancellationTokenSource;

namespace Content.Arcane.Client.DetectiveBoard;

[UsedImplicitly]
public sealed class DetectiveBoardBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private const int InitialSyncIntervalMs = 500;
    private DetectiveBoardWindow? _window;
    private CancellationTokenSource? _initialSync;

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<DetectiveBoardWindow>();
        _window.Command += SendMessage;
        _window.OnClose += StopInitialSync;
        _initialSync = new CancellationTokenSource();
        Timer.SpawnRepeating(InitialSyncIntervalMs, SendSync, _initialSync.Token);
        SendSync();
    }

    private void SendSync() => SendMessage(new DetectiveBoardCommandMessage(DetectiveCommand.Sync));

    private void StopInitialSync()
    {
        _initialSync?.Cancel();
        _initialSync?.Dispose();
        _initialSync = null;
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        if (_window == null)
            return;

        switch (message)
        {
            case DetectiveBoardSnapshot snapshot:
                StopInitialSync();
                _window.UpdateBoard(snapshot);
                break;
            case DetectiveEvidenceDetail detail:
                _window.ShowDetail(detail);
                break;
            case DetectivePhotoPreview preview:
                _window.SetPreview(preview);
                break;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            StopInitialSync();
            if (_window is { } window)
            {
                window.OnClose -= StopInitialSync;
                window.Command -= SendMessage;
                window.ClearTextures();
                _window = null;
            }
        }
        base.Dispose(disposing);
    }
}
