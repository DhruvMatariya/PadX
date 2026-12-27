using System.Collections.ObjectModel;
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
    private readonly ConfigurationApplication application;
    public ReaderControlsViewModel? Reader { get; }
    private ObservableCollection<EditableZone> zones = [];
    private PadXConfiguration baseline;
    private EditableZone? selectedZone;
    private (EditableZone Zone, Zone Start, ZoneEdges Edges)? interaction;
    private bool disposed;
    private bool saving;

    [ObservableProperty] private string? message;
    [ObservableProperty] private bool hasConflict;
    [ObservableProperty] private bool isDirty;
    [ObservableProperty] private IReadOnlyList<ConfigurationError> errors = [];

    public ZoneEditorViewModel(IPadXConfigurationManager manager, IUiDispatcher dispatcher,
        IZoneEditorConfirmation confirmation, ReaderControlsViewModel? reader = null,
        ConfigurationApplication? application = null)
    {
        this.manager = manager;
        this.dispatcher = dispatcher;
        this.confirmation = confirmation;
        Reader = reader;
        this.application = application ?? new(manager);
        Profiles = new(dispatcher, SwitchProfile);
        Zones = new(zones);
        baseline = manager.GetCurrent();
        manager.ConfigurationChanged += OnConfigurationChanged;
        LoadSnapshot(manager.GetCurrent());
    }

    public ReadOnlyObservableCollection<EditableZone> Zones { get; private set; }
    public event Action? PointerEditDiscarded;
    public ProfilePicker Profiles { get; }
    private string? draftProfileId;
    private ProfileConfiguration? Profile => ProfilePicker.Find(baseline, draftProfileId);
    public string ProfileLabel => Profile is { } profile
        ? ProfileOption.From(profile, profile.Id == baseline.DefaultProfile.Id).Label : "Profile unavailable";

    internal void FollowProfile(string? id)
    {
        if (!saving)
            ObserveCurrent(manager.GetCurrent());
        if (!IsDirty && !HasConflict && interaction is null && !saving)
            Profiles.SelectedId = id;
    }

    private bool SwitchProfile(string id)
    {
        if (saving || ((IsDirty || interaction is not null) &&
            !confirmation.Confirm("Switch profiles", "Discard the unapplied zone edits and switch profiles?")))
            return false;
        var current = manager.GetCurrent();
        if (ProfilePicker.Find(current, id) is null)
        {
            ObserveCurrent(current);
            return false;
        }
        DiscardPointerEdit();
        LoadSnapshot(current, id);
        Message = null;
        return true;
    }
    public bool HasZones => zones.Count > 0;
    public bool CanEdit => Profile is not null && !saving;
    public string ActiveStatus => saving ? "Saving and synchronizing…" : "Active configuration loaded";
    public string DraftStatus => HasConflict ? "Draft conflicts with newer configuration"
        : IsDirty ? "Unsaved changes" : "Saved";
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
    private bool CanLoadActiveLayout() => !saving && (IsDirty || HasConflict || interaction is not null);
    private bool CanRestoreZones() => CanAdd() && !HasConflict;
    private bool CanApply() => CanAdd() && IsDirty && !HasConflict && Errors.Count == 0;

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
        if (geometry is null)
        {
            Message = "The touchpad is full. Resize or remove a zone to make space.";
            return;
        }
        var added = CreateEditable(new(geometry, $"Zone {number}", []));
        AddDraftZone(added);
        SelectedZone = added;
        Message = null;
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

    [RelayCommand(CanExecute = nameof(CanLoadActiveLayout))]
    private void LoadActiveLayout()
    {
        if (!CanLoadActiveLayout() || ((IsDirty || interaction is not null) &&
            !confirmation.Confirm("Load active layout", "Discard your draft edits and load the active configuration?")))
            return;

        DiscardPointerEdit();
        LoadSnapshot(manager.GetCurrent());
        Message = "Draft reset to the active configuration.";
    }

    private void DiscardPointerEdit()
    {
        if (interaction is null)
            return;
        interaction = null;
        PointerEditDiscarded?.Invoke();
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
    private async Task ApplyChangesAsync(CancellationToken cancellationToken)
    {
        Refresh();
        if (!CanApply() || DraftSnapshot() is not { } draft)
            return;

        saving = true;
        Refresh();
        try
        {
            var result = await application.ApplyAsync(draft, baseline, cancellationToken);
            if (disposed)
                return;
            if (result.Desktop is { Status: ConfigurationStatus.Success, Configuration: { } applied })
                LoadSnapshot(applied);
            ObserveCurrent(manager.GetCurrent());
            Message = result.Message;
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!disposed)
                Message = $"Could not apply zones: {error.Message}";
        }
        finally
        {
            saving = false;
            if (!disposed)
                Refresh();
        }
    }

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
            next = edit.Zone.Constrain(next);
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
            if (!disposed && !saving)
                ObserveCurrent(manager.GetCurrent());
        });

    private void ObserveCurrent(PadXConfiguration current)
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
                Refresh();
                return;
            }
            LoadSnapshot(current, current.DefaultProfile.Id);
            Message = "Profile removed. Editing the default profile.";
            return;
        }
        if (IsDirty || interaction is not null)
        {
            Profiles.Load(current, draftProfileId!);
            HasConflict = true;
            Message = "The active configuration changed. Load the active layout before applying edits.";
            Refresh();
        }
        else
        {
            LoadSnapshot(current);
            Message = "Draft refreshed from the active configuration.";
        }
    }

    private void LoadSnapshot(PadXConfiguration snapshot, string? profileId = null)
    {
        var profile = ProfilePicker.Find(snapshot, profileId ?? Profiles.SelectedId) ?? snapshot.DefaultProfile;
        var zoneId = Profiles.SelectedId == profile.Id ? SelectedZone?.Geometry.Id : null;
        baseline = snapshot;
        draftProfileId = profile.Id;
        Profiles.Load(snapshot, profile.Id);
        ReplaceDraft(profile.Zones, zoneId);
        HasConflict = false;
        Refresh();
    }

    private void ReplaceDraft(IEnumerable<ZoneConfiguration> replacement, string? id)
    {
        foreach (var zone in zones)
            zone.DraftChanged -= DraftChanged;
        zones = new(replacement.Select(CreateEditable));
        foreach (var zone in zones)
            zone.DraftChanged += DraftChanged;
        // Publish a complete collection before restoring the selection shared by the map and list.
        Zones = new(zones);
        OnPropertyChanged(nameof(Zones));
        selectedZone = zones.FirstOrDefault(zone => zone.Geometry.Id == id) ?? zones.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedZone));
    }

    private EditableZone CreateEditable(ZoneConfiguration source) =>
        new(source, () => zones.Where(z => z.Geometry.Id != source.Geometry.Id).Select(z => z.Geometry));

    private void AddDraftZone(EditableZone zone)
    {
        zone.DraftChanged += DraftChanged;
        zones.Add(zone);
    }

    private PadXConfiguration? DraftSnapshot() => Profile is { } profile
        ? ProfilePicker.Replace(baseline, profile with { Zones = zones.Select(zone => zone.Snapshot()).ToArray() }) : null;

    private void DraftChanged()
    {
        if (!HasConflict)
            Message = null;
        Refresh();
    }

    private void Refresh()
    {
        var draft = DraftSnapshot();
        var path = ProfilePicker.Path(baseline, draftProfileId);
        var inputErrors = zones.Select((zone, index) => (zone.GeometryError, index))
            .Where(item => item.GeometryError is not null)
            .Select(item => new ConfigurationError($"{path}.zones[{item.index}].geometry", item.GeometryError!));
        Errors = draft is null ? [] : [.. inputErrors, .. manager.Validate(draft)];
        IsDirty = draft is not null && (zones.Any(zone => zone.GeometryError is not null) ||
            !zones.Select(zone => zone.Snapshot()).SequenceEqual(Profile!.Zones));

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
        LoadActiveLayoutCommand.NotifyCanExecuteChanged();
        RestoreDefaultZonesCommand.NotifyCanExecuteChanged();
        ApplyChangesCommand.NotifyCanExecuteChanged();
    }

    public void Dispose()
    {
        disposed = true;
        manager.ConfigurationChanged -= OnConfigurationChanged;
        ApplyChangesCommand.Cancel();
        foreach (var zone in zones)
            zone.DraftChanged -= DraftChanged;
    }
}
