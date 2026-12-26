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
    private PadXConfiguration? pendingSave;
    private bool saving;
    private bool disposed;

    [ObservableProperty] private IReadOnlyList<GestureBindingDraft> bindings = [];
    [ObservableProperty] private GestureBindingDraft? selectedBinding;
    [ObservableProperty] private IReadOnlyList<string> errors = [];
    [ObservableProperty] private string? message;
    [ObservableProperty] private bool isDirty;
    [ObservableProperty] private bool hasConflict;

    public GesturesViewModel(IPadXConfigurationManager manager, IUiDispatcher dispatcher,
        IZoneEditorConfirmation confirmation, LevelActionRegistry registry, ReaderControlsViewModel? reader = null)
    {
        this.manager = manager;
        this.dispatcher = dispatcher;
        this.confirmation = confirmation;
        Reader = reader;
        Actions = [new(null, "No override · use shared if available", "A matching shared slide action may run.",
            ""), ActionChoice.Unassigned, .. registry.Registrations.Select(ActionChoice.From)];
        baseline = manager.GetCurrent();
        Preview.PropertyChanged += OnPreviewChanged;
        manager.ConfigurationChanged += OnConfigurationChanged;
        Reload(manager.GetCurrent());
    }

    public TouchpadPreviewViewModel Preview { get; } = new();
    public IReadOnlyList<ActionChoice> Actions { get; }
    public ReaderControlsViewModel? Reader { get; }
    public IEnumerable<GestureBindingDraft> VisibleBindings => Bindings.Where(row => row.IsCompatible)
        .OrderBy(row => row.IsSavedOnly);
    public string ZoneDirection => Preview.SelectedZone is not { } zone ? "" :
        zone.Geometry.Width >= zone.Geometry.Height ? "Slides run left and right in this zone."
            : "Slides run up and down in this zone.";
    public bool CanEdit => !saving;
    public string DraftStatus => HasConflict ? "Active configuration changed. Reset to load it."
        : IsDirty ? "Unapplied draft changes" : pendingSave is not null ? "Applied changes ready to save" : "Draft matches active configuration";

    private bool CanApply() => IsDirty && !HasConflict && !saving && Errors.Count == 0;
    private bool CanSave() => pendingSave is not null && !HasConflict && !saving;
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
        var profile = baseline.DefaultProfile;
        var zone = profile.Zones.Single(item => item.Geometry.Id == selected.Geometry.Id);
        ReplaceRows(profile, zone with { Bindings = factory?.Bindings ?? [] });
        SetRows();
        Refresh();
        Message = "Default assignments prepared in the draft. Apply and Save to keep them.";
    }

    [RelayCommand(CanExecute = nameof(CanApply))]
    private void ApplyChanges()
    {
        var proposed = Refresh();
        if (!CanApply())
            return;
        var result = manager.ApplyIfCurrent(proposed, baseline);
        if (result.Status == ConfigurationStatus.Success && result.Configuration is { } applied)
        {
            pendingSave = applied;
            Reload(applied);
            Message = "Applied to the desktop engine. Save and restart Reader for live gesture changes.";
        }
        else
        {
            HasConflict = !ReferenceEquals(manager.GetCurrent(), baseline);
            Message = Describe(result);
            Refresh();
        }
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        if (!CanSave() || pendingSave is not { } expected)
            return;
        saving = true;
        ReflectState();
        try
        {
            var result = await Task.Run(() => manager.SaveIfCurrentAsync(expected, cancellationToken), cancellationToken);
            if (disposed)
                return;
            if (result.Status == ConfigurationStatus.Success)
            {
                pendingSave = null;
                Reader?.MarkConfigurationSaved(expected);
            }
            Message = result.Status == ConfigurationStatus.Success
                ? "Applied configuration saved. Restart Reader to load it. Unapplied edits stay in the draft."
                : Describe(result);
            Observe(manager.GetCurrent());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!disposed)
                Message = $"Could not save configuration: {error.Message}";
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

    private static string Describe(ConfigurationResult result) =>
        result.Diagnostics.FirstOrDefault()?.Message ?? result.Status.ToString();

    private void OnConfigurationChanged(object? sender, PadXConfiguration ignored) => dispatcher.Post(() =>
    {
        if (!disposed)
            Observe(manager.GetCurrent());
    });

    private void Observe(PadXConfiguration current)
    {
        if (ReferenceEquals(current, baseline))
            return;
        if (IsDirty)
        {
            HasConflict = true;
            ReflectState();
        }
        else
            Reload(current);
    }

    private void Reload(PadXConfiguration snapshot)
    {
        var selected = SelectedBinding is { } binding ? (binding.Gesture, binding.Direction)
            : (GestureKind.Slide, GestureDirection.None);
        DetachDrafts();
        baseline = snapshot;
        if (!ReferenceEquals(pendingSave, snapshot))
            pendingSave = null;
        var profile = snapshot.DefaultProfile;
        if (profile is { Enabled: true })
        {
            foreach (var zone in profile.Zones)
                ReplaceRows(profile, zone);
        }
        Preview.ShowProfile(profile);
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
        if (baseline.DefaultProfile is { Enabled: true } profile)
        {
            var zones = profile.Zones.Select(zone =>
            {
                var indexed = new Dictionary<(GestureKind, GestureDirection), GestureBinding>();
                var rows = drafts[zone.Geometry.Id];
                var fallback = rows.Single(row => row.Gesture == GestureKind.Slide && row.Direction == GestureDirection.None);
                foreach (var row in rows)
                {
                    if (row.IsCompatible && row.Direction != GestureDirection.None)
                        row.FallbackStatus = !row.HasAction && !row.BlocksFallback && fallback is { HasAction: true, Enabled: true }
                            ? $"Uses shared slide · {fallback.Action!.Name}" : null;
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
            next = baseline with { DefaultProfile = profile with { Zones = zones } };
        }
        IsDirty = dirty || errors.Count > 0;
        errors.AddRange(manager.Validate(next).Select(error => DisplayError(next, error)));
        Errors = errors.AsReadOnly();
        ReflectState();
        return next;
    }

    private static string DisplayError(PadXConfiguration configuration, ConfigurationError error)
    {
        const string prefix = "$.defaultProfile.zones[";
        if (!error.Path.StartsWith(prefix, StringComparison.Ordinal))
            return error.Message;
        var end = error.Path.IndexOf(']', prefix.Length);
        if (end > prefix.Length &&
            int.TryParse(error.Path.AsSpan(prefix.Length, end - prefix.Length), out var index)
            && index >= 0 && index < configuration.DefaultProfile.Zones.Count)
            return $"{configuration.DefaultProfile.Zones[index].DisplayName} · {error.Message}";
        return error.Message;
    }

    private void ReflectState()
    {
        OnPropertyChanged(nameof(DraftStatus));
        OnPropertyChanged(nameof(CanEdit));
        ApplyChangesCommand.NotifyCanExecuteChanged();
        SaveChangesCommand.NotifyCanExecuteChanged();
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
        SaveChangesCommand.Cancel();
        Preview.PropertyChanged -= OnPreviewChanged;
        manager.ConfigurationChanged -= OnConfigurationChanged;
        DetachDrafts();
    }
}
