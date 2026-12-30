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
        ApplicationProfilesViewModel profiles, SettingsViewModel settings, TestTouchpadViewModel? test = null)
    {
        Test = test;
        Reader = dashboard.Reader;
        List<NavigationItem> pages =
        [
            new("Dashboard", "\uE80F", dashboard),
            new("Zone Editor", "\uE740", zones),
            new("Gestures & Actions", "\uE815", gestures),
            new("Application Profiles", "\uE716", profiles),
            new("Settings", "\uE713", settings)
        ];
        if (test != null)
            pages.Add(new("Test Touchpad", "\uE9A1", test));
        Destinations = pages.AsReadOnly();
        selected = Destinations[0];
        OpenTestCommand = new RelayCommand(() => Selected = pages.Last(), () => test != null);
        OpenProfilesCommand = new RelayCommand(() => Selected = pages[3]);
        OpenGesturesCommand = new RelayCommand(() => Selected = pages[2]);
        OpenZoneEditorCommand = new RelayCommand(() => Selected = Destinations[1]);
    }

    public IReadOnlyList<NavigationItem> Destinations { get; }
    public ReaderControlsViewModel? Reader { get; }
    public TestTouchpadViewModel? Test { get; }
    public IRelayCommand OpenGesturesCommand { get; }
    public IRelayCommand OpenTestCommand { get; }
    public IRelayCommand OpenProfilesCommand { get; }
    public IRelayCommand OpenZoneEditorCommand { get; }

    public NavigationItem Selected
    {
        get => selected;
        set
        {
            if (!Destinations.Contains(value) || value == selected)
                return;

            if (selected.Page == Test && Test != null)
                Test.ConfigurationTest = false;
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
                    if (selected.Page is ZoneEditorViewModel source &&
                        source.Profiles.SelectedId == editor.Profiles.SelectedId &&
                        source.SelectedZone?.Geometry.Id is { } zoneId &&
                        editor.Preview.Zones.FirstOrDefault(zone => zone.Geometry.Id == zoneId) is { } target)
                        editor.Preview.SelectedZone = target;
                    break;
                case ApplicationProfilesViewModel editor:
                    editor.FollowProfile(lastEditedProfile);
                    break;
            }
            SetProperty(ref selected, value);
        }
    }
}
