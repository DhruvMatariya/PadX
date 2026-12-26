using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PadX.App.Services;

namespace PadX.App.ViewModels;

internal sealed partial class ReaderControlsViewModel : ObservableObject, IDisposable
{
    private readonly IReaderProcessManager manager;
    private readonly IUiDispatcher dispatcher;
    private readonly ReaderDiagnosticBuffer diagnostics;
    private bool disposed;
    private int savedRevision;
    [ObservableProperty] private ReaderStatus status;
    [ObservableProperty] private string diagnosticText = "";
    [ObservableProperty] private bool needsRestart;

    public ReaderControlsViewModel(IReaderProcessManager manager, IUiDispatcher dispatcher, ReaderDiagnosticBuffer diagnostics)
    {
        this.manager = manager;
        this.dispatcher = dispatcher;
        this.diagnostics = diagnostics;
        status = manager.Status;
        manager.StatusChanged += OnStatus;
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

    public void MarkConfigurationSaved()
    {
        savedRevision++;
        NeedsRestart = true;
    }

    private async Task LoadSavedAsync(Func<CancellationToken, Task> load)
    {
        var revision = savedRevision;
        await load(CancellationToken.None);
        if (!disposed && revision == savedRevision && manager.Status.State == ReaderState.Running)
            NeedsRestart = false;
    }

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
        StartCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        RestartCommand.NotifyCanExecuteChanged();
    });

    public void Dispose()
    {
        disposed = true;
        manager.StatusChanged -= OnStatus;
    }
}
