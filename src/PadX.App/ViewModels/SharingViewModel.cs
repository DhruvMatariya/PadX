using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PadX.Core;
using PadX.Core.Configuration;
using PadX.App.Services;

namespace PadX.App.ViewModels;

internal interface ISharingDialogs
{
    string? PickFile(bool export);
    (string Name, string Description)? EditPreset(PresetInfo? existing);
    bool Confirm(string title, string message, string action);
}

internal sealed record ConfigurationPreview(string Source, string Counts, string Settings, string Warnings, string Details)
{
    internal static ConfigurationPreview Create(string source, PadXConfiguration config)
    {
        var profiles = config.ApplicationProfiles.Prepend(config.DefaultProfile).ToArray();
        var zones = profiles.SelectMany(p => p.Zones).ToArray();
        var bindings = zones.SelectMany(z => z.Bindings).ToArray();
        var g = config.Global;
        var counts = $"V2   ·   {profiles.Length - 1} app profiles   ·   {zones.Length} zones   ·   {bindings.Length} bindings";
        static string State(bool on) => on ? "on" : "off";
        var settings = $"Practice {State(g.StartInPracticeMode)}   ·   Fullscreen pause {State(g.PauseInFullscreen)}   ·   Cursor lock {State(g.CursorLock.Enabled)}\n" +
            $"Clipboard history {State(g.ClipboardHistoryEnabled)}   ·   Screenshot sound {State(g.ScreenshotSoundEnabled)}\n" +
            $"Feedback {State(g.Feedback.Enabled)} · {g.Feedback.Theme} · {g.Feedback.DurationMilliseconds} ms\n" +
            $"Reader auto-start {State(!g.DisableReaderAutoStart)}   ·   Start minimized {State(g.StartMinimized)}\n" +
            $"Sensitivity   ·   Volume {g.Sensitivity.Volume ?? SensitivityConfiguration.BuiltInDefault:G}   ·   Brightness {g.Sensitivity.Brightness ?? SensitivityConfiguration.BuiltInDefault:G}";
        var warnings = new List<string>();
        if (profiles.Length > 1)
            warnings.Add("App matches depend on installed apps. The first enabled match wins.");
        if (bindings.Any(b => b.Action.Shortcut != null))
            warnings.Add("Review shortcuts below. Enabled shortcuts send keys to the focused app on a gesture.");
        if (bindings.Any(b => b.Action.Type == ActionConfig.ClipboardType))
            warnings.Add(g.ClipboardHistoryEnabled ? "Clipboard gestures need Windows history access." : "Clipboard gestures are disabled globally.");
        if (bindings.Any(b => b.Gesture != GestureKind.Slide && b.Action.Type is "brightness" or "volume"))
            warnings.Add("Level assignments on non-slide gestures are stored only.");
        var details = new List<string>();
        foreach (var profile in profiles)
        {
            var rules = profile == config.DefaultProfile ? "default" : string.Join(", ", profile.ApplicationRules.Select(r => r.Identity));
            details.Add($"{profile.DisplayName} · {rules}{(profile.Enabled ? "" : " · disabled")}");
            foreach (var zone in profile.Zones)
            {
                details.Add($"  {zone.DisplayName}{(zone.Enabled ? "" : " · disabled")}");
                foreach (var binding in zone.Bindings)
                {
                    var direction = binding.Direction == GestureDirection.None ? "" : $" {binding.Direction}";
                    var action = binding.Action.Shortcut?.ToString() ?? binding.Action.Type;
                    if (binding.Action.Type == ActionConfig.ClipboardType)
                        action += (binding.Operation ?? GestureBinding.ClipboardDefault(binding.Direction)) == LevelOperation.Increase
                            ? " · next" : " · previous";
                    else if (binding.Operation != null)
                        action += $" · {binding.Operation}";
                    details.Add($"    {binding.Gesture}{direction} → {action}{(binding.Enabled ? "" : " · disabled")}");
                }
            }
        }
        return new(source, counts, settings, string.Join("\n", warnings), string.Join("\n", details));
    }
}

/// <summary>One review session. A preview pins the validated proposal and the original applied snapshot.</summary>
internal sealed partial class SharingViewModel(IPadXConfigurationManager manager, ConfigurationApplication application,
    PresetStore store, ISharingDialogs dialogs) : ObservableObject
{
    private PadXConfiguration? expected;
    private PadXConfiguration? proposal;
    [ObservableProperty] private IReadOnlyList<PresetInfo> presets = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPreset))] private PresetInfo? selected;
    public bool HasPreset => Selected != null;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Browsing), nameof(Reviewing))] private ConfigurationPreview? preview;
    public bool Browsing => Preview == null;
    public bool Reviewing => Preview != null;
    [ObservableProperty] private string? message;
    [ObservableProperty] private string? libraryWarning;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Available))] private bool busy;
    public bool Available => !Busy;

    private async Task RunAsync(Func<Task> operation)
    {
        if (Busy) return;
        Busy = true;
        Message = null;
        try { await operation(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or InvalidDataException or System.Text.Json.JsonException or NotSupportedException or InvalidOperationException
            or System.Runtime.InteropServices.COMException or System.ComponentModel.Win32Exception)
        {
            Message = ex.Message;
        }
        catch (OperationCanceledException) { Message = "Cancelled."; }
        finally { Busy = false; }
    }

    private async Task LoadLibraryAsync(Guid? select)
    {
        var list = await Task.Run(() => store.ListAsync());
        Presets = list.Items;
        Selected = Presets.FirstOrDefault(p => p.Id == select) ?? Presets.FirstOrDefault();
        LibraryWarning = list.Unreadable == 0 ? null : $"{list.Unreadable} unreadable preset files were skipped.";
    }

    [RelayCommand]
    private Task RefreshAsync() => RunAsync(() => LoadLibraryAsync(Selected?.Id));

    [RelayCommand]
    private Task SavePresetAsync() => EditAsync(null);

    [RelayCommand]
    private Task RenameAsync() => Selected == null ? Task.CompletedTask : EditAsync(Selected);

    private Task EditAsync(PresetInfo? existing) => RunAsync(async () =>
    {
        if (dialogs.EditPreset(existing) is not { } input) return;
        var item = await Task.Run(() => existing == null
            ? store.SaveAsync(input.Name, input.Description)
            : store.RenameAsync(existing, input.Name));
        await LoadLibraryAsync(item.Id);
        Message = existing == null ? "Applied configuration saved as a preset." : "Preset renamed.";
    });

    [RelayCommand]
    private Task DeleteAsync() => RunAsync(async () =>
    {
        if (Selected is not { } item || !dialogs.Confirm("Delete preset", $"Delete “{item.Name}”? Your active settings will stay unchanged.", "Delete"))
            return;
        await Task.Run(() => store.DeleteAsync(item));
        await LoadLibraryAsync(null);
        Message = "Preset deleted.";
    });

    [RelayCommand]
    private Task ReviewPresetAsync() => Selected is { } item
        ? ReviewAsync(item.Name, () => store.PreviewAsync(item)) : Task.CompletedTask;

    [RelayCommand]
    private Task DefaultsAsync() => ReviewAsync("Factory defaults", () =>
        Task.FromResult(new ConfigurationResult(ConfigurationStatus.Success, PadXConfiguration.CreateDefault(), [])));

    [RelayCommand]
    private Task ImportAsync() => RunAsync(async () =>
    {
        if (dialogs.PickFile(false) is not { } path) return;
        await LoadPreviewAsync(Path.GetFileName(path), () => manager.ImportAsync(PortablePath(path)));
    });

    private Task ReviewAsync(string name, Func<Task<ConfigurationResult>> read) =>
        RunAsync(() => LoadPreviewAsync(name, read));

    private async Task LoadPreviewAsync(string name, Func<Task<ConfigurationResult>> read)
    {
        ClearReview();
        var baseline = manager.GetCurrent();
        var result = await Task.Run(read);
        if (result is not { Status: ConfigurationStatus.Success, Configuration: { } config })
        {
            Message = Explain(result);
            return;
        }
        // Sign-in consent belongs to this installation, including when applying a local preset.
        config = config with { Global = config.Global with { StartWithWindows = baseline.Global.StartWithWindows } };
        var preview = await Task.Run(() => ConfigurationPreview.Create(name, config));
        expected = baseline;
        proposal = config;
        Preview = preview;
    }

    private static string Explain(ConfigurationResult result) =>
        string.Join("\n", result.Diagnostics.Take(3).Select(d => $"{d.JsonPath} · {d.Message}"));

    [RelayCommand]
    private Task ExportAsync() => RunAsync(async () =>
    {
        if (dialogs.PickFile(true) is not { } path) return;
        var destination = PortablePath(path);
        if (File.Exists(destination))
            throw new IOException("Choose a new filename. Existing files are protected.");
        var result = await Task.Run(() => manager.ExportAsync(destination));
        Message = result.Status == ConfigurationStatus.Success ? $"Exported {Path.GetFileName(path)}." : Explain(result);
    });

    private static string PortablePath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//") ||
            !string.Equals(Path.GetExtension(path), ".padx", StringComparison.OrdinalIgnoreCase) ||
            path[Path.GetPathRoot(path)!.Length..].Contains(':'))
            throw new InvalidDataException("Choose a local .padx file.");
        var full = Path.GetFullPath(path);
        if (File.Exists(full) && new FileInfo(full).LinkTarget != null)
            throw new InvalidDataException("Choose a regular .padx file instead of a link.");
        return full;
    }

    [RelayCommand]
    private Task ApplyAsync() => RunAsync(async () =>
    {
        if (expected == null || proposal == null || Preview == null) return;
        if (!dialogs.Confirm("Replace configuration", $"Apply and save “{Preview.Source}”? This replaces settings, profiles and zones. Windows sign-in registration stays local. Unapplied editor drafts may conflict. Startup changes take effect next launch.", "Apply and save"))
            return;
        var result = await application.ApplyAsync(proposal, expected, CancellationToken.None);
        Message = result.Message;
        if (result.Reader?.State == ReaderSyncState.Failed)
            Message += " PadX retries automatically. Restart Reader from Dashboard if this persists.";
        if (result.Desktop.Status is ConfigurationStatus.Success or ConfigurationStatus.Conflict)
            ClearReview();
    });

    [RelayCommand]
    private void CancelReview()
    {
        ClearReview();
        Message = "Review cancelled. Nothing was applied.";
    }

    private void ClearReview()
    {
        Preview = null;
        expected = proposal = null;
    }
}
