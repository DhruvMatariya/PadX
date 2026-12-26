using CommunityToolkit.Mvvm.ComponentModel;
using PadX.Core;
using PadX.Core.Configuration;

namespace PadX.App.ViewModels;

internal sealed record ZoneBindingPresentation(string Gesture, string Action, bool Enabled)
{
    public string Status => Enabled ? "Enabled" : "Disabled";

    public static ZoneBindingPresentation From(GestureBinding binding)
    {
        var gesture = binding.Gesture == GestureKind.DoubleTap ? "Double tap" : binding.Gesture.ToString();
        if (binding.Direction != GestureDirection.None)
            gesture = $"{gesture} ({binding.Direction.ToString().ToLowerInvariant()})";

        var action = binding.Action.Type switch
        {
            DefaultSlideConfiguration.Brightness => "Brightness",
            DefaultSlideConfiguration.Volume => "Volume",
            var configuredId => configuredId
        };
        return new(gesture, action, binding.Enabled);
    }
}

internal sealed record ZonePresentation(string Name, Zone Geometry, bool Enabled,
    IReadOnlyList<ZoneBindingPresentation> Bindings)
{
    public string Status => Enabled ? "Enabled" : "Disabled";
    public bool HasBindings => Bindings.Count > 0;
    public string ToolTip => $"{Name} · {Status}";

    public static ZonePresentation From(ZoneConfiguration zone) =>
        new(zone.DisplayName, zone.Geometry, zone.Enabled,
            Array.AsReadOnly(zone.Bindings.Select(ZoneBindingPresentation.From).ToArray()));
}

internal sealed class TouchpadPreviewViewModel : ObservableObject
{
    private string? profileId;
    private IReadOnlyList<ZonePresentation> zones = [];
    private ZonePresentation? selectedZone;
    private string? profileName;

    public IReadOnlyList<ZonePresentation> Zones => zones;
    public bool HasZones => zones.Count > 0;
    public bool HasSnapshot { get; private set; }
    public string? ProfileName => profileName;
    public string ProfileLabel => ProfileName is null ? "Default profile" : $"Default profile · {ProfileName}";
    public string EmptyMessage => ProfileName is null
        ? "No default profile is available. Zones can be configured in Zone Editor."
        : "This profile has no zones. Zones can be configured in Zone Editor.";

    public ZonePresentation? SelectedZone
    {
        get => selectedZone;
        set
        {
            if (value is null || zones.Any(zone => ReferenceEquals(zone, value)))
                SetProperty(ref selectedZone, value);
        }
    }

    public void ShowProfile(ProfileConfiguration? profile, bool includeDisabled = false)
    {
        var usable = includeDisabled || profile is { Enabled: true } ? profile : null;
        var previousZoneId = usable is not null &&
            string.Equals(profileId, usable.Id, StringComparison.OrdinalIgnoreCase)
            ? selectedZone?.Geometry.Id : null;

        profileId = usable?.Id;
        profileName = usable?.DisplayName;
        zones = usable is null ? [] : Array.AsReadOnly(usable.Zones.Select(ZonePresentation.From).ToArray());
        HasSnapshot = true;
        OnPropertyChanged(nameof(ProfileName));
        OnPropertyChanged(nameof(ProfileLabel));
        OnPropertyChanged(nameof(Zones));
        OnPropertyChanged(nameof(HasZones));
        OnPropertyChanged(nameof(HasSnapshot));
        OnPropertyChanged(nameof(EmptyMessage));
        SelectedZone = zones.FirstOrDefault(zone =>
            string.Equals(zone.Geometry.Id, previousZoneId, StringComparison.OrdinalIgnoreCase));
    }
}
