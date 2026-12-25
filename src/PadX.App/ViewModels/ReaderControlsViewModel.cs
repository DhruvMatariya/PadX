using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PadX.App.Services;

namespace PadX.App.ViewModels;

internal sealed partial class ReaderControlsViewModel : ObservableObject, IDisposable
{
    private readonly IReaderProcessManager manager;
    private readonly IUiDispatcher dispatcher;
    private bool disposed;
    [ObservableProperty] private ReaderStatus status;

    public ReaderControlsViewModel(IReaderProcessManager manager, IUiDispatcher dispatcher)
    {
        this.manager = manager;
        this.dispatcher = dispatcher;
        status = manager.Status;
        manager.StatusChanged += OnStatus;
    }

    private bool CanStart() => Status.State is ReaderState.Stopped or ReaderState.Failed;
    private bool CanStop() => Status.State is ReaderState.Running or ReaderState.Failed;
    private bool CanRestart() => Status.State is ReaderState.Running or ReaderState.Failed or ReaderState.Stopped;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private Task StartAsync() => manager.StartAsync();

    [RelayCommand(CanExecute = nameof(CanStop))]
    private Task StopAsync() => manager.StopAsync();

    [RelayCommand(CanExecute = nameof(CanRestart))]
    private Task RestartAsync() => manager.RestartAsync();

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
