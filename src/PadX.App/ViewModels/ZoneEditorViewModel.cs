using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PadX.App.Services;
using PadX.Core;
using PadX.Core.Configuration;

namespace PadX.App.ViewModels;

internal sealed partial class ZoneEditorViewModel : ObservableObject, IDisposable
{
    private readonly IPadXConfigurationManager manager;
    private readonly IUiDispatcher dispatcher;
    private readonly IZoneEditorConfirmation confirmation;
    private readonly ReaderControlsViewModel? reader;
    private ObservableCollection<EditableZone> zones = [];
    private PadXConfiguration baseline;
    private PadXConfiguration? pendingSave;
    private EditableZone? selectedZone;
    private (EditableZone Zone, Zone Start, ZoneEdges Edges)? interaction;
    private bool disposed;
    private bool saving;

    [ObservableProperty] private string? message;
    [ObservableProperty] private bool hasConflict;
    [ObservableProperty] private bool isDirty;
    [ObservableProperty] private IReadOnlyList<ConfigurationError> errors = [];

    public ZoneEditorViewModel(IPadXConfigurationManager manager, IUiDispatcher dispatcher,
        IZoneEditorConfirmation confirmation, ReaderControlsViewModel? reader = null)
    {
        this.manager = manager;
        this.dispatcher = dispatcher;
        this.confirmation = confirmation;
        this.reader = reader;
        Zones = new(zones);
        baseline = manager.GetCurrent();
        manager.ConfigurationChanged += OnConfigurationChanged;
        LoadSnapshot(manager.GetCurrent());
    }

    public ReadOnlyObservableCollection<EditableZone> Zones { get; private set; }
    public event Action? PointerEditDiscarded;
    private ProfileConfiguration? Profile => baseline.DefaultProfile is { Enabled: true } profile ? profile : null;
    public string ProfileLabel => Profile is { } profile
        ? $"Default profile · {profile.DisplayName}" : "Default profile unavailable";
    public bool HasZones => zones.Count > 0;
    public bool CanEdit => Profile is not null && !saving;
    public string ActiveStatus => pendingSave is null
        ? "Active configuration loaded" : "Applied changes are ready to save";
    public string DraftStatus => HasConflict ? "Draft conflicts with newer configuration"
        : IsDirty ? "Unapplied draft changes" : "Draft matches active configuration";
    public bool SelectedZoneOverlaps => SelectedZone is { } selected &&
        zones.Any(zone => zone != selected && ZoneEditorGeometry.Overlaps(selected.Geometry, zone.Geometry));

    public EditableZone? SelectedZone
    {
        get => selectedZone;
        set
        {
            if ((value is null || zones.Contains(value)) && SetProperty(ref selectedZone, value))
            {
                OnPropertyChanged(nameof(SelectedZoneOverlaps));
                DeleteZoneCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private bool CanAdd() => CanEdit && interaction is null;
    private bool CanDelete() => CanAdd() && SelectedZone is not null;
    private bool CanReset() => !saving && (IsDirty || HasConflict || interaction is not null);
    private bool CanRestoreZones() => CanAdd() && !HasConflict;
    private bool CanApply() => CanAdd() && IsDirty && !HasConflict && Errors.Count == 0;
    private bool CanSave() => !saving && interaction is null && pendingSave is not null && !HasConflict;

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void AddZone()
    {
        if (!CanAdd())
            return;

        var number = 1;
        while (zones.Any(zone => string.Equals(zone.Name, $"Zone {number}", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(zone.Geometry.Id, $"zone-{number}", StringComparison.OrdinalIgnoreCase)))
            number++;

        var geometry = ZoneEditorGeometry.FindPlacement($"zone-{number}", zones.Select(zone => zone.Geometry).ToArray());
        var added = new EditableZone(new(geometry, $"Zone {number}", []));
        AddDraftZone(added);
        SelectedZone = added;
        Message = SelectedZoneOverlaps ? "No clear space fits a new zone. This zone overlaps an existing region." : null;
        Refresh();
    }

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private void DeleteZone()
    {
        if (!CanDelete() || SelectedZone is not { } selected ||
            !confirmation.Confirm("Delete zone", $"Remove “{selected.Name}” from the draft?"))
            return;

        var index = zones.IndexOf(selected);
        if (index < 0)
            return;

        selected.DraftChanged -= DraftChanged;
        zones.RemoveAt(index);
        SelectedZone = zones.Count == 0 ? null : zones[Math.Min(index, zones.Count - 1)];
        Message = "Zone removed from the draft.";
        Refresh();
    }

    [RelayCommand(CanExecute = nameof(CanReset))]
    private void ResetDraft()
    {
        if (!CanReset() || ((IsDirty || interaction is not null) &&
            !confirmation.Confirm("Reset draft", "Discard your draft edits and load the active configuration?")))
            return;

        if (interaction is not null)
        {
            interaction = null;
            PointerEditDiscarded?.Invoke();
        }
        LoadSnapshot(manager.GetCurrent());
        Message = "Draft reset to the active configuration.";
    }

    [RelayCommand(CanExecute = nameof(CanRestoreZones))]
    private void RestoreDefaultZones()
    {
        if (!CanRestoreZones())
            return;
        var expected = baseline;
        var currentZones = zones.ToDictionary(zone => zone.Geometry.Id, zone => zone.Snapshot(),
            StringComparer.OrdinalIgnoreCase);
        var activeZones = Profile!.Zones.ToDictionary(zone => zone.Geometry.Id, StringComparer.OrdinalIgnoreCase);
        var factory = PadXConfiguration.CreateDefault().DefaultProfile.Zones;
        var restored = new List<ZoneConfiguration>(factory.Count);
        var incompatible = 0;
        foreach (var zone in factory)
        {
            if (!currentZones.Remove(zone.Geometry.Id, out var existing) &&
                !activeZones.TryGetValue(zone.Geometry.Id, out existing))
            {
                restored.Add(zone);
                continue;
            }
            var compatible = existing.Bindings.Where(binding =>
                ConfigurationValidator.SupportsDirection(binding.Gesture, binding.Direction, zone.Geometry)).ToArray();
            incompatible += existing.Bindings.Count - compatible.Length;
            restored.Add(zone with
            {
                Bindings = compatible.Length == existing.Bindings.Count ? existing.Bindings : compatible,
                Sensitivity = existing.Sensitivity
            });
        }

        var warning = "Replace this draft with the built-in zone layout? Matching draft or applied zones keep compatible assignments. " +
            "Factory zones absent from both return with their built-in assignments.";
        if (currentZones.Count > 0 || incompatible > 0)
            warning += $" The restore removes {currentZones.Count} custom zone(s) and their assignments, plus " +
                $"{incompatible} direction-specific assignment(s) that do not fit the factory layout.";
        if (!confirmation.Confirm("Restore default zones", warning))
            return;

        if (!ReferenceEquals(manager.GetCurrent(), expected) || !ReferenceEquals(baseline, expected))
        {
            ObserveCurrent(manager.GetCurrent());
            Message = "The active configuration changed during confirmation. Review the draft before restoring zones.";
            return;
        }
        ReplaceDraft(restored, SelectedZone?.Geometry.Id);
        Refresh();
        Message = IsDirty ? "Factory layout restored in the draft. Review it, then Apply and Save."
            : "This draft already matches the factory layout.";
    }

    [RelayCommand(CanExecute = nameof(CanApply))]
    private void ApplyChanges()
    {
        Refresh();
        if (!CanApply() || DraftSnapshot() is not { } draft)
            return;

        var result = manager.ApplyIfCurrent(draft, baseline);
        if (result.Status == ConfigurationStatus.Success && result.Configuration is { } applied)
        {
            pendingSave = applied;
            LoadSnapshot(applied);
            Message = "Changes applied. Save to keep them after restart.";
            return;
        }
        else
        {
            HasConflict = !ReferenceEquals(manager.GetCurrent(), baseline);
            Message = ReportFailure(result);
        }
        Refresh();
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        if (!CanSave() || pendingSave is not { } snapshot)
            return;

        saving = true;
        Message = "Saving the applied configuration…";
        Refresh();
        try
        {
            var result = await Task.Run(() => manager.SaveIfCurrentAsync(snapshot, cancellationToken), cancellationToken);
            if (disposed)
                return;

            if (result.Status == ConfigurationStatus.Success)
            {
                pendingSave = null;
                reader?.MarkConfigurationSaved(snapshot);
                Message = IsDirty ? "Applied configuration saved. Draft edits are still unapplied. Restart Reader from Dashboard."
                    : "Configuration saved. Restart Reader from Dashboard to load it.";
            }
            else
                Message = ReportFailure(result);
            ObserveCurrent(manager.GetCurrent());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            Trace.TraceError(error.ToString());
            if (!disposed)
                Message = $"Could not save configuration: {error.Message}";
        }
        finally
        {
            saving = false;
            if (!disposed)
                Refresh();
        }
    }

    private static string ReportFailure(ConfigurationResult result) =>
        result.Diagnostics.FirstOrDefault() is { } diagnostic
            ? $"{result.Status}: {diagnostic.Message}" : $"Configuration operation failed ({result.Status}).";

    public bool BeginPointerEdit(EditableZone zone, ZoneEdges edges)
    {
        if (!CanAdd() || !zones.Contains(zone))
            return false;

        SelectedZone = zone;
        if (zone.GeometryError is not null)
        {
            Message = "Fix the selected zone’s numeric fields before dragging or resizing.";
            return false;
        }

        interaction = (zone, zone.Geometry, edges);
        RefreshCommands();
        return true;
    }

    public void UpdatePointerEdit(double dx, double dy)
    {
        if (interaction is not { } edit || !double.IsFinite(dx) || !double.IsFinite(dy))
            return;

        var next = edit.Edges == ZoneEdges.None ? ZoneEditorGeometry.Move(edit.Start, dx, dy)
            : ZoneEditorGeometry.Resize(edit.Start, edit.Edges, dx, dy);
        if (ZoneEditorGeometry.IsValid(next, edit.Start))
        {
            edit.Zone.UpdateGeometry(next);
            if (next != edit.Start && !IsDirty)
            {
                IsDirty = true;
                OnPropertyChanged(nameof(DraftStatus));
            }
        }
    }

    public void EndPointerEdit(bool commit)
    {
        if (interaction is not { } edit)
            return;

        interaction = null;
        if (!commit)
            edit.Zone.UpdateGeometry(edit.Start);
        DraftChanged();
    }

    private void OnConfigurationChanged(object? sender, PadXConfiguration ignored) =>
        dispatcher.Post(() =>
        {
            if (!disposed)
                ObserveCurrent(manager.GetCurrent());
        });

    private void ObserveCurrent(PadXConfiguration current)
    {
        if (ReferenceEquals(current, baseline))
            return;
        pendingSave = null;
        if (IsDirty || interaction is not null)
        {
            HasConflict = true;
            Message = "The active configuration changed. Reset Draft to load it before applying edits.";
            Refresh();
        }
        else
        {
            LoadSnapshot(current);
            Message = "Draft refreshed from the active configuration.";
        }
    }

    private void LoadSnapshot(PadXConfiguration snapshot)
    {
        var id = Profile?.Id == snapshot.DefaultProfile?.Id ? SelectedZone?.Geometry.Id : null;
        baseline = snapshot;
        if (!ReferenceEquals(pendingSave, snapshot))
            pendingSave = null;
        ReplaceDraft(Profile?.Zones ?? [], id);
        HasConflict = false;
        Refresh();
    }

    private void ReplaceDraft(IEnumerable<ZoneConfiguration> replacement, string? id)
    {
        foreach (var zone in zones)
            zone.DraftChanged -= DraftChanged;
        zones = new(replacement.Select(zone => new EditableZone(zone)));
        foreach (var zone in zones)
            zone.DraftChanged += DraftChanged;
        // Publish a complete collection before restoring the selection shared by the map and list.
        Zones = new(zones);
        OnPropertyChanged(nameof(Zones));
        selectedZone = zones.FirstOrDefault(zone => zone.Geometry.Id == id) ?? zones.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedZone));
    }

    private void AddDraftZone(EditableZone zone)
    {
        zone.DraftChanged += DraftChanged;
        zones.Add(zone);
    }

    private PadXConfiguration? DraftSnapshot() => Profile is { } profile
        ? baseline with { DefaultProfile = profile with { Zones = zones.Select(zone => zone.Snapshot()).ToArray() } } : null;

    private void DraftChanged()
    {
        if (!HasConflict)
            Message = null;
        Refresh();
    }

    private void Refresh()
    {
        var draft = DraftSnapshot();
        var inputErrors = zones.Select((zone, index) => (zone.GeometryError, index))
            .Where(item => item.GeometryError is not null)
            .Select(item => new ConfigurationError($"$.defaultProfile.zones[{item.index}].geometry", item.GeometryError!));
        Errors = draft is null ? [] : [.. inputErrors, .. manager.Validate(draft)];
        IsDirty = draft is not null && (zones.Any(zone => zone.GeometryError is not null) ||
            !draft.DefaultProfile.Zones.SequenceEqual(Profile!.Zones));

        OnPropertyChanged(nameof(ProfileLabel));
        OnPropertyChanged(nameof(HasZones));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(ActiveStatus));
        OnPropertyChanged(nameof(DraftStatus));
        OnPropertyChanged(nameof(SelectedZoneOverlaps));
        RefreshCommands();
    }

    private void RefreshCommands()
    {
        AddZoneCommand.NotifyCanExecuteChanged();
        DeleteZoneCommand.NotifyCanExecuteChanged();
        ResetDraftCommand.NotifyCanExecuteChanged();
        RestoreDefaultZonesCommand.NotifyCanExecuteChanged();
        ApplyChangesCommand.NotifyCanExecuteChanged();
        SaveChangesCommand.NotifyCanExecuteChanged();
    }

    public void Dispose()
    {
        disposed = true;
        manager.ConfigurationChanged -= OnConfigurationChanged;
        SaveChangesCommand.Cancel();
        foreach (var zone in zones)
            zone.DraftChanged -= DraftChanged;
    }
}
