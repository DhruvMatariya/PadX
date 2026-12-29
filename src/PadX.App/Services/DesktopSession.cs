using System.ComponentModel;
using PadX.App.ViewModels;
using PadX.Core.Configuration;

namespace PadX.App.Services;

internal enum TrayAction { Open, Pause, Practice, Restart, Settings, Exit }

internal interface IDesktopTray : IDisposable
{
    event Action<TrayAction>? Requested;
    void Update(ReaderStatus status, bool busy);
    void Report(string message);
}

internal sealed class DesktopSession : IDisposable
{
    private readonly IDesktopTray tray;
    private readonly SettingsViewModel settings;
    private readonly ReaderControlsViewModel controls;
    private readonly IReaderProcessManager reader;
    private readonly IPadXConfigurationManager configuration;
    private readonly Action<bool> restore;
    private readonly Action hide;
    private readonly Action exit;
    private bool busy, stopped;

    public DesktopSession(IDesktopTray tray, SettingsViewModel settings, ReaderControlsViewModel controls,
        IReaderProcessManager reader, IPadXConfigurationManager configuration,
        Action<bool> restore, Action hide, Action exit)
    {
        this.tray = tray;
        this.settings = settings;
        this.controls = controls;
        this.reader = reader;
        this.configuration = configuration;
        this.restore = restore;
        this.hide = hide;
        this.exit = exit;
        tray.Requested += Requested;
        controls.PropertyChanged += Changed;
        Update();
    }

    public void ShowInitial(bool signIn)
    {
        if (!signIn && !configuration.GetCurrent().Global.StartMinimized)
            restore(false);
    }

    public bool HideOnClose()
    {
        if (stopped || configuration.GetCurrent().Global.ExitOnClose)
            return false;
        hide();
        return true;
    }

    private void Changed(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(controls.Status))
            Update();
    }

    private void Update()
    {
        if (!stopped) tray.Update(controls.Status, busy);
    }

    private async void Requested(TrayAction action) => await ExecuteAsync(action);

    internal async Task ExecuteAsync(TrayAction action)
    {
        if (stopped) return;
        try
        {
            if (action is TrayAction.Open or TrayAction.Settings)
            {
                restore(action == TrayAction.Settings);
                return;
            }
            if (action == TrayAction.Exit)
            {
                Dispose();
                exit();
                return;
            }
            if (busy) return;
            busy = true;
            try
            {
                Update();
                if (action == TrayAction.Restart)
                    await controls.RestartCommand.ExecuteAsync(null);
                else if (reader.Status.State == ReaderState.Running)
                {
                    if (action == TrayAction.Pause)
                    {
                        var target = !reader.Status.ManuallyPaused;
                        await reader.SetPausedAsync(target);
                        if (!stopped && reader.Status.ManuallyPaused != target)
                            tray.Report(reader.Status.Detail);
                    }
                    else if (action == TrayAction.Practice)
                    {
                        var target = !reader.Status.PracticeMode;
                        settings.Practice = target;
                        await settings.FlushAsync();
                        if (!stopped && (configuration.GetCurrent().Global.StartInPracticeMode != target ||
                            reader.Status.PracticeMode != target))
                            tray.Report(settings.Message ?? "Practice change unconfirmed. Check Settings and restart Reader.");
                    }
                }
            }
            finally
            {
                busy = false;
                Update();
            }
        }
        catch (Exception error)
        {
            if (!stopped) tray.Report(error.Message);
        }
    }

    public void Dispose()
    {
        if (stopped) return;
        stopped = true;
        reader.BeginShutdown();
        controls.PropertyChanged -= Changed;
        tray.Requested -= Requested;
        tray.Dispose();
    }
}
