using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PadX.App.Services;
using PadX.Core;
using PadX.Core.Configuration;

namespace PadX.App.ViewModels;

internal sealed partial class GesturesViewModel : ObservableObject, IDisposable
{
    private static readonly (GestureKind Gesture, GestureDirection Direction)[] gestures =
    [
        (GestureKind.Tap, GestureDirection.None), (GestureKind.DoubleTap, GestureDirection.None),
        (GestureKind.Hold, GestureDirection.None), (GestureKind.Slide, GestureDirection.None),
        (GestureKind.Slide, GestureDirection.Up), (GestureKind.Slide, GestureDirection.Down),
        (GestureKind.Slide, GestureDirection.Left), (GestureKind.Slide, GestureDirection.Right)
    ];

    private readonly IPadXConfigurationManager manager;
    private readonly IUiDispatcher dispatcher;
    private readonly IZoneEditorConfirmation confirmation;
    private readonly Dictionary<string, GestureBindingDraft[]> drafts = new(StringComparer.Ordinal);
    private PadXConfiguration baseline;
    private readonly ConfigurationApplication application;
    private bool saving;
    private bool disposed;

    [ObservableProperty] private IReadOnlyList<GestureBindingDraft> bindings = [];
    [ObservableProperty] private GestureBindingDraft? selectedBinding;
    [ObservableProperty] private IReadOnlyList<string> errors = [];
    [ObservableProperty] private string? message;
    [ObservableProperty] private bool isDirty;
    [ObservableProperty] private bool hasConflict;

    public GesturesViewModel(IPadXConfigurationManager manager, IUiDispatcher dispatcher,
        IZoneEditorConfirmation confirmation, LevelActionRegistry registry, ReaderControlsViewModel? reader = null,
        ConfigurationApplication? application = null)
    {
        this.manager = manager;
        this.dispatcher = dispatcher;
        this.confirmation = confirmation;
        Reader = reader;
        Profiles = new(dispatcher, SwitchProfile);
        this.application = application ?? new(manager);
        Actions = [new(null, "Use zone default", "",
            ""), ActionChoice.Unassigned,
            new(ActionConfig.ShortcutType, "Keyboard Shortcut", "Send keys to the focused app.", "Keyboard"),
            new(ActionConfig.ClipboardType, "Clipboard History", "Lift to copy.", "Clipboard"),
            .. registry.Registrations.Select(ActionChoice.From)];
        baseline = manager.GetCurrent();
        Preview.PropertyChanged += OnPreviewChanged;
        manager.ConfigurationChanged += OnConfigurationChanged;
        Reload(manager.GetCurrent());
    }

    public ProfilePicker Profiles { get; }
    private string? draftProfileId;
    private ProfileConfiguration Profile => ProfilePicker.Find(baseline, draftProfileId) ?? baseline.DefaultProfile;
    public string ProfileLabel => ProfileOption.From(Profile, Profile.Id == baseline.DefaultProfile.Id).Label;

    internal void FollowProfile(string? id)
    {
        if (!saving)
            Observe(manager.GetCurrent());
        if (!IsDirty && !HasConflict && !saving)
            Profiles.SelectedId = id;
    }

    private bool SwitchProfile(string id)
    {
        if (saving || (IsDirty &&
            !confirmation.Confirm("Switch profiles", "Discard the unapplied gesture edits and switch profiles?")))
            return false;
        var current = manager.GetCurrent();
        if (ProfilePicker.Find(current, id) is null)
        {
            Observe(current);
            return false;
        }
        Reload(current, id);
        Message = null;
        return true;
    }

    public TouchpadPreviewViewModel Preview { get; } = new();
    public IReadOnlyList<ActionChoice> Actions { get; }
    public ReaderControlsViewModel? Reader { get; }
    public IEnumerable<GestureBindingDraft> VisibleBindings => Bindings.Where(row => row.IsCompatible &&
        (row.Gesture != GestureKind.Slide || row.Direction != GestureDirection.None))
        .OrderBy(row => row.IsSavedOnly);
    public string ZoneDirection => Preview.SelectedZone is not { } zone ? "" :
        zone.Geometry.Width >= zone.Geometry.Height ? "Slides run left and right in this zone."
            : "Slides run up and down in this zone.";
    public bool CanEdit => !saving;
    public string DraftStatus => HasConflict ? "Active configuration changed. Reset to load it."
        : saving ? "Saving and synchronizing…" : IsDirty ? "Unsaved changes" : "Saved";

    private bool CanApply() => IsDirty && !HasConflict && !saving && Errors.Count == 0;
    private bool CanReset() => (IsDirty || HasConflict) && !saving;
    private bool CanRestoreAssignments() => !saving && !HasConflict && Preview.SelectedZone is not null;

    [RelayCommand(CanExecute = nameof(CanRestoreAssignments))]
    private void RestoreDefaultAssignments()
    {
        if (!CanRestoreAssignments() || Preview.SelectedZone is not { } selected)
            return;
        var expected = baseline;
        var factory = PadXConfiguration.CreateDefault().DefaultProfile.Zones.FirstOrDefault(zone =>
            string.Equals(zone.Geometry.Id, selected.Geometry.Id, StringComparison.OrdinalIgnoreCase));
        var detail = factory is null ? "This custom zone has no built-in assignments. Clear its assignments in the draft?"
            : $"Restore built-in assignments for {selected.Name} in the draft?";
        if (!confirmation.Confirm("Restore default assignments", detail))
            return;
        if (!ReferenceEquals(manager.GetCurrent(), expected) || !ReferenceEquals(baseline, expected))
        {
            Observe(manager.GetCurrent());
            Message = "The active configuration changed during confirmation. Review the draft before restoring.";
            return;
        }
        var profile = Profile;
        var zone = profile.Zones.Single(item => item.Geometry.Id == selected.Geometry.Id);
        ReplaceRows(profile, zone with { Bindings = factory?.Bindings ?? [] });
        SetRows();
        Refresh();
        Message = "Default assignments prepared in the draft. Use Apply and Save to keep them.";
    }

    [RelayCommand(CanExecute = nameof(CanApply))]
    private Task ApplyChangesAsync(CancellationToken cancellationToken)
    {
        var proposed = Refresh();
        return CanApply() ? CommitAsync(proposed, applied => Reload(applied), null, cancellationToken) : Task.CompletedTask;
    }

    private bool CanResetBinding() => CanRestoreAssignments() && SelectedBinding is { IsCompatible: true };

    partial void OnSelectedBindingChanged(GestureBindingDraft? value) => ResetBindingCommand.NotifyCanExecuteChanged();

    [RelayCommand(CanExecute = nameof(CanResetBinding))]
    private Task ResetBindingAsync(CancellationToken cancellationToken)
    {
        if (!CanResetBinding() || Preview.SelectedZone is not { } selected || SelectedBinding is not { IsCompatible: true } row)
            return Task.CompletedTask;

        var expected = baseline;
        var profile = Profile;
        var zone = profile.Zones.Single(item => item.Geometry.Id == selected.Geometry.Id);
        var shipped = PadXConfiguration.CreateDefault().DefaultProfile.Zones.FirstOrDefault(item =>
            string.Equals(item.Geometry.Id, zone.Geometry.Id, StringComparison.OrdinalIgnoreCase));
        var factory = shipped?.FindBinding(row.Gesture, row.Direction);
        var shared = zone.FindBinding(row.Gesture, GestureDirection.None);
        var replacement = factory is not null && (row.Direction == GestureDirection.None || shared != factory ||
            factory.Direction != GestureDirection.None) ? factory with { Direction = row.Direction } : null;

        // An unassigned factory direction must remain unassigned even when this zone has a custom shared action.
        if (factory is null && row.Direction != GestureDirection.None && shared is { Enabled: true, IsSuppressed: false })
            replacement = new(row.Gesture, new(GestureBinding.NoAction)) { Direction = row.Direction, Enabled = false };

        if (!confirmation.Confirm("Reset selected gesture",
                $"Restore the factory assignment for {selected.Name} · {row.Label}? This saves just this assignment. Other draft edits stay unapplied."))
            return Task.CompletedTask;
        if (!ReferenceEquals(manager.GetCurrent(), expected) || !ReferenceEquals(baseline, expected))
        {
            Observe(manager.GetCurrent());
            Message = "Configuration changed during confirmation. Review the latest assignments before resetting.";
            return Task.CompletedTask;
        }

        var bindings = zone.Bindings.Where(item => (item.Gesture, item.Direction) != (row.Gesture, row.Direction));
        if (replacement is not null)
            bindings = bindings.Append(replacement);
        var updated = zone with { Bindings = bindings.ToArray() };
        var proposed = ProfilePicker.Replace(expected, profile with
        {
            Zones = profile.Zones.Select(item => item.Geometry.Id == zone.Geometry.Id ? updated : item).ToArray()
        });
        return CommitAsync(proposed, applied =>
        {
            baseline = applied;
            var activeZone = Profile.Zones.Single(item => item.Geometry.Id == zone.Geometry.Id);
            var rows = drafts[zone.Geometry.Id].ToArray();
            var index = Array.FindIndex(rows, item => (item.Gesture, item.Direction) == (row.Gesture, row.Direction));
            rows[index].PropertyChanged -= OnBindingChanged;
            var restored = new GestureBindingDraft(applied.Global, Profile, activeZone,
                row.Gesture, row.Direction, Actions);
            restored.PropertyChanged += OnBindingChanged;
            rows[index] = restored;
            drafts[zone.Geometry.Id] = rows;
            Preview.ShowProfile(Profile, includeDisabled: true);
            SetRows();
            if (Preview.SelectedZone?.Geometry.Id == zone.Geometry.Id)
                SelectedBinding = restored;
            Refresh();
        }, "Factory assignment restored. ", cancellationToken);
    }

    private async Task CommitAsync(PadXConfiguration proposed, Action<PadXConfiguration> accept,
        string? successPrefix, CancellationToken cancellationToken)
    {
        saving = true;
        ReflectState();
        try
        {
            var result = await application.ApplyAsync(proposed, baseline, cancellationToken);
            if (disposed)
                return;
            if (result.Desktop is { Status: ConfigurationStatus.Success, Configuration: { } applied })
                accept(applied);
            Observe(manager.GetCurrent());
            Message = result.Desktop.Status == ConfigurationStatus.Success
                ? successPrefix + result.Message : result.Message;
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!disposed)
                Message = $"Could not apply configuration: {error.Message}";
        }
        finally
        {
            saving = false;
            if (!disposed)
                ReflectState();
        }
    }

    [RelayCommand(CanExecute = nameof(CanReset))]
    private void ResetDraft()
    {
        if (!CanReset() || (IsDirty && !confirmation.Confirm("Reset draft", "Discard the unapplied gesture edits?")))
            return;
        Reload(manager.GetCurrent());
        Message = "Draft reloaded from the active configuration.";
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
        if (ProfilePicker.Find(current, draftProfileId) == null)
        {
            if (IsDirty && (Profiles.SelectedId == null || !confirmation.Confirm("Profile deleted",
                "This profile was removed. Discard its unsaved changes and load the default?")))
            {
                Profiles.Load(current, draftProfileId!);
                HasConflict = true;
                Message = "Deleted profile · unsaved draft only. Reset or select a saved profile to continue.";
                ReflectState();
                return;
            }
            Reload(current, current.DefaultProfile.Id);
            Message = "Profile removed. Editing the default profile.";
            return;
        }
        if (IsDirty)
        {
            if (TryAppendSavedZones(current))
                return;
            Profiles.Load(current, draftProfileId!);
            HasConflict = true;
            ReflectState();
        }
        else
            Reload(current);
    }

    private bool TryAppendSavedZones(PadXConfiguration current)
    {
        var saved = ProfilePicker.Find(current, draftProfileId);
        int count = Profile.Zones.Count;
        if (saved == null || saved.Zones.Count <= count)
            return false;

        // Keep pending gesture edits only when removing the appended zones restores
        // exactly the previous snapshot. Conflicting edits still require a reset.
        var prior = ProfilePicker.Replace(current, saved with { Zones = saved.Zones.Take(count).ToArray() });
        if (ConfigurationRevision.Compute(prior) != ConfigurationRevision.Compute(baseline))
            return false;

        baseline = current;
        foreach (var zone in saved.Zones.Skip(count))
            ReplaceRows(saved, zone);
        Preview.ShowProfile(saved, includeDisabled: true);
        Preview.SelectedZone ??= Preview.Zones.FirstOrDefault();
        HasConflict = false;
        Refresh();
        return true;
    }

    private void Reload(PadXConfiguration snapshot, string? profileId = null)
    {
        var selected = SelectedBinding is { } binding ? (binding.Gesture, binding.Direction)
            : (GestureKind.Slide, GestureDirection.Up);
        DetachDrafts();
        baseline = snapshot;
        var profile = ProfilePicker.Find(snapshot, profileId ?? Profiles.SelectedId) ?? snapshot.DefaultProfile;
        draftProfileId = profile.Id;
        Profiles.Load(snapshot, profile.Id);
        foreach (var zone in profile.Zones)
            ReplaceRows(profile, zone);
        Preview.ShowProfile(profile, includeDisabled: true);
        Preview.SelectedZone ??= Preview.Zones.FirstOrDefault();
        SetRows();
        SelectedBinding = VisibleBindings.FirstOrDefault(row => (row.Gesture, row.Direction) == selected)
            ?? VisibleBindings.FirstOrDefault();
        HasConflict = false;
        Refresh();
    }

    private void ReplaceRows(ProfileConfiguration profile, ZoneConfiguration zone)
    {
        if (drafts.TryGetValue(zone.Geometry.Id, out var previous))
            foreach (var row in previous)
                row.PropertyChanged -= OnBindingChanged;
        var rows = gestures.Select(key =>
            new GestureBindingDraft(baseline.Global, profile, zone, key.Gesture, key.Direction, Actions)).ToArray();
        drafts[zone.Geometry.Id] = rows;
        foreach (var row in rows)
            row.PropertyChanged += OnBindingChanged;
    }

    private void OnPreviewChanged(object? sender, PropertyChangedEventArgs change)
    {
        if (change.PropertyName == nameof(Preview.SelectedZone))
            SetRows();
    }

    private void SetRows()
    {
        Bindings = Preview.SelectedZone is { } zone && drafts.TryGetValue(zone.Geometry.Id, out var rows) ? rows : [];
        OnPropertyChanged(nameof(VisibleBindings));
        OnPropertyChanged(nameof(ZoneDirection));
        if (SelectedBinding is null || !VisibleBindings.Contains(SelectedBinding))
            SelectedBinding = VisibleBindings.FirstOrDefault();
        RestoreDefaultAssignmentsCommand.NotifyCanExecuteChanged();
    }

    private void OnBindingChanged(object? sender, PropertyChangedEventArgs change)
    {
        if (change.PropertyName is nameof(GestureBindingDraft.HasAction) or nameof(GestureBindingDraft.EffectiveSensitivity)
            or nameof(GestureBindingDraft.FeedbackInheritance) or nameof(GestureBindingDraft.RowStatus)
            or nameof(GestureBindingDraft.ShowLevelSettings) or nameof(GestureBindingDraft.FallbackStatus)
            or nameof(GestureBindingDraft.BlocksFallback))
            return;
        Message = null;
        Refresh();
    }

    private PadXConfiguration Refresh()
    {
        var next = baseline;
        var errors = new List<string>();
        var dirty = false;
        var profile = Profile;
        var zones = profile.Zones.Select(zone =>
        {
            var indexed = new Dictionary<(GestureKind, GestureDirection), GestureBinding>();
            var rows = drafts[zone.Geometry.Id];
            var fallback = rows.Single(row => row.Gesture == GestureKind.Slide && row.Direction == GestureDirection.None);
            foreach (var row in rows)
            {
                if (row.IsCompatible && row.Direction != GestureDirection.None)
                    row.FallbackStatus = !row.HasAction && !row.BlocksFallback && fallback is { HasAction: true, Enabled: true }
                        ? $"{fallback.Action!.Name} · {GestureBinding.DefaultOperation(row.Direction)} (default)" : null;
                var binding = row.Build(out var error);
                if (error is not null)
                    errors.Add($"{zone.DisplayName} · {row.Label}: {error}");
                if (binding is not null)
                    indexed.Add((binding.Gesture, binding.Direction), binding);
            }
            var ordered = new List<GestureBinding>();
            foreach (var current in zone.Bindings)
            {
                if (indexed.Remove((current.Gesture, current.Direction), out var replacement))
                    ordered.Add(replacement);
            }
            ordered.AddRange(indexed.Values);
            dirty |= !zone.Bindings.SequenceEqual(ordered);
            return zone with { Bindings = ordered.ToArray() };
        }).ToArray();
        next = ProfilePicker.Replace(baseline, profile with { Zones = zones });
        IsDirty = dirty || errors.Count > 0;
        errors.AddRange(manager.Validate(next).Select(error => DisplayError(profile, ProfilePicker.Path(next, profile.Id), error)));
        Errors = errors.AsReadOnly();
        ReflectState();
        return next;
    }

    private static string DisplayError(ProfileConfiguration profile, string profilePath, ConfigurationError error)
    {
        var prefix = profilePath + ".zones[";
        if (!error.Path.StartsWith(prefix, StringComparison.Ordinal))
            return error.Message;
        var end = error.Path.IndexOf(']', prefix.Length);
        if (end > prefix.Length &&
            int.TryParse(error.Path.AsSpan(prefix.Length, end - prefix.Length), out var index)
            && index >= 0 && index < profile.Zones.Count)
            return $"{profile.Zones[index].DisplayName} · {error.Message}";
        return error.Message;
    }

    private void ReflectState()
    {
        OnPropertyChanged(nameof(ProfileLabel));
        OnPropertyChanged(nameof(DraftStatus));
        OnPropertyChanged(nameof(CanEdit));
        ApplyChangesCommand.NotifyCanExecuteChanged();
        ResetBindingCommand.NotifyCanExecuteChanged();
        ResetDraftCommand.NotifyCanExecuteChanged();
        RestoreDefaultAssignmentsCommand.NotifyCanExecuteChanged();
    }

    private void DetachDrafts()
    {
        foreach (var row in drafts.Values.SelectMany(rows => rows))
            row.PropertyChanged -= OnBindingChanged;
        drafts.Clear();
    }

    public void Dispose()
    {
        disposed = true;
        ApplyChangesCommand.Cancel();
        ResetBindingCommand.Cancel();
        Preview.PropertyChanged -= OnPreviewChanged;
        manager.ConfigurationChanged -= OnConfigurationChanged;
        DetachDrafts();
    }
}
