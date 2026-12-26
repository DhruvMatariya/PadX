using CommunityToolkit.Mvvm.ComponentModel;
using PadX.App.Services;
using PadX.Core.Configuration;

namespace PadX.App.ViewModels;

internal sealed record ProfileOption(string Id, string Label)
{
    public static ProfileOption From(ProfileConfiguration profile, bool fallback) =>
        new(profile.Id, fallback ? $"{profile.DisplayName} (default fallback)"
            : profile.Enabled ? profile.DisplayName : $"{profile.DisplayName} (disabled)");
}

/// <summary>Keeps an editor's profile identity separate from the draft and its zone selection.</summary>
internal sealed class ProfilePicker(IUiDispatcher dispatcher, Func<string, bool> switchProfile) : ObservableObject
{
    public IReadOnlyList<ProfileOption> Options { get; private set; } = [];
    private string? currentId;
    private bool loading;

    public string? SelectedId
    {
        get => currentId;
        set
        {
            if (!loading && value is not null && value != currentId && Options.Any(option => option.Id == value) &&
                !switchProfile(value))
                dispatcher.Post(() => OnPropertyChanged(nameof(SelectedId)));
        }
    }

    public void Load(PadXConfiguration snapshot, string id)
    {
        loading = true;
        currentId = Find(snapshot, id)?.Id;
        var options = new[] { ProfileOption.From(snapshot.DefaultProfile, true) }
            .Concat(snapshot.ApplicationProfiles.Select(profile => ProfileOption.From(profile, false))).ToArray();
        if (!Options.SequenceEqual(options))
        {
            Options = options;
            OnPropertyChanged(nameof(Options));
        }
        OnPropertyChanged(nameof(SelectedId));
        loading = false;
    }

    public static ProfileConfiguration? Find(PadXConfiguration snapshot, string? id) =>
        snapshot.DefaultProfile.Id == id ? snapshot.DefaultProfile
            : snapshot.ApplicationProfiles.FirstOrDefault(profile => profile.Id == id);

    public static PadXConfiguration Replace(PadXConfiguration snapshot, ProfileConfiguration profile) =>
        snapshot.DefaultProfile.Id == profile.Id ? snapshot with { DefaultProfile = profile } :
            snapshot with
            {
                ApplicationProfiles = snapshot.ApplicationProfiles
                    .Select(item => item.Id == profile.Id ? profile : item).ToArray()
            };

    public static string Path(PadXConfiguration snapshot, string? id)
    {
        for (var index = 0; index < snapshot.ApplicationProfiles.Count; index++)
            if (snapshot.ApplicationProfiles[index].Id == id)
                return $"$.applicationProfiles[{index}]";
        return "$.defaultProfile";
    }
}
