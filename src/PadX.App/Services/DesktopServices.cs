using System.Diagnostics;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using PadX.Actions;
using PadX.App.Navigation;
using PadX.App.ViewModels;
using PadX.App.Views;
using PadX.Core;
using PadX.Core.Configuration;

namespace PadX.App.Services;

internal static class DesktopServices
{
    internal static string LocalPreference(string name)
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(root))
            throw new InvalidOperationException("Check access to your Windows Local AppData folder.");
        return Path.Combine(root, "PadX", name);
    }

    public static ServiceProvider Build(Dispatcher dispatcher)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IUiDispatcher>(new WpfUiDispatcher(dispatcher));
        services.AddSingleton<IConfigurationStorage>(_ => FileConfigurationStorage.ForCurrentUser());
        services.AddSingleton(provider => new ConfigurationService(
            provider.GetRequiredService<IConfigurationStorage>(), createOnMissing: true));
        services.AddSingleton(_ => WindowsLevelControls.CreateRegistry(message => Trace.TraceInformation(message)));
        services.AddSingleton(provider => new SlideActionRunner(provider.GetRequiredService<LevelActionRegistry>(),
            error => Trace.TraceError(error.ToString())));
        services.AddSingleton(provider => new PadXEngine(PadXConfiguration.CreateDefault(),
            provider.GetRequiredService<SlideActionRunner>()));
        services.AddSingleton<IPadXEngine>(provider => provider.GetRequiredService<PadXEngine>());
        services.AddSingleton<IPadXConfigurationManager, PadXConfigurationManager>();
        services.AddSingleton(new SetupState(LocalPreference("setup-complete")));
        services.AddSingleton<TouchMonitor>();
        services.AddSingleton<TestTouchpadViewModel>();
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<ReaderDiagnosticBuffer>();
        services.AddSingleton<IReaderProcessManager>(provider => new ReaderProcessManager(
            () => ReaderProcessManager.Locate(AppContext.BaseDirectory, File.Exists),
            (path, paused) => new ReaderChildProcess(path, provider.GetRequiredService<ReaderDiagnosticBuffer>(),
                provider.GetRequiredService<TouchMonitor>(), paused),
            TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(5),
            () => !provider.GetRequiredService<IPadXConfigurationManager>().GetCurrent().Global.DisableReaderRecovery,
            provider.GetRequiredService<ReaderDiagnosticBuffer>()));
        services.AddSingleton<ReaderControlsViewModel>();
        services.AddSingleton<ConfigurationApplication>();
        services.AddSingleton<IZoneEditorConfirmation, WpfZoneEditorConfirmation>();
        services.AddSingleton<ZoneEditorViewModel>();
        services.AddSingleton<GesturesViewModel>();
        services.AddSingleton<IApplicationDiscovery, WindowsApplicationDiscovery>();
        services.AddSingleton<ApplicationProfilesViewModel>();
        services.AddSingleton(provider => new PresetStore(Path.Combine(
            Path.GetDirectoryName(provider.GetRequiredService<IConfigurationStorage>().PrimaryPath)!, "Presets"),
            provider.GetRequiredService<IPadXConfigurationManager>()));
        services.AddSingleton(new StartupRegistration(new WindowsStartupEntry(), Environment.ProcessPath, File.Exists));
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<ShellNavigation>();
        services.AddSingleton(provider => new MainWindow { DataContext = provider.GetRequiredService<ShellNavigation>() });
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }
}
