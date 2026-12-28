using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PadX.App.Services;
using PadX.Core.Configuration;

namespace PadX.App.ViewModels;

internal sealed record AssignedApplication(ApplicationMatchRule Rule, string Name, object? Icon);

internal sealed class ProfileListItem(ProfileConfiguration profile, bool fallback = false) : ObservableObject
{
    public ProfileConfiguration Profile { get; private set; } = profile;
    public bool IsFallback { get; } = fallback;
    public string Label => ProfileOption.From(Profile, IsFallback).Label;
    public string PendingRule { get; set; } = "";

    public void Update(ProfileConfiguration replacement)
    {
        Profile = replacement;
        OnPropertyChanged(nameof(Label));
    }
}

internal sealed partial class ApplicationProfilesViewModel : ObservableObject, IDisposable
{
    private readonly IPadXConfigurationManager manager;
    private readonly IUiDispatcher dispatcher;
    private readonly IZoneEditorConfirmation confirmation;
    private readonly ConfigurationApplication application;
    private PadXConfiguration baseline;
    private bool disposed;
    private bool saving;
    private ProfileListItem? selectedProfile;

    [ObservableProperty] private IReadOnlyList<ProfileListItem> profiles = [];
    [ObservableProperty] private bool isDirty;
    [ObservableProperty] private bool hasConflict;
    [ObservableProperty] private string? message;
    [ObservableProperty] private string? ruleError;
    [ObservableProperty] private IReadOnlyList<string> errors = [];

    public ApplicationProfilesViewModel(IPadXConfigurationManager manager, IUiDispatcher dispatcher,
        IZoneEditorConfirmation confirmation, ConfigurationApplication? application = null,
        ReaderControlsViewModel? reader = null, IApplicationDiscovery? discovery = null)
    {
        this.discovery = discovery;
        this.manager = manager;
        this.dispatcher = dispatcher;
        this.confirmation = confirmation;
        this.application = application ?? new(manager);
        Reader = reader;
        baseline = manager.GetCurrent();
        manager.ConfigurationChanged += OnConfigurationChanged;
        Reload(manager.GetCurrent());
    }

    private readonly IApplicationDiscovery? discovery;
    private IReadOnlyList<DiscoveredApplication> catalog = [];
    private readonly Dictionary<string, DiscoveredApplication> picked = new(StringComparer.OrdinalIgnoreCase);
    private bool loaded;
    [ObservableProperty] private string search = "";
    [ObservableProperty] private string? discoveryError;
    [ObservableProperty] private bool loading;
    [ObservableProperty] private DiscoveredApplication? selectedApplication;
    [ObservableProperty] private IReadOnlyList<DiscoveredApplication> results = [];

    public string DiscoveryStatus => Loading ? "Finding installed applications…" :
        Results.Count > 0 ? $"{Results.Count} applications" :
        "No matching applications. Try another search or browse for an executable.";

    private void EnsureDiscovery()
    {
        if (discovery != null && !loaded && !Loading)
            RefreshApplicationsCommand.Execute(null);
    }

    [RelayCommand]
    private async Task RefreshApplicationsAsync(CancellationToken token)
    {
        if (discovery == null || Loading)
            return;
        Loading = true;
        DiscoveryError = null;
        SelectedApplication = null;
        OnPropertyChanged(nameof(DiscoveryStatus));
        try
        {
            catalog = await discovery.DiscoverAsync(token);
            OnPropertyChanged(nameof(AssignedApps));
            loaded = true;
            Filter();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            DiscoveryError = $"Discovery failed. Browse for an executable under Portable apps. {error.Message}";
        }
        finally
        {
            Loading = false;
            OnPropertyChanged(nameof(DiscoveryStatus));
        }
    }

    private void Filter()
    {
        var query = Search.Trim();
        Results = catalog.Where(app => app.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            app.Executable.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (SelectedApplication != null && !Results.Contains(SelectedApplication))
            SelectedApplication = null;
        OnPropertyChanged(nameof(DiscoveryStatus));
    }

    partial void OnSearchChanged(string value) => Filter();

    [RelayCommand]
    private void ClearSearch() => Search = "";

    [RelayCommand]
    private void ClearSelection() => SelectedApplication = null;

    private bool CanAssign() => CanModify() && SelectedApplication is { CanMatch: true };

    partial void OnSelectedApplicationChanged(DiscoveredApplication? value) =>
        AssignApplicationCommand.NotifyCanExecuteChanged();

    [RelayCommand(CanExecute = nameof(CanAssign))]
    private void AssignApplication()
    {
        if (CanAssign())
            Assign(SelectedApplication!);
    }

    [RelayCommand(CanExecute = nameof(CanModify))]
    private void BrowseApplication()
    {
        var target = SelectedProfile;
        try
        {
            if (CanModify() && discovery?.Browse() is { } app && target == SelectedProfile)
                Assign(app);
        }
        catch (Exception error)
        {
            RuleError = $"Could not open application. {error.Message}";
        }
    }

    private void Assign(DiscoveredApplication app)
    {
        if (!CanModify())
            return;
        if (!string.IsNullOrWhiteSpace(RuleText))
        {
            RuleError = "Add or clear the typed executable name first.";
            return;
        }
        if (app.ApplicationId is { } id)
        {
            if (Profiles.FirstOrDefault(item => HasRule(item, id)) is { } owner)
            {
                RuleError = $"Already assigned to {owner.Profile.DisplayName}.";
                return;
            }
            RuleError = null;
            UpdateSelected(SelectedProfile!.Profile with { ApplicationRules = [.. Rules, new() { ApplicationId = id }] });
        }
        else
            AddExecutable(app.Executable);
        if (RuleError == null)
        {
            picked[app.ApplicationId ?? app.Executable] = app;
            OnPropertyChanged(nameof(AssignedApps));
            SelectedApplication = null;
            Search = "";
        }
    }

    public ReaderControlsViewModel? Reader { get; }
    public bool ShowProfileStatus => ShowSaveActions || Message != null || Errors.Count > 0;
    partial void OnMessageChanged(string? value) => OnPropertyChanged(nameof(ShowProfileStatus));
    public bool ShowSaveActions => IsDirty || HasConflict || saving;
    public bool CanShowAssignments => SelectedProfile is { IsFallback: false };
    public bool CanEdit => !saving && SelectedProfile is { IsFallback: false };
    public bool CanSelect => !saving;
    public bool IsFallback => SelectedProfile?.IsFallback == true;
    public string? SelectedId => SelectedProfile?.Profile.Id;
    public bool HasApplicationProfiles => Profiles.Count > 1;
    public string DraftStatus => saving ? "Saving and synchronizing…" :
        HasConflict ? "The active configuration changed. Reload active profiles to continue." :
        IsDirty ? "Unapplied profile changes" : "";

    public ProfileListItem? SelectedProfile
    {
        get => selectedProfile;
        set
        {
            if (saving || value is null || !Profiles.Contains(value) || !SetProperty(ref selectedProfile, value))
                return;
            RuleError = null;
            NotifySelection();
            EnsureDiscovery();
            Refresh();
        }
    }

    public string DisplayName
    {
        get => SelectedProfile?.Profile.DisplayName ?? "";
        set
        {
            if (CanEdit && DisplayName != value)
                UpdateSelected(SelectedProfile!.Profile with { DisplayName = value });
        }
    }

    public bool Enabled
    {
        get => SelectedProfile?.Profile.Enabled == true;
        set
        {
            if (CanEdit && Enabled != value)
                UpdateSelected(SelectedProfile!.Profile with { Enabled = value });
        }
    }

    public string? NameError => SelectedProfile is { IsFallback: false } && string.IsNullOrWhiteSpace(DisplayName)
        ? "Enter a profile name." : null;
    public string? RulesError => SelectedProfile is { IsFallback: false } && Rules.Count == 0
        ? "Choose at least one app." : null;

    public IReadOnlyList<ApplicationMatchRule> Rules => SelectedProfile?.Profile.ApplicationRules ?? [];
    public IEnumerable<AssignedApplication> AssignedApps => Rules.Select(rule =>
    {
        var app = picked.GetValueOrDefault(rule.Identity) ?? catalog.FirstOrDefault(item =>
            string.Equals(item.ApplicationId ?? item.Executable, rule.Identity, StringComparison.OrdinalIgnoreCase));
        return new AssignedApplication(rule, app?.Name ?? rule.Identity, app?.Icon);
    });

    public string RuleText
    {
        get => SelectedProfile?.PendingRule ?? "";
        set
        {
            if (!CanEdit || RuleText == value)
                return;
            SelectedProfile!.PendingRule = value;
            RuleError = null;
            OnPropertyChanged();
            Refresh();
        }
    }

    public string? MatchOrderNotice => SelectedProfile is { IsFallback: false } item
        ? Rules.Select(rule => rule.Identity)
            .Where(name => Profiles.Count(profile => HasRule(profile, name)) > 1)
            .Select(name =>
            {
                var winner = ApplicationProfileResolver.Resolve(Draft(), name, name);
                return winner.Id == baseline.DefaultProfile.Id ? $"{name} currently uses the default fallback." :
                    $"{name} also appears in another profile. {winner.DisplayName} wins in this draft.";
            })
            .FirstOrDefault()
        : null;

    internal void FollowProfile(string? id)
    {
        if (discovery != null && !Loading)
            RefreshApplicationsCommand.Execute(null);
        if (!saving)
            Observe(manager.GetCurrent());
        if (!IsDirty && !HasConflict)
            SelectedProfile = Profiles.FirstOrDefault(item => item.Profile.Id == id);
    }

    private bool CanCreate() => !saving && !HasConflict;
    private bool CanModify() => CanEdit && !HasConflict;
    private bool CanAddRule() => CanModify() && !string.IsNullOrWhiteSpace(RuleText);
    private bool CanApply() => !saving && IsDirty && !HasConflict && Errors.Count == 0;
    private bool CanReload() => !saving && (IsDirty || HasConflict);

    [RelayCommand(CanExecute = nameof(CanCreate))]
    private void CreateProfile()
    {
        if (!CanCreate())
            return;
        var number = 1;
        while (Profiles.Any(item => string.Equals(item.Profile.DisplayName, $"Application profile {number}",
            StringComparison.OrdinalIgnoreCase)))
            number++;

        var created = new ProfileListItem(new($"app-{Guid.NewGuid():N}", $"Application profile {number}",
            baseline.DefaultProfile.Zones));
        Profiles = [.. Profiles, created];
        SelectedProfile = created;
        if (SelectedApplication is { CanMatch: true } app)
        {
            DisplayName = app.Name;
            Assign(app);
        }
        Message = "Add at least one application, then select Save.";
    }

    [RelayCommand(CanExecute = nameof(CanModify))]
    private async Task DeleteProfileAsync(CancellationToken cancellationToken)
    {
        if (!CanModify() || SelectedProfile is not { } item)
            return;
        var expected = baseline;
        var id = item.Profile.Id;
        var saved = ProfilePicker.Find(expected, id) != null;
        var prompt = saved
            ? $"Delete “{item.Profile.DisplayName}” and its assignments now? This immediately saves and syncs the deletion. Other edits stay in your draft."
            : $"Discard the unsaved profile “{item.Profile.DisplayName}”?";
        if (!confirmation.Confirm("Delete application profile", prompt))
            return;
        if (HasConflict || !ReferenceEquals(expected, manager.GetCurrent()) || SelectedProfile != item)
        {
            Observe(manager.GetCurrent());
            return;
        }
        if (!saved)
        {
            Profiles = Profiles.Where(profile => profile != item).ToArray();
            SelectedProfile = Profiles[0];
            Message = "Unsaved profile discarded.";
            return;
        }
        var proposed = expected with
        {
            ApplicationProfiles = expected.ApplicationProfiles.Where(profile => profile.Id != id).ToArray()
        };
        await CommitAsync(proposed, cancellationToken, item);
    }

    [RelayCommand(CanExecute = nameof(CanAddRule))]
    private void AddRule()
    {
        if (!CanAddRule())
            return;
        AddExecutable(RuleText.Trim());
    }

    private void AddExecutable(string executable)
    {
        if (!ConfigurationValidator.IsExecutableName(executable))
            RuleError = "Enter an executable name ending in .exe, without a path or wildcard.";
        else if (Profiles.FirstOrDefault(item => HasRule(item, executable)) is { } duplicate)
            RuleError = $"This executable is already listed in {duplicate.Profile.DisplayName}.";
        else
        {
            SelectedProfile!.PendingRule = "";
            var profile = SelectedProfile.Profile;
            RuleError = null;
            UpdateSelected(profile with { ApplicationRules = [.. profile.ApplicationRules, new(executable)] });
        }
    }

    [RelayCommand(CanExecute = nameof(CanModify))]
    private void RemoveRule(ApplicationMatchRule? rule)
    {
        if (!CanModify() || rule is null || !Rules.Contains(rule))
            return;
        UpdateSelected(SelectedProfile!.Profile with { ApplicationRules = Rules.Where(item => item != rule).ToArray() });
    }

    [RelayCommand(CanExecute = nameof(CanReload))]
    private void ReloadActiveProfiles()
    {
        if (!CanReload() || (IsDirty &&
            !confirmation.Confirm("Reload active profiles", "Discard the unapplied profile changes?")))
            return;
        Reload(manager.GetCurrent());
        Message = null;
    }

    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyChangesAsync(CancellationToken cancellationToken)
    {
        Refresh();
        if (!CanApply())
            return;
        await CommitAsync(Draft(), cancellationToken);
    }

    private async Task CommitAsync(PadXConfiguration draft, CancellationToken cancellationToken, ProfileListItem? deleted = null)
    {
        saving = true;
        Refresh();
        try
        {
            var result = await application.ApplyAsync(draft, baseline, cancellationToken);
            if (disposed)
                return;
            if (result.Desktop is { Status: ConfigurationStatus.Success, Configuration: { } applied })
            {
                if (deleted == null)
                    Reload(applied);
                else
                {
                    // The manager snapshots collections. Rebase unchanged rows, keeping other local edits.
                    var remaining = Profiles.Where(row => row != deleted).ToArray();
                    foreach (var row in remaining)
                        if (ProfilePicker.Find(baseline, row.Profile.Id) == row.Profile &&
                            ProfilePicker.Find(applied, row.Profile.Id) is { } fresh)
                            row.Update(fresh);
                    baseline = applied;
                    Profiles = remaining;
                    selectedProfile = remaining[0];
                    RuleError = null;
                    NotifySelection();
                    Refresh();
                }
            }
            Observe(manager.GetCurrent());
            Message = result.Desktop.Status != ConfigurationStatus.Success || result.Reader?.State == ReaderSyncState.Failed
                ? result.Message : null;
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!disposed)
                Message = $"Could not apply profiles: {error.Message}";
        }
        finally
        {
            saving = false;
            if (!disposed)
                Refresh();
        }
    }

    private void UpdateSelected(ProfileConfiguration replacement)
    {
        SelectedProfile!.Update(replacement);
        Message = null;
        NotifySelection();
        Refresh();
    }

    private void NotifySelection()
    {
        OnPropertyChanged(nameof(SelectedProfile));
        OnPropertyChanged(nameof(SelectedId));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(Enabled));
        OnPropertyChanged(nameof(IsFallback));
        OnPropertyChanged(nameof(Rules));
        OnPropertyChanged(nameof(AssignedApps));
        OnPropertyChanged(nameof(RuleText));
        OnPropertyChanged(nameof(NameError));
        OnPropertyChanged(nameof(RulesError));
    }

    private static bool HasRule(ProfileListItem item, string name) => item.Profile.ApplicationRules
        .Any(rule => string.Equals(rule.Identity, name, StringComparison.OrdinalIgnoreCase));

    private PadXConfiguration Draft() => baseline with
    {
        ApplicationProfiles = Profiles.Where(item => !item.IsFallback).Select(item => item.Profile).ToArray()
    };

    private void Refresh()
    {
        var draft = Draft();
        var pending = Profiles.Where(item => !string.IsNullOrWhiteSpace(item.PendingRule)).ToArray();
        IsDirty = !draft.ApplicationProfiles.SequenceEqual(baseline.ApplicationProfiles) || pending.Length > 0;
        Errors =
        [
            .. manager.Validate(draft).Select(error => $"{error.Path} · {error.Message}"),
            .. pending.Select(item => $"Add or clear the pending executable name in {item.Profile.DisplayName}.")
        ];
        OnPropertyChanged(nameof(ShowProfileStatus));
        OnPropertyChanged(nameof(ShowSaveActions));
        OnPropertyChanged(nameof(CanShowAssignments));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanSelect));
        OnPropertyChanged(nameof(HasApplicationProfiles));
        OnPropertyChanged(nameof(DraftStatus));
        OnPropertyChanged(nameof(MatchOrderNotice));
        CreateProfileCommand.NotifyCanExecuteChanged();
        DeleteProfileCommand.NotifyCanExecuteChanged();
        AddRuleCommand.NotifyCanExecuteChanged();
        AssignApplicationCommand.NotifyCanExecuteChanged();
        BrowseApplicationCommand.NotifyCanExecuteChanged();
        RemoveRuleCommand.NotifyCanExecuteChanged();
        ReloadActiveProfilesCommand.NotifyCanExecuteChanged();
        ApplyChangesCommand.NotifyCanExecuteChanged();
    }

    private void OnConfigurationChanged(object? sender, PadXConfiguration ignored) => dispatcher.Post(() =>
    {
        if (!disposed && !saving)
            Observe(manager.GetCurrent());
    });

    private void Observe(PadXConfiguration current)
    {
        if (ReferenceEquals(current, baseline))
            return;
        if (IsDirty)
        {
            // Keep local creations, edits and pending rules. Reflect external additions and removals
            // without resurrecting profiles deleted in this draft.
            var items = new List<ProfileListItem>();
            foreach (var item in Profiles)
            {
                var saved = ProfilePicker.Find(current, item.Profile.Id);
                var original = ProfilePicker.Find(baseline, item.Profile.Id);
                if (item.IsFallback || saved != null || original == null)
                {
                    items.Add(item);
                    continue;
                }
                if ((original != item.Profile || item.PendingRule.Length > 0) &&
                    !confirmation.Confirm("Profile deleted", $"Discard unsaved changes to {item.Profile.DisplayName}?"))
                {
                    // Keep an unsaved copy separate from the deleted identity. Conflicts cannot be applied.
                    var copy = new ProfileListItem(item.Profile with { Id = $"app-{Guid.NewGuid():N}",
                        DisplayName = item.Profile.DisplayName + " (unsaved copy)" }) { PendingRule = item.PendingRule };
                    items.Add(copy);
                }
            }
            foreach (var profile in current.ApplicationProfiles)
                if (ProfilePicker.Find(baseline, profile.Id) == null && items.All(item => item.Profile.Id != profile.Id))
                    items.Add(new(profile));
            if (!Profiles.SequenceEqual(items))
            {
                if (selectedProfile != null && !items.Contains(selectedProfile))
                    selectedProfile = items[0];
                Profiles = items;
                NotifySelection();
            }
            HasConflict = true;
            Refresh();
        }
        else
            Reload(current);
    }

    private void Reload(PadXConfiguration snapshot)
    {
        var id = SelectedId;
        baseline = snapshot;
        Profiles = [new(snapshot.DefaultProfile, true), .. snapshot.ApplicationProfiles.Select(profile => new ProfileListItem(profile))];
        selectedProfile = Profiles.FirstOrDefault(item => item.Profile.Id == id) ?? Profiles[0];
        HasConflict = false;
        Message = null;
        RuleError = null;
        NotifySelection();
        Refresh();
    }

    public void Dispose()
    {
        disposed = true;
        manager.ConfigurationChanged -= OnConfigurationChanged;
        RefreshApplicationsCommand.Cancel();
        ApplyChangesCommand.Cancel();
        DeleteProfileCommand.Cancel();
    }
}
