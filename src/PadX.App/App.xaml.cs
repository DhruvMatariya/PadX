using System.Diagnostics;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using PadX.App.Services;
using PadX.App.Navigation;
using PadX.App.ViewModels;
using PadX.App.Views;
using PadX.Core;
using PadX.Core.Configuration;

namespace PadX.App;

public partial class App : Application
{
    private readonly CancellationTokenSource lifetime = new();
    private ServiceProvider? services;
    private PadXEngine? engine;
    private Task configurationLoad = Task.CompletedTask;
    private bool stopping;
    private DesktopSession? session;
    private DesktopInstance? instance;
    private WindowState previousState = WindowState.Normal;
    private Task disposal = Task.CompletedTask;
    internal WindowsHistoryCleanup? HistoryCleanup { get; private set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        try
        {
            instance = new DesktopInstance();
            if (!instance.Enter())
            {
                Shutdown();
                return;
            }
            services = DesktopServices.Build(Dispatcher);
            engine = services.GetRequiredService<PadXEngine>();
            var dashboard = services.GetRequiredService<DashboardViewModel>();
            MainWindow = services.GetRequiredService<MainWindow>();
            MainWindow.Closed += OnMainWindowClosed;
            configurationLoad = dashboard.InitializeAsync(lifetime.Token);
            await configurationLoad;
            if (stopping)
                return;
            var manager = services.GetRequiredService<IPadXConfigurationManager>();
            var preferences = manager.GetCurrent().Global;
            var settings = services.GetRequiredService<SettingsViewModel>();
            var monitor = services.GetRequiredService<TouchMonitor>();
            monitor.Hidden = true;
            MainWindow.IsVisibleChanged += (_, _) => monitor.Hidden = !MainWindow.IsVisible;
            HistoryCleanup = new WindowsHistoryCleanup();
            var reader = services.GetRequiredService<IReaderProcessManager>();
            var tray = new TrayLevelControls(MainWindow, manager);
            session = new DesktopSession(tray, settings, services.GetRequiredService<ReaderControlsViewModel>(),
                reader, manager, Restore, () => Dispatcher.InvokeAsync(() =>
                {
                    if (!stopping) MainWindow.Hide();
                }), () => _ = CloseAsync(0));
            MainWindow.Closing += (_, args) =>
            {
                if (!stopping && session.HideOnClose()) args.Cancel = true;
            };
            MainWindow.StateChanged += (_, _) =>
            {
                if (stopping) return;
                if (MainWindow.WindowState == WindowState.Minimized)
                    MainWindow.Hide();
                else
                    previousState = MainWindow.WindowState;
            };
            bool signIn = e.Args.Contains("--startup", StringComparer.OrdinalIgnoreCase);
            if (!signIn && MainWindow is Views.MainWindow { TourPending: true })
                Restore(false);
            else
                session.ShowInitial(signIn);
            instance.Listen(services.GetRequiredService<IUiDispatcher>(), () => Restore(false),
                () =>
                {
                    if (!stopping && MessageBox.Show("Exit PadX for installation or removal? Save your edits before continuing.",
                        "PadX maintenance", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
                        == MessageBoxResult.Yes)
                        _ = CloseAsync(0);
                });
            await settings.CheckStartupAsync(false);
            if (stopping) return;
            if (settings.StartupMismatch) tray.Report(settings.StartupMessage);
            if (dashboard.Configuration.HasError)
                tray.Report("Configuration unavailable. Open Dashboard before starting Reader.");
            else if (!preferences.DisableReaderAutoStart)
                await reader.StartAsync(lifetime.Token);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            Trace.TraceError(error.ToString());
            if (!stopping)
            {
                ConfigurationDialog.ShowError("PadX could not start", error.Message);
                await CloseAsync(1);
            }
        }
    }

    private void Restore(bool openSettings)
    {
        if (stopping || services == null) return;
        if (openSettings)
        {
            var shell = services.GetRequiredService<ShellNavigation>();
            shell.Selected = shell.Destinations.Single(item => item.Page is SettingsViewModel);
        }
        if (MainWindow.WindowState == WindowState.Minimized)
            MainWindow.WindowState = previousState;
        if (!MainWindow.IsVisible) MainWindow.Show();
        MainWindow.Activate();
    }

    private async void OnMainWindowClosed(object? sender, EventArgs e) => await CloseAsync(0);

    private async Task CloseAsync(int exitCode)
    {
        if (stopping)
            return;
        stopping = true;
        lifetime.Cancel();
        HistoryCleanup?.Dispose();
        HistoryCleanup = null;
        session?.Dispose();
        if (MainWindow is { IsVisible: true }) MainWindow.Hide();
        try
        {
            await configurationLoad;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            Trace.TraceError(error.ToString());
            exitCode = 1;
        }

        try
        {
            if (services != null)
                await services.GetRequiredService<SettingsViewModel>().FlushAsync();
        }
        catch (Exception error)
        {
            Trace.TraceError(error.ToString());
            exitCode = 1;
        }

        try
        {
            disposal = DisposeServicesAsync().AsTask();
            await disposal;
        }
        catch (Exception error)
        {
            Trace.TraceError(error.ToString());
            exitCode = 1;
        }
        finally
        {
            Shutdown(exitCode);
        }
    }

    private async ValueTask DisposeServicesAsync()
    {
        var provider = services;
        services = null;
        try
        {
            if (provider is not null)
                await provider.GetRequiredService<ConfigurationApplication>().StopAsync().ConfigureAwait(false);
            engine?.Shutdown();
        }
        finally
        {
            if (provider is not null)
                await provider.DisposeAsync().ConfigureAwait(false);
        }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        if (e.Cancel) return;
        stopping = true;
        lifetime.Cancel();
        session?.Dispose();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        stopping = true;
        HistoryCleanup?.Dispose();
        HistoryCleanup = null;
        session?.Dispose();
        lifetime.Cancel();
        // Logoff can bypass CloseAsync. Bound the wait even if a child or disk is stalled.
        try
        {
            if (services != null)
                disposal = DisposeServicesAsync().AsTask();
            disposal.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
        }
        catch (Exception error) { Trace.TraceError(error.ToString()); }
        instance?.Dispose();
        lifetime.Dispose();
        base.OnExit(e);
    }
}
