using CommunityToolkit.Mvvm.ComponentModel;
using PadX.Core;

namespace PadX.App;

internal sealed class MainWindowViewModel(IPadXEngine engine) : ObservableObject
{
    public string? DefaultProfileName { get; } =
        engine.GetConfig().Profiles.FirstOrDefault(profile => profile.Process is null)?.Name;
}
