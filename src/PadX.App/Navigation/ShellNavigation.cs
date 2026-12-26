using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PadX.App.ViewModels;

namespace PadX.App.Navigation;

internal sealed class NavigationItem(string label, string icon, object page)
{
    public string Label { get; } = label;
    public string Icon { get; } = icon;
    public object Page { get; } = page;
}

internal sealed class ShellNavigation : ObservableObject
{
    private NavigationItem selected;
    private string? lastEditedProfile;

    public ShellNavigation(DashboardViewModel dashboard, ZoneEditorViewModel zones, GesturesViewModel gestures,
        ApplicationProfilesViewModel profiles, SettingsViewModel settings)
    {
        Destinations = Array.AsReadOnly<NavigationItem>(
        [
            new("Dashboard", "\uE80F", dashboard),
            new("Zone Editor", "\uE740", zones),
            new("Gestures & Actions", "\uE7BA", gestures),
            new("Application Profiles", "\uE716", profiles),
            new("Settings", "\uE713", settings)
        ]);
        selected = Destinations[0];
        OpenZoneEditorCommand = new RelayCommand(() => Selected = Destinations[1]);
    }

    public IReadOnlyList<NavigationItem> Destinations { get; }
    public IRelayCommand OpenZoneEditorCommand { get; }

    public NavigationItem Selected
    {
        get => selected;
        set
        {
            if (!Destinations.Contains(value) || value == selected)
                return;

            lastEditedProfile = selected.Page switch
            {
                ZoneEditorViewModel editor => editor.Profiles.SelectedId,
                GesturesViewModel editor => editor.Profiles.SelectedId,
                ApplicationProfilesViewModel editor => editor.SelectedId,
                _ => lastEditedProfile
            };
            switch (value.Page)
            {
                case ZoneEditorViewModel editor:
                    editor.FollowProfile(lastEditedProfile);
                    break;
                case GesturesViewModel editor:
                    editor.FollowProfile(lastEditedProfile);
                    break;
                case ApplicationProfilesViewModel editor:
                    editor.FollowProfile(lastEditedProfile);
                    break;
            }
            SetProperty(ref selected, value);
        }
    }
}
