using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PadX.App.Services;
using PadX.Core.Configuration;

namespace PadX.App.ViewModels;

internal sealed partial class ReaderControlsViewModel : ObservableObject, IDisposable
{
    private readonly IReaderProcessManager manager;
    private readonly IUiDispatcher dispatcher;
    private readonly ReaderDiagnosticBuffer diagnostics;
    private readonly ConfigurationApplication? application;
    private bool disposed;
    private int savedRevision;
    private string? expectedRevision;
    [ObservableProperty] private ReaderStatus status;
    [ObservableProperty] private string diagnosticText = "";
    [ObservableProperty] private bool needsRestart;
    [ObservableProperty] private string? syncMessage;
    [ObservableProperty] private string? lastAcknowledgedRevision;

    public ReaderControlsViewModel(IReaderProcessManager manager, IUiDispatcher dispatcher, ReaderDiagnosticBuffer diagnostics,
        ConfigurationApplication? application = null)
    {
        this.manager = manager;
        this.dispatcher = dispatcher;
        this.diagnostics = diagnostics;
        this.application = application;
        status = manager.Status;
        lastAcknowledgedRevision = status.LoadedRevision;
        manager.StatusChanged += OnStatus;
        if (application is not null)
            application.SavedChanged += OnSaved;
    }

    public string SyncStatus => application?.SavedRevision is not { } revision
        ? Status.LoadedRevision is null ? "No Reader revision acknowledged." : "Reader acknowledged its startup configuration."
        : Status.State != ReaderState.Running ? "Saved. Reader will load it when started."
        : Status.LoadedRevision == revision ? "Reader is synchronized." : "Saved. Reader has not acknowledged this revision.";

    private void OnSaved() => dispatcher.Post(() =>
    {
        if (!disposed)
        {
            SyncMessage = null;
            RefreshSyncStatus();
        }
    });

    private bool CanRetrySync() => application?.SavedRevision is { } revision &&
        Status.State == ReaderState.Running && Status.LoadedRevision != revision;

    [RelayCommand(CanExecute = nameof(CanRetrySync))]
    private async Task RetrySyncAsync(CancellationToken cancellationToken)
    {
        if (!CanRetrySync() || application is null)
            return;
        try
        {
            var result = await application.RetryAsync(cancellationToken);
            if (!disposed)
                SyncMessage = result.Detail;
        }
        catch (OperationCanceledException) { }
    }

    private void RefreshSyncStatus()
    {
        OnPropertyChanged(nameof(SyncStatus));
        RetrySyncCommand.NotifyCanExecuteChanged();
    }

    private bool CanStart() => Status.State is ReaderState.Stopped or ReaderState.Failed;
    private bool CanStop() => Status.State is ReaderState.Running or ReaderState.Failed;
    private bool CanRestart() => Status.State is ReaderState.Running or ReaderState.Failed or ReaderState.Stopped;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private Task StartAsync() => LoadSavedAsync(manager.StartAsync);

    [RelayCommand(CanExecute = nameof(CanStop))]
    private Task StopAsync() => manager.StopAsync();

    [RelayCommand(CanExecute = nameof(CanRestart))]
    private Task RestartAsync() => LoadSavedAsync(manager.RestartAsync);

    public void MarkConfigurationSaved(PadXConfiguration? snapshot = null)
    {
        savedRevision++;
        expectedRevision = snapshot is null ? null : ConfigurationRevision.Compute(snapshot);
        NeedsRestart = expectedRevision is null || !MatchesSaved(manager.Status);
    }

    private async Task LoadSavedAsync(Func<CancellationToken, Task> load)
    {
        var revision = savedRevision;
        await load(CancellationToken.None);
        if (!disposed && revision == savedRevision && manager.Status.State == ReaderState.Running)
            NeedsRestart = expectedRevision is not null && !MatchesSaved(manager.Status);
    }

    private bool MatchesSaved(ReaderStatus current) => current.State == ReaderState.Running &&
        string.Equals(expectedRevision, current.LoadedRevision, StringComparison.Ordinal);

    [RelayCommand]
    private void RefreshDiagnostics()
    {
        var recent = diagnostics.Snapshot();
        DiagnosticText = recent.Length > 0 ? recent : "No output from the desktop-owned Reader yet.";
    }

    private void OnStatus(object? sender, ReaderStatus ignored) => dispatcher.Post(() =>
    {
        if (disposed)
            return;
        Status = manager.Status;
        if (Status.LoadedRevision is { } revision)
            LastAcknowledgedRevision = revision;
        if (expectedRevision is not null && Status.State == ReaderState.Running)
            NeedsRestart = !MatchesSaved(Status);
        StartCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        RestartCommand.NotifyCanExecuteChanged();
        RefreshSyncStatus();
    });

    public void Dispose()
    {
        disposed = true;
        manager.StatusChanged -= OnStatus;
        if (application is not null)
            application.SavedChanged -= OnSaved;
        RetrySyncCommand.Cancel();
    }
}
