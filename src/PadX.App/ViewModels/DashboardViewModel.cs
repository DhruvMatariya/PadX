using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using PadX.App.Services;
using PadX.Core.Configuration;

namespace PadX.App.ViewModels;

internal sealed record ConfigurationSummary(string DefaultProfile, int ApplicationProfiles, int DefaultZones)
{
    public static ConfigurationSummary From(PadXConfiguration configuration) =>
        new(configuration.DefaultProfile.DisplayName, configuration.ApplicationProfiles.Count,
            configuration.DefaultProfile.Zones.Count);
}

internal sealed record DashboardConfiguration(string Status, string Detail, bool HasError,
    ConfigurationSummary? Summary = null);

internal sealed partial class DashboardViewModel : ObservableObject, IDisposable
{
    private readonly IPadXConfigurationManager manager;
    private readonly IUiDispatcher dispatcher;
    private bool disposed;

    [ObservableProperty]
    private DashboardConfiguration configuration = new("Loading", "Reading the local configuration store.", false);

    public DashboardViewModel(IPadXConfigurationManager manager, IUiDispatcher dispatcher)
    {
        this.manager = manager;
        this.dispatcher = dispatcher;
        manager.ConfigurationChanged += OnConfigurationChanged;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        ConfigurationResult result;
        try
        {
            result = await Task.Run(() => manager.ReloadAsync(cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Trace.TraceError(error.ToString());
            result = new(ConfigurationStatus.IoFailure, null, [new("", "$", error.Message)]);
        }

        await dispatcher.InvokeAsync(() =>
        {
            if (disposed)
                return;

            var diagnostic = result.Diagnostics.FirstOrDefault()?.Message ?? "The configuration store could not be read.";
            var summary = ConfigurationSummary.From(manager.GetCurrent());
            Configuration = result.Status switch
            {
                ConfigurationStatus.Success => new("Loaded", "Using configuration from the local store.", false, summary),
                ConfigurationStatus.Recovered => new("Recovered from backup", "PadX restored a validated backup.", false, summary),
                ConfigurationStatus.NotFound => new("Built-in defaults", "No saved configuration was found.", false, summary),
                ConfigurationStatus.Conflict => new("Current configuration retained", diagnostic, true, summary),
                _ => new("Could not load configuration", diagnostic, true, summary)
            };
        }, cancellationToken).ConfigureAwait(false);
    }

    private void OnConfigurationChanged(object? sender, PadXConfiguration updated) =>
        dispatcher.Post(() =>
        {
            // A callback can be queued before disposal or arrive out of order.
            if (!disposed)
                Configuration = Configuration with { Summary = ConfigurationSummary.From(manager.GetCurrent()) };
        });

    public void Dispose()
    {
        disposed = true;
        manager.ConfigurationChanged -= OnConfigurationChanged;
    }
}
