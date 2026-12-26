using Content.OpenSpace.Shared.Radio;
using JetBrains.Annotations;
using Robust.Shared.Timing;
using CancellationTokenSource = System.Threading.CancellationTokenSource;

namespace Content.OpenSpace.Client.Radio;

/// <summary>
/// Receives device snapshots addressed to the viewer, not replicated BUI state.
/// </summary>
[UsedImplicitly]
public sealed class HandheldFrequencyRadioBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private const int MaxInitialSyncAttempts = 20;
    private const int InitialSyncIntervalMs = 500;
    private HandheldFrequencyRadioWindow? _window;
    private HandheldRadioUiState? _snapshot;
    private CancellationTokenSource? _initialSync;
    private int _attempts;

    protected override void Open()
    {
        if (IsOpened)
            return;

        base.Open();
        _window = this.CreateWindow<HandheldFrequencyRadioWindow>();
        _window.SetSecuritySkin(EntMan.TryGetComponent<MetaDataComponent>(Owner, out var metadata)
            && metadata.EntityPrototype?.ID == "RadioHandheldSecurity");
        _window.PowerRequested += (powered, id) => SendMessage(new HandheldRadioSetPowerMessage(powered, id));
        _window.TuneRequested += (frequency, id) => SendMessage(new HandheldRadioTuneMessage(frequency, id));
        _window.StateRequested += () => SendMessage(new HandheldRadioRequestStateMessage());
        _window.FitToViewport();
        _window.OnClose += StopInitialSync;
        if (_snapshot != null)
        {
            _window.DisplayState(_snapshot);
            return;
        }

        // Predicted opening can beat the server's BUI subscription. Retry on the main
        // game thread until the first private snapshot, with a finite lifetime.
        _attempts = 0;
        _initialSync = new CancellationTokenSource();
        Timer.SpawnRepeating(InitialSyncIntervalMs, RequestInitialState, _initialSync.Token);
    }

    private void RequestInitialState()
    {
        if (!IsOpened || _window == null || _snapshot != null)
        {
            StopInitialSync();
            return;
        }

        if (_attempts >= MaxInitialSyncAttempts)
        {
            _window.ShowInitialTimeout();
            StopInitialSync();
            return;
        }

        _attempts++;
        SendMessage(new HandheldRadioRequestStateMessage());
    }

    private void StopInitialSync()
    {
        _initialSync?.Cancel();
        _initialSync?.Dispose();
        _initialSync = null;
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        base.ReceiveMessage(message);
        switch (message)
        {
            case HandheldRadioSnapshotMessage update:
                StopInitialSync();
                _snapshot = update.State;
                _window?.DisplayState(update.State);
                break;
            case HandheldRadioMutationResultMessage result:
                if (_window?.AcceptMutationResult(result) == true)
                    _snapshot = result.State;
                break;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            StopInitialSync();
            if (_window is { } window)
                window.OnClose -= StopInitialSync;
            _snapshot = null;
            _window = null;
        }

        base.Dispose(disposing);
    }
}
