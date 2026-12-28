using System.Diagnostics;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using PadX.App.Services;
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
    private TrayLevelControls? trayControls;
    internal WindowsHistoryCleanup? HistoryCleanup { get; private set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        try
        {
            services = DesktopServices.Build(Dispatcher);
            engine = services.GetRequiredService<PadXEngine>();
            var dashboard = services.GetRequiredService<DashboardViewModel>();
            MainWindow = services.GetRequiredService<MainWindow>();
            MainWindow.Closed += OnMainWindowClosed;
            configurationLoad = dashboard.InitializeAsync(lifetime.Token);
            await configurationLoad;
            if (stopping)
                return;
            var preferences = services.GetRequiredService<IPadXConfigurationManager>().GetCurrent().Global;
            if (preferences.StartMinimized)
                MainWindow.WindowState = WindowState.Minimized;
            MainWindow.Show();
            HistoryCleanup = new WindowsHistoryCleanup();
            trayControls = new TrayLevelControls(MainWindow, services.GetRequiredService<IPadXConfigurationManager>());
            var reader = services.GetRequiredService<IReaderProcessManager>();
            if (!preferences.DisableReaderAutoStart)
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

    private async void OnMainWindowClosed(object? sender, EventArgs e) => await CloseAsync(0);

    private async Task CloseAsync(int exitCode)
    {
        if (stopping)
            return;
        stopping = true;
        lifetime.Cancel();
        HistoryCleanup?.Dispose();
        HistoryCleanup = null;
        trayControls?.Dispose();
        trayControls = null;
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
            await DisposeServicesAsync();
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

    protected override void OnExit(ExitEventArgs e)
    {
        HistoryCleanup?.Dispose();
        HistoryCleanup = null;
        trayControls?.Dispose();
        lifetime.Cancel();
        if (services is not null)
        {
            // System shutdown can bypass the window-close path. Disposal does not wait on the Dispatcher.
            try { DisposeServicesAsync().AsTask().GetAwaiter().GetResult(); }
            catch (Exception error) { Trace.TraceError(error.ToString()); }
        }
        lifetime.Dispose();
        base.OnExit(e);
    }
}
