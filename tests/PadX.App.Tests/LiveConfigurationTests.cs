using System.Threading.Channels;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using PadX.App.Navigation;
using PadX.App.Services;
using PadX.App.ViewModels;
using PadX.Core;
using PadX.Core.Configuration;
using Xunit;

namespace PadX.App.Tests;

public sealed class LiveConfigurationTests
{
    [Fact]
    public async Task ApplyAcknowledgesTheSavedRevisionAndLeavesTheContactAlreadyDownOnItsOldAssignment()
    {
        await using var fixture = new Fixture();
        await fixture.Process.StartAsync();
        var editor = fixture.Editor;
        var child = fixture.Child!;
        child.Frame(0, .60);
        Pick(editor, GestureDirection.Up).Action = editor.Actions.Single(action => action.Id == "volume");
        await editor.ApplyChangesCommand.ExecuteAsync(null);

        var saved = Assert.IsType<PadXConfiguration>((await fixture.Storage.LoadAsync()).Configuration);
        Assert.Equal("volume", saved.DefaultProfile.Zones[0].FindBinding(GestureKind.Slide, GestureDirection.Up)?.Action.Type);
        Assert.Equal(ConfigurationRevision.Compute(saved), fixture.Process.Status.LoadedRevision);
        Assert.Equal("Reader is synchronized.", fixture.Controls.SyncStatus);
        Assert.Equal(1, fixture.Launches);
        Assert.Equal(1, child.Reloads);

        child.Frame(20, .55);
        child.Frame(40, .52);
        child.Frame(60, .52, down: false);
        Assert.Equal("brightness", await fixture.NextWrite());
        child.Slide(120, -.05);
        Assert.Equal("volume", await fixture.NextWrite());
        child.Slide(240, .05);
        Assert.Equal("brightness", await fixture.NextWrite());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExplicitlyUnassignedAndDisabledDirectionsRemainBlockedAfterLiveApply(bool disabled)
    {
        await using var fixture = new Fixture();
        await fixture.Process.StartAsync();
        var row = Pick(fixture.Editor, GestureDirection.Up);
        if (disabled)
        {
            row.Action = fixture.Editor.Actions.Single(option => option.Id == "volume");
            row.Enabled = false;
        }
        else
            row.ClearAssignmentCommand.Execute(null);
        Pick(fixture.Editor, GestureDirection.Down).Action = fixture.Editor.Actions.Single(option => option.Id == "volume");
        await fixture.Editor.ApplyChangesCommand.ExecuteAsync(null);
        fixture.Child!.Slide(0, -.05);
        fixture.Child.Slide(120, .05);
        Assert.Equal("volume", await fixture.NextWrite());
        Assert.False(fixture.Writes.Reader.TryRead(out _));
        Assert.Equal(1, fixture.Launches);
    }

    [Fact]
    public async Task ResetSelectedRestoresTheFactoryActionWithoutApplyingOtherDraftEdits()
    {
        await using var fixture = new Fixture();
        await fixture.Process.StartAsync();
        var editor = fixture.Editor;
        var volume = editor.Actions.Single(option => option.Id == "volume");
        Pick(editor, GestureDirection.None).Action = volume;
        Pick(editor, GestureDirection.Up).Action = volume;
        await editor.ApplyChangesCommand.ExecuteAsync(null);
        var before = fixture.Manager.GetCurrent();
        editor.Preview.SelectedZone = editor.Preview.Zones[1];
        Pick(editor, GestureDirection.None).Minimum = "19";
        editor.Preview.SelectedZone = editor.Preview.Zones[0];
        editor.SelectedBinding = Pick(editor, GestureDirection.Up);
        await editor.ResetBindingCommand.ExecuteAsync(null);

        var saved = Assert.IsType<PadXConfiguration>((await fixture.Storage.LoadAsync()).Configuration);
        Assert.Equal("brightness", saved.DefaultProfile.Zones[0].FindBinding(GestureKind.Slide, GestureDirection.Up)?.Action.Type);
        Assert.Equal("volume", saved.DefaultProfile.Zones[0].FindBinding(GestureKind.Slide, GestureDirection.Down)?.Action.Type);
        Assert.Equal(before.Global, saved.Global);
        Assert.Equal(before.DefaultProfile.Zones[1].Bindings, saved.DefaultProfile.Zones[1].Bindings);
        Assert.True(editor.IsDirty);
        editor.Preview.SelectedZone = editor.Preview.Zones[1];
        Assert.Equal("19", Pick(editor, GestureDirection.None).Minimum);
        Assert.Equal(1, fixture.Launches);
        fixture.Child!.Slide(0, -.05);
        Assert.Equal("brightness", await fixture.NextWrite());
    }

    [Fact]
    public async Task InvalidDraftAndMismatchedDiskRevisionDoNotActivate()
    {
        await using var fixture = new Fixture();
        await fixture.Process.StartAsync();
        var original = fixture.Manager.GetCurrent();
        var invalid = original with { Global = original.Global with { Sensitivity = new(-1, null) } };
        var result = await fixture.Application.ApplyAsync(invalid, original, CancellationToken.None);

        Assert.Equal(ConfigurationStatus.InvalidConfiguration, result.Desktop.Status);
        Assert.Same(original, fixture.Manager.GetCurrent());
        Assert.Equal(ConfigurationStatus.NotFound, (await fixture.Storage.LoadAsync()).Status);
        Assert.Equal(0, fixture.Child!.Reloads);
        Assert.Equal("INVALID", await fixture.Child.ReloadAsync(new string('0', 64), CancellationToken.None));
        var different = original with { Global = original.Global with { StartMinimized = true } };
        Assert.Equal(ConfigurationStatus.Success, (await fixture.Storage.SaveAsync(different)).Status);
        Assert.Equal("MISMATCH", await fixture.Child.ReloadAsync(ConfigurationRevision.Compute(original), CancellationToken.None));
        Assert.Equal(ConfigurationRevision.Compute(original), fixture.Child.LoadedRevision);
    }

    [Fact]
    public async Task RetryAndReconnectUseThePersistedRevisionAfterSynchronizationFailure()
    {
        await using var fixture = new Fixture();
        await fixture.Process.StartAsync();
        fixture.Child!.RejectReload = true;
        Pick(fixture.Editor, GestureDirection.Up).Action = fixture.Editor.Actions.Single(option => option.Id == "volume");
        await fixture.Editor.ApplyChangesCommand.ExecuteAsync(null);

        Assert.Contains("not synchronized", fixture.Editor.Message);
        var saved = Assert.IsType<PadXConfiguration>((await fixture.Storage.LoadAsync()).Configuration);
        var revision = ConfigurationRevision.Compute(saved);
        Assert.NotEqual(revision, fixture.Process.Status.LoadedRevision);
        fixture.Child.RejectReload = false;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        while (fixture.Process.Status.LoadedRevision != revision)
            await Task.Delay(25, deadline.Token);
        Assert.Equal(revision, fixture.Process.Status.LoadedRevision);

        await fixture.Process.StopAsync();
        Pick(fixture.Editor, GestureDirection.Up).ClearAssignmentCommand.Execute(null);
        await fixture.Editor.ApplyChangesCommand.ExecuteAsync(null);
        Assert.Contains("when it starts", fixture.Editor.Message);
        await fixture.Process.StartAsync();
        Assert.Equal(fixture.Application.SavedRevision, fixture.Process.Status.LoadedRevision);
        Assert.Equal(2, fixture.Launches);
    }

    [Fact]
    public async Task ReaderExitBeforeAcknowledgementKeepsSavedSettingsForTheNextStart()
    {
        await using var fixture = new Fixture();
        await fixture.Process.StartAsync();
        fixture.Child!.ExitDuringReload = true;
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Process.StatusChanged += (_, status) =>
        {
            if (status.State == ReaderState.Failed)
                failed.TrySetResult();
        };
        Pick(fixture.Editor, GestureDirection.Up).ClearAssignmentCommand.Execute(null);

        await fixture.Editor.ApplyChangesCommand.ExecuteAsync(null);
        await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains("exited", fixture.Editor.Message);
        Assert.Equal(ConfigurationStatus.Success, (await fixture.Storage.LoadAsync()).Status);
        await fixture.Process.StartAsync();
        Assert.Equal(fixture.Application.SavedRevision, fixture.Process.Status.LoadedRevision);
        Assert.Equal(2, fixture.Launches);
    }

    [Fact]
    public void ProtocolRejectsMalformedOrUnversionedMessagesAndCorrelatesAcknowledgements()
    {
        var id = Guid.NewGuid();
        var revision = ConfigurationRevision.Compute(PadXConfiguration.CreateDefault());
        var request = ReaderConfigurationProtocol.Reload(id, revision);
        Assert.True(ReaderConfigurationProtocol.TryReadReload(request, out var requestId, out var supplied));
        Assert.Equal((id, revision), (requestId, supplied));
        Assert.False(ReaderConfigurationProtocol.TryReadReload(request.Replace("/1", "/2"), out _, out _));
        Assert.False(ReaderConfigurationProtocol.TryReadReload(request + " 1", out _, out _));
        Assert.True(ReaderConfigurationProtocol.TryReadReply(ReaderConfigurationProtocol.Reply(id, revision, "OK"),
            out var replyId, out var activated, out var code));
        Assert.Equal((id, revision, "OK"), (replyId, activated, code));
        Assert.False(ReaderConfigurationProtocol.TryReadReply(ReaderConfigurationProtocol.Reply(id, revision, "OTHER"),
            out _, out _, out _));
    }

    [Fact]
    public async Task ProfilesAndTheirAssignmentsPersistAndActivateThroughTheSameReaderRevision()
    {
        await using var fixture = new Fixture();
        await fixture.Process.StartAsync();
        var child = fixture.Child!;
        child.Foreground = "EDITOR.EXE";
        child.Frame(0, .60);
        var profileId = await AddProfile(fixture.Profiles, "Editor", "editor.exe");
        var editor = fixture.Editor;
        editor.Profiles.SelectedId = profileId;
        Pick(editor, GestureDirection.Up).Action = editor.Actions.Single(option => option.Id == "volume");
        await editor.ApplyChangesCommand.ExecuteAsync(null);

        var saved = Assert.IsType<PadXConfiguration>((await fixture.Storage.LoadAsync()).Configuration);
        Assert.Equal(profileId, Assert.Single(saved.ApplicationProfiles).Id);
        Assert.Equal("editor.exe", Assert.Single(saved.ApplicationProfiles[0].ApplicationRules).ProcessName);
        Assert.Equal("volume", saved.ApplicationProfiles[0].Zones[0]
            .FindBinding(GestureKind.Slide, GestureDirection.Up)?.Action.Type);
        Assert.Equal("brightness", saved.DefaultProfile.Zones[0]
            .FindBinding(GestureKind.Slide, GestureDirection.Up)?.Action.Type);
        Assert.Equal(2, child.Reloads);
        Assert.Equal(1, fixture.Launches);
        Assert.Equal(ConfigurationRevision.Compute(saved), fixture.Process.Status.LoadedRevision);

        child.Frame(20, .55);
        child.Frame(40, .52);
        child.Frame(60, .52, down: false);
        Assert.Equal("brightness", await fixture.NextWrite());
        child.Slide(120, -.05);
        Assert.Equal("volume", await fixture.NextWrite());
        child.Slide(240, .05);
        Assert.Equal("brightness", await fixture.NextWrite());

        await fixture.Process.StopAsync();
        await fixture.Process.StartAsync();
        Assert.Equal(ConfigurationRevision.Compute(saved), fixture.Process.Status.LoadedRevision);
        fixture.Child!.Foreground = "editor.exe";
        fixture.Child.Slide(360, -.05);
        Assert.Equal("volume", await fixture.NextWrite());

        var exportPath = Path.Combine(fixture.DirectoryPath, "export.json");
        Assert.Equal(ConfigurationStatus.Success, (await fixture.Storage.ExportAsync(saved, exportPath)).Status);
        Assert.Equal(ConfigurationRevision.Compute(saved),
            ConfigurationRevision.Compute(Assert.IsType<PadXConfiguration>((await fixture.Storage.ImportAsync(exportPath)).Configuration)));
    }

    [Fact]
    public async Task ProfileManagerProtectsFallbackAndPreservesUnrelatedProfilesDuringLifecycleEdits()
    {
        await using var fixture = new Fixture();
        var page = fixture.Profiles;
        var fallback = fixture.Manager.GetCurrent().DefaultProfile;
        Assert.True(page.IsFallback);
        Assert.False(page.DeleteProfileCommand.CanExecute(null));
        page.DisplayName = "Attempted rename";
        page.Enabled = false;
        Assert.Equal(fallback.DisplayName, page.DisplayName);
        Assert.True(page.Enabled);

        var editorId = await AddProfile(page, "Editor", "editor.exe");
        var otherId = await AddProfile(page, "Word", "WINWORD.EXE");
        var before = fixture.Manager.GetCurrent();
        page.SelectedProfile = page.Profiles.Single(item => item.Profile.Id == editorId);
        page.DisplayName = "Code editor";
        page.Enabled = false;
        page.RuleText = "code.exe";
        page.AddRuleCommand.Execute(null);
        page.RemoveRuleCommand.Execute(page.Rules.Single(rule => rule.ProcessName == "editor.exe"));
        await page.ApplyChangesCommand.ExecuteAsync(null);

        var renamed = fixture.Manager.GetCurrent();
        var updated = renamed.ApplicationProfiles[0];
        Assert.Equal(editorId, updated.Id);
        Assert.Equal("Code editor", updated.DisplayName);
        Assert.False(updated.Enabled);
        Assert.Equal("code.exe", Assert.Single(updated.ApplicationRules).ProcessName);
        Assert.Equal(fallback.Id, ApplicationProfileResolver.Resolve(renamed, "code.exe").Id);
        Assert.Equal(before.ApplicationProfiles[1].Id, otherId);

        fixture.Confirmation.Accept = false;
        await page.DeleteProfileCommand.ExecuteAsync(null);
        Assert.False(page.IsDirty);
        fixture.Confirmation.Accept = true;
        await page.DeleteProfileCommand.ExecuteAsync(null);
        Assert.True(page.IsFallback);
        Assert.Single(fixture.Manager.GetCurrent().ApplicationProfiles);
        Assert.False(page.IsDirty);
        Assert.Single((await fixture.Storage.LoadAsync()).Configuration!.ApplicationProfiles);

        var after = fixture.Manager.GetCurrent();
        var expected = before with { ApplicationProfiles = [before.ApplicationProfiles[1]] };
        Assert.Equal(ConfigurationRevision.Compute(expected), ConfigurationRevision.Compute(after));
    }

    [Theory]
    [InlineData("")]
    [InlineData("C:/apps/editor.exe")]
    [InlineData("*.exe")]
    [InlineData("editor")]
    [InlineData(".exe")]
    public async Task InvalidExecutableDraftNeverWritesOrActivates(string name)
    {
        await using var fixture = new Fixture();
        await fixture.Process.StartAsync();
        var initial = fixture.Manager.GetCurrent();
        var page = fixture.Profiles;
        page.CreateProfileCommand.Execute(null);
        page.RuleText = name;
        page.AddRuleCommand.Execute(null);
        Assert.Empty(page.Rules);
        Assert.NotEmpty(page.Errors);
        Assert.False(page.ApplyChangesCommand.CanExecute(null));
        await page.ApplyChangesCommand.ExecuteAsync(null);
        Assert.Same(initial, fixture.Manager.GetCurrent());
        Assert.Equal(ConfigurationStatus.NotFound, (await fixture.Storage.LoadAsync()).Status);
        Assert.Equal(0, fixture.Child!.Reloads);
    }

    [Fact]
    public async Task DuplicateRulesAreRejectedAndImportedDuplicatesShowTheWinner()
    {
        await using var fixture = new Fixture();
        var first = await AddProfile(fixture.Profiles, "Editor", "editor.exe");
        var second = await AddProfile(fixture.Profiles, "Notes", "notes.exe");
        var page = fixture.Profiles;
        page.RuleText = "EDITOR.exe";
        page.AddRuleCommand.Execute(null);
        Assert.Contains("Editor", page.RuleError);
        Assert.Single(page.Rules);
        page.RuleText = "";

        var current = fixture.Manager.GetCurrent();
        var imported = current with
        {
            ApplicationProfiles = [current.ApplicationProfiles[0],
                current.ApplicationProfiles[1] with { ApplicationRules = [new("EDITOR.EXE")] }]
        };
        Assert.Equal(ConfigurationStatus.Success, fixture.Manager.Apply(imported).Status);
        Assert.Equal(second, page.SelectedId);
        Assert.Contains("Editor wins", page.MatchOrderNotice);
        Assert.Equal(first, ApplicationProfileResolver.Resolve(imported, "editor.exe").Id);
    }

    [Fact]
    public async Task ProfileDraftsSwitchWithConfirmationAndKeepLayoutsAndFactoryResetsScoped()
    {
        await using var fixture = new Fixture();
        var editorId = await AddProfile(fixture.Profiles, "Editor", "editor.exe");
        var otherId = await AddProfile(fixture.Profiles, "Notes", "notes.exe");
        var zones = fixture.Zones;
        zones.Profiles.SelectedId = editorId;
        zones.Zones[0].Name = "Editor edge";
        await zones.ApplyChangesCommand.ExecuteAsync(null);

        zones.Zones[0].Name = "Unapplied";
        fixture.Confirmation.Accept = false;
        zones.Profiles.SelectedId = otherId;
        Assert.Equal(editorId, zones.Profiles.SelectedId);
        Assert.Equal("Unapplied", zones.Zones[0].Name);
        fixture.Confirmation.Accept = true;
        zones.Profiles.SelectedId = otherId;
        Assert.Equal("Left edge", zones.Zones[0].Name);
        zones.Profiles.SelectedId = editorId;
        Assert.Equal("Editor edge", zones.Zones[0].Name);

        var editor = fixture.Editor;
        editor.Profiles.SelectedId = editorId;
        Pick(editor, GestureDirection.Up).Action = editor.Actions.Single(option => option.Id == "volume");
        fixture.Confirmation.Accept = false;
        editor.Profiles.SelectedId = otherId;
        Assert.Equal(editorId, editor.Profiles.SelectedId);
        await editor.ApplyChangesCommand.ExecuteAsync(null);

        fixture.Confirmation.Accept = true;
        editor.SelectedBinding = Pick(editor, GestureDirection.Up);
        await editor.ResetBindingCommand.ExecuteAsync(null);
        editor.Profiles.SelectedId = otherId;
        Assert.Equal("Left edge", editor.Preview.SelectedZone!.Name);
        zones.Profiles.SelectedId = fixture.Manager.GetCurrent().DefaultProfile.Id;
        zones.Zones[0].Name = "Fallback edge";
        await zones.ApplyChangesCommand.ExecuteAsync(null);

        var applied = fixture.Manager.GetCurrent();
        Assert.Equal("Fallback edge", applied.DefaultProfile.Zones[0].DisplayName);
        Assert.Equal("Editor edge", applied.ApplicationProfiles[0].Zones[0].DisplayName);
        Assert.Equal("Left edge", applied.ApplicationProfiles[1].Zones[0].DisplayName);
        Assert.Equal("brightness", applied.ApplicationProfiles[0].Zones[0]
            .FindBinding(GestureKind.Slide, GestureDirection.Up)?.Action.Type);
        Assert.Equal("brightness", applied.ApplicationProfiles[1].Zones[0]
            .FindBinding(GestureKind.Slide, GestureDirection.Up)?.Action.Type);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SidebarShowsSavedZoneAndPreservesPendingGestures(bool appProfile)
    {
        await using var fixture = new Fixture();
        var dispatcher = new InlineDispatcher();
        using var dashboard = new DashboardViewModel(fixture.Manager, dispatcher);
        using var settings = new SettingsViewModel(fixture.Manager, dispatcher, fixture.Confirmation);
        var navigation = new ShellNavigation(dashboard, fixture.Zones, fixture.Editor, fixture.Profiles, settings);
        if (appProfile)
        {
            navigation.Selected = navigation.Destinations[3];
            await AddProfile(fixture.Profiles, "WhatsApp", "WhatsApp.exe");
        }
        navigation.Selected = navigation.Destinations[2];
        Pick(fixture.Editor, GestureDirection.Up).Action = fixture.Editor.Actions.Single(a => a.Id == "volume");
        navigation.Selected = navigation.Destinations[1];
        fixture.Zones.AddZoneCommand.Execute(null);
        var id = fixture.Zones.SelectedZone!.Geometry.Id;
        await fixture.Zones.ApplyChangesCommand.ExecuteAsync(null);
        navigation.Selected = navigation.Destinations[2];
        var editor = fixture.Editor;
        Assert.False(editor.HasConflict);
        Assert.Equal(id, editor.Preview.SelectedZone?.Geometry.Id);
        Assert.Equal(3, editor.Preview.Zones.Count);
        editor.Preview.SelectedZone = editor.Preview.Zones[0];
        Assert.Equal("volume", Pick(editor, GestureDirection.Up).Action?.Id);
        await editor.ApplyChangesCommand.ExecuteAsync(null);
        var saved = (await fixture.Storage.LoadAsync()).Configuration!;
        var resolved = ApplicationProfileResolver.Resolve(saved, "whatsapp.exe");
        Assert.Equal(appProfile ? "WhatsApp" : saved.DefaultProfile.DisplayName, resolved.DisplayName);
        Assert.Equal(3, resolved.Zones.Count);
        Assert.Equal("volume", resolved.Zones[0].FindBinding(GestureKind.Slide, GestureDirection.Up)?.Action.Type);
    }

    [Fact]
    public async Task NavigationCarriesSavedSelectionWhilePreservingAnEditorsExistingDraft()
    {
        await using var fixture = new Fixture();
        var first = await AddProfile(fixture.Profiles, "Editor", "editor.exe");
        var second = await AddProfile(fixture.Profiles, "Notes", "notes.exe");
        var dispatcher = new InlineDispatcher();
        using var dashboard = new DashboardViewModel(fixture.Manager, dispatcher);
        using var settings = new SettingsViewModel(fixture.Manager, dispatcher, fixture.Confirmation);
        var navigation = new ShellNavigation(dashboard, fixture.Zones, fixture.Editor, fixture.Profiles, settings);
        await dashboard.InitializeAsync(CancellationToken.None);

        navigation.Selected = navigation.Destinations[3];
        Assert.Equal(second, fixture.Profiles.SelectedId);
        navigation.Selected = navigation.Destinations[1];
        Assert.Equal(second, fixture.Zones.Profiles.SelectedId);
        fixture.Zones.Zones[0].Name = "Keep this draft";
        navigation.Selected = navigation.Destinations[2];
        Assert.Equal(second, fixture.Editor.Profiles.SelectedId);
        fixture.Editor.Profiles.SelectedId = first;
        navigation.Selected = navigation.Destinations[1];
        Assert.Equal(second, fixture.Zones.Profiles.SelectedId);
        Assert.Equal("Keep this draft", fixture.Zones.Zones[0].Name);
        Assert.Equal("Left edge", dashboard.Preview.Zones[0].Name);
    }

    [Fact]
    public async Task LiveOperationChangeTakesEffectOnlyOnNextLandingAndSurvivesExport()
    {
        await using var fixture = new Fixture();
        await fixture.Process.StartAsync();
        var editor = fixture.Editor;
        var up = Pick(editor, GestureDirection.Up);
        up.Action = editor.Actions.Single(action => action.Id == "brightness");
        Assert.True(up.ShowOperation);
        Assert.False(Pick(editor, GestureDirection.None).ShowOperation);
        var child = fixture.Child!;
        child.Frame(0, .6);
        up.Operation = LevelOperation.Decrease;
        await editor.ApplyChangesCommand.ExecuteAsync(null);
        child.Frame(20, .55);
        child.Frame(40, .53);
        child.Frame(60, .53, false);
        Assert.True(await fixture.Levels.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)) > 50);
        child.Slide(120, -.05);
        Assert.True(await fixture.Levels.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)) < 50);
        Assert.Equal(1, fixture.Launches);
        Assert.Equal(fixture.Application.SavedRevision, fixture.Process.Status.LoadedRevision);
        var path = Path.Combine(fixture.DirectoryPath, "operations.json");
        await fixture.Storage.ExportAsync(fixture.Manager.GetCurrent(), path);
        var saved = (await fixture.Storage.ImportAsync(path)).Configuration!;
        Assert.Equal(LevelOperation.Decrease, saved.DefaultProfile.Zones[0].FindBinding(GestureKind.Slide, GestureDirection.Up)?.Operation);
        Assert.Null(saved.DefaultProfile.Zones[0].FindBinding(GestureKind.Slide, GestureDirection.Down)?.Operation);
    }

    [Fact]
    public async Task PickerSearchRefreshBrowseAndDuplicateChecksShareProfileRules()
    {
        await using var fixture = new Fixture();
        var discovery = new Discovery();
        using var page = new ApplicationProfilesViewModel(fixture.Manager, new InlineDispatcher(), new Approve(),
            fixture.Application, fixture.Controls, discovery);
        Assert.False(page.ShowProfileStatus);
        page.CreateProfileCommand.Execute(null);
        Assert.Contains("failed", page.DiscoveryError);
        await page.RefreshApplicationsCommand.ExecuteAsync(null);
        Assert.Null(page.DiscoveryError);
        page.Search = "STUDIO";
        page.SelectedApplication = Assert.Single(page.Results);
        page.ClearSelectionCommand.Execute(null);
        Assert.False(page.AssignApplicationCommand.CanExecute(null));
        page.Search = "code.EXE";
        page.SelectedApplication = Assert.Single(page.Results);
        var selectedIcon = page.SelectedApplication.Icon;
        page.AssignApplicationCommand.Execute(null);
        Assert.Same(selectedIcon, Assert.Single(page.AssignedApps).Icon);
        page.BrowseApplicationCommand.Execute(null);
        Assert.NotNull(page.AssignedApps.Last().Icon);
        Assert.Equal(new[] { "Code.exe", "notes.exe" }, page.Rules.Select(rule => rule.ProcessName));
        Assert.True(page.ShowProfileStatus);
        await page.ApplyChangesCommand.ExecuteAsync(null);
        Assert.False(page.ShowProfileStatus);
        page.CreateProfileCommand.Execute(null);
        page.BrowseApplicationCommand.Execute(null);
        Assert.Empty(page.Rules);
        Assert.Contains("already listed", page.RuleError);
        page.Search = "nonexistent";
        Assert.Empty(page.Results);
        page.ClearSearchCommand.Execute(null);
        Assert.Single(page.Results);
    }

    private sealed class Discovery : IApplicationDiscovery
    {
        private int attempts;
        public Task<IReadOnlyList<DiscoveredApplication>> DiscoverAsync(CancellationToken token)
        {
            if (++attempts == 1)
                throw new IOException("Unavailable");
            return Task.FromResult<IReadOnlyList<DiscoveredApplication>>(
                [new("Visual Studio Code", "Code.exe", "Code.exe", "Start Menu", new object())]);
        }

        public DiscoveredApplication Browse() => new("Notes", "notes.exe", "notes.exe", "Browse", new object());
    }

    [Fact]
    public void CatalogCombinesBothStartMenusAndSkipsBrokenOrInaccessibleTargets()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var candidates = new List<ApplicationCandidate>();
            foreach (var source in new[] { "user", "common" })
            {
                var folder = root.CreateSubdirectory(source);
                var nested = folder.CreateSubdirectory("tools");
                File.WriteAllText(Path.Combine(nested.FullName, "Editor.lnk"), "");
                ApplicationCatalog.AddShortcuts(candidates, folder.FullName, source, CancellationToken.None);
            }
            candidates.Add(new(Path.Combine(root.FullName, "user", "CODE.EXE"), "registration"));
            candidates.Add(new("missing", "broken"));
            candidates.Add(new("protected", "denied"));
            var results = ApplicationCatalog.Collect(candidates, item => item.Source switch
            {
                "broken" => null,
                "denied" => throw new UnauthorizedAccessException(),
                "registration" => item.Path,
                _ => Path.Combine(root.FullName, item.Source, "Code.exe")
            }, _ => null, CancellationToken.None);
            Assert.Equal(2, results.Count);
            Assert.Contains(results, app => app.Source == "user");
            Assert.Contains(results, app => app.Source == "common");
        }
        finally { root.Delete(true); }
    }

    private static async Task<string> AddProfile(ApplicationProfilesViewModel page, string name, string rule)
    {
        page.CreateProfileCommand.Execute(null);
        var id = Assert.IsType<string>(page.SelectedId);
        page.DisplayName = name;
        page.RuleText = rule;
        page.AddRuleCommand.Execute(null);
        Assert.True(page.ApplyChangesCommand.CanExecute(null));
        await page.ApplyChangesCommand.ExecuteAsync(null);
        Assert.False(page.IsDirty);
        return id;
    }

    [Fact]
    public async Task PackageWithoutExecutableCanBeDiscoveredAssignedSavedAndMatched()
    {
        await using var fixture = new Fixture();
        const string id = "Example.Messaging_123456789abcd!App";
        var store = new DiscoveredApplication("Messaging", "", id, "Windows apps", null) { ApplicationId = id };
        var missing = new DiscoveredApplication("Unavailable", "", "broken", "Windows apps", null);
        var apps = ApplicationCatalog.Merge([], [store, missing, store with { ApplicationId = id.ToLowerInvariant() }]);
        Assert.Equal(2, apps.Count);
        Assert.False(missing.CanMatch);
        fixture.Profiles.SelectedApplication = store;
        fixture.Profiles.CreateProfileCommand.Execute(null);
        await fixture.Profiles.ApplyChangesCommand.ExecuteAsync(null);
        var saved = (await fixture.Storage.LoadAsync()).Configuration!;
        Assert.Equal("Messaging", ApplicationProfileResolver.Resolve(saved, null, id.ToLowerInvariant()).DisplayName);
        Assert.Same(saved.DefaultProfile, ApplicationProfileResolver.Resolve(saved, "host.exe", id + "2"));
        var rule = Assert.Single(Assert.Single(saved.ApplicationProfiles).ApplicationRules);
        Assert.Equal(id, rule.ApplicationId);
        Assert.Null(rule.ProcessName);
        Assert.False(ConfigurationValidator.IsPackageApplicationId("invalid!App"));
    }

    [Fact]
    public async Task WelcomeTourReappearsAfterReinstallButNotOnNormalLaunch()
    {
        await using var fixture = new Fixture();
        var path = Path.Combine(fixture.DirectoryPath, "welcome-tour-seen");
        var receipt = Path.Combine(fixture.DirectoryPath, ".padx-release");
        var tour = new SetupState(path, receipt);
        Assert.False(tour.Completed);
        tour.Complete();
        Assert.True(tour.Completed);

        // Simulate a retained marker from an earlier install of the same version.
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-1));
        File.WriteAllText(receipt, "installed");
        Assert.False(tour.Completed);
        tour.Complete();
        Assert.True(new SetupState(path, receipt).Completed);
    }

    [Fact]
    public async Task SetupMarkerIsIndependentAndDirectionsExcludeTheLegacySharedRow()
    {
        await using var fixture = new Fixture();
        var state = new SetupState(Path.Combine(fixture.DirectoryPath, "setup"));
        var original = fixture.Manager.GetCurrent();
        var monitor = new TouchMonitor(new InlineDispatcher());
        using var page = new TestTouchpadViewModel(monitor, fixture.Manager, new InlineDispatcher(), fixture.Controls, state);
        Assert.True(page.ShowSetup);
        page.DismissSetupCommand.Execute(null);
        Assert.True(new SetupState(Path.Combine(fixture.DirectoryPath, "setup")).Completed);
        Assert.Same(original, fixture.Manager.GetCurrent());
        Assert.Equal(ConfigurationStatus.NotFound, (await fixture.Storage.LoadAsync()).Status);
        Assert.DoesNotContain(fixture.Editor.VisibleBindings, row => row.Gesture == GestureKind.Slide &&
            row.Direction == GestureDirection.None);
        Assert.Contains("brightness", page.Prediction);
        Assert.False(fixture.Editor.IsDirty);
    }

    [Fact]
    public async Task DiagnosticsCoalesceBoundHistoryAndRecoverAcrossPipeSessions()
    {
        await using var fixture = new Fixture();
        var dispatcher = new InlineDispatcher();
        var monitor = new TouchMonitor(dispatcher);
        var state = new SetupState(Path.Combine(fixture.DirectoryPath, "setup"));
        using var page = new TestTouchpadViewModel(monitor, fixture.Manager, dispatcher, fixture.Controls, state);
        page.ConfigurationTest = true;
        var history = new TouchHistory();
        for (int i = 0; i < 100; i++)
            history.Add($"Event {i}");
        var events = history.Drain();
        Assert.Equal(TouchHistory.Capacity, events.Length);
        Assert.Equal("Event 99", events.Last().Message);
        for (int session = 0; session < 2; session++)
        {
            var start = new ProcessStartInfo();
            using var server = monitor.Attach(start, (_, _) => Task.FromResult(true));
            var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnPacket(TouchDiagnostics? packet)
            {
                if (packet == null)
                    disconnected.TrySetResult();
            }
            monitor.Changed += OnPacket;
            using (var client = new NamedPipeClientStream(".", start.Environment["PADX_TOUCH_PIPE"]!,
                PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                await client.ConnectAsync(3000);
                using var writer = new StreamWriter(client) { AutoFlush = true };
                async Task Send(TouchDiagnostics packet)
                {
                    await writer.WriteLineAsync(JsonSerializer.Serialize(packet));
                    var reply = new byte[1];
                    await client.ReadExactlyAsync(reply).AsTask().WaitAsync(TimeSpan.FromSeconds(3));
                    Assert.Equal(1, reply[0]);
                }
                var packet = new TouchDiagnostics(DateTimeOffset.UtcNow, true, "Editor",
                    [new(42, -1, 2, "Edge")], "Slide Up detected", "Edge", "Preview", true, events);
                await Send(packet);
                Assert.Equal("Slide Up detected", page.Recognition);
                Assert.True(page.PreviewReady);
                var head = Assert.Single(page.Dots, dot => dot.IsHead);
                Assert.Equal((0d, 328d), (head.Left, head.Top));
                await Send(packet with { Time = packet.Time.AddSeconds(-4), Fingers = [] });
                Assert.NotEmpty(page.Dots);
                await Send(packet with { Time = DateTimeOffset.UtcNow, Fingers = [new(42, .2, .2, "Edge")] });
                Assert.True(page.Dots.Count > 2);
                await Send(packet with { Time = DateTimeOffset.UtcNow, Fingers = [] });
                Assert.Empty(page.Dots);
            }
            await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(3));
            monitor.Changed -= OnPacket;
            Assert.False(page.PreviewReady);
        }
        Assert.Equal(50, page.Events.Count);
        page.Dispose();
        Assert.False(monitor.Preview);
    }

    [Fact]
    public async Task NewProfileIsSelectableBeforePostedNotificationsAndPersistsItsOwnActions()
    {
        await using var fixture = new Fixture();
        var dispatcher = new InlineDispatcher();
        using var dashboard = new DashboardViewModel(fixture.Manager, dispatcher);
        using var settings = new SettingsViewModel(fixture.Manager, dispatcher, fixture.Confirmation);
        settings.ClipboardHistory = true;
        await settings.FlushAsync();
        Assert.True(fixture.Manager.GetCurrent().Global.ClipboardHistoryEnabled);
        var queued = new QueuedDispatcher();
        using var editor = new GesturesViewModel(fixture.Manager, queued, fixture.Confirmation,
            new LevelActionRegistry([new("brightness", _ => throw new NotSupportedException()),
                new("volume", _ => throw new NotSupportedException())]), fixture.Controls, fixture.Application);
        var navigation = new ShellNavigation(dashboard, fixture.Zones, editor, fixture.Profiles, settings);
        navigation.Selected = navigation.Destinations[3];
        var id = await AddProfile(fixture.Profiles, "Editor", "editor.exe");
        navigation.Selected = navigation.Destinations[2];
        Assert.Contains(editor.Profiles.Options, item => item.Id == id);
        Assert.Equal(id, editor.Profiles.SelectedId);
        Assert.Equal("Left edge", editor.Preview.SelectedZone!.Name);
        queued.Drain();
        var row = editor.Bindings.Single(b => b.Gesture == GestureKind.Tap);
        row.Action = row.Choices.Single(a => a.Id == ActionConfig.ShortcutType);
        Assert.False(editor.ApplyChangesCommand.CanExecute(null));
        row.Shortcut = new("S", "Ctrl+Shift");
        var up = editor.Bindings.Single(b => b.Direction == GestureDirection.Up);
        up.Action = up.Choices.Single(a => a.Id == ActionConfig.ClipboardType);
        up.ClipboardSpeed = "15";
        Assert.True(editor.ApplyChangesCommand.CanExecute(null));
        await editor.ApplyChangesCommand.ExecuteAsync(null);
        queued.Drain();
        navigation.Selected = navigation.Destinations[1];
        Assert.Equal(id, fixture.Zones.Profiles.SelectedId);
        Assert.Equal("Left edge", fixture.Zones.Zones[0].Name);
        var persisted = (await new ConfigurationService(new FileConfigurationStorage(fixture.DirectoryPath)).LoadAsync()).Configuration!;
        var profile = Assert.Single(persisted.ApplicationProfiles);
        Assert.Equal(id, profile.Id);
        Assert.True(persisted.Global.ClipboardHistoryEnabled);
        Assert.Equal(15, profile.Zones[0].FindBinding(GestureKind.Slide, GestureDirection.Up)!.Action.Sensitivity);
        Assert.Contains(profile.Zones[0].Bindings, b => b.Action.Shortcut?.ToString() == "Ctrl+Shift+S");
        editor.Profiles.SelectedId = persisted.DefaultProfile.Id;
        Assert.Null(editor.Bindings.Single(b => b.Gesture == GestureKind.Tap).Shortcut);
        editor.Profiles.SelectedId = id;
        Assert.Equal("Ctrl+Shift+S", editor.Bindings.Single(b => b.Gesture == GestureKind.Tap).RowStatus);
        await fixture.Profiles.DeleteProfileCommand.ExecuteAsync(null);
        queued.Drain();
        Assert.Equal(persisted.DefaultProfile.Id, editor.Profiles.SelectedId);
        Assert.Equal(persisted.DefaultProfile.Id, fixture.Zones.Profiles.SelectedId);
        Assert.DoesNotContain(editor.Profiles.Options, item => item.Id == id);
        Assert.DoesNotContain(fixture.Zones.Profiles.Options, item => item.Id == id);
    }

    [Fact]
    public async Task ConfirmedDeletionSyncsWithoutSavingOtherDrafts()
    {
        await using var fixture = new Fixture();
        await fixture.Process.StartAsync();
        var page = fixture.Profiles;
        var id = await AddProfile(page, "Editor", "editor.exe");
        await AddProfile(page, "Notes", "notes.exe");
        page.DisplayName = "Not saved yet";
        page.SelectedProfile = page.Profiles.Single(p => p.Profile.Id == id);
        fixture.Editor.Profiles.SelectedId = fixture.Zones.Profiles.SelectedId = id;
        await page.DeleteProfileCommand.ExecuteAsync(null);
        Assert.True(page.IsDirty);
        Assert.Equal("Not saved yet", page.Profiles[1].Profile.DisplayName);
        Assert.Equal("Notes", Assert.Single((await fixture.Storage.LoadAsync()).Configuration!.ApplicationProfiles).DisplayName);
        Assert.DoesNotContain(fixture.Editor.Profiles.Options, p => p.Id == id);
        Assert.DoesNotContain(fixture.Zones.Profiles.Options, p => p.Id == id);
        Assert.Equal(fixture.Application.SavedRevision, fixture.Process.Status.LoadedRevision);
        Assert.Equal(1, fixture.Launches);
    }

    [Fact]
    public async Task HorizontalClipboardDirectionsCanBeSwappedAndReloadedIndependently()
    {
        await using var fixture = new Fixture();
        var config = fixture.Manager.GetCurrent();
        var profile = config.DefaultProfile;
        var zone = profile.Zones[0] with { Geometry = new Zone("top", 0, 0, 1, .15), Bindings = [] };
        Assert.Equal(ConfigurationStatus.Success, fixture.Manager.Apply(config with
            { DefaultProfile = profile with { Zones = [zone] } }).Status);
        var editor = fixture.Editor;
        foreach (var direction in new[] { GestureDirection.Left, GestureDirection.Right })
        {
            var row = Pick(editor, direction);
            row.Action = row.Choices.Single(a => a.Id == ActionConfig.ClipboardType);
            row.HistoryDirection = row.HistoryChoices.Single(option => option != row.HistoryDirection);
        }
        await editor.ApplyChangesCommand.ExecuteAsync(null);
        var saved = (await fixture.Storage.LoadAsync()).Configuration!.DefaultProfile.Zones[0];
        Assert.Equal(LevelOperation.Increase, saved.FindBinding(GestureKind.Slide, GestureDirection.Left)!.Operation);
        Assert.Equal(LevelOperation.Decrease, saved.FindBinding(GestureKind.Slide, GestureDirection.Right)!.Operation);
        Assert.Equal("Next item", Pick(editor, GestureDirection.Left).HistoryDirection.Label);
        Assert.Equal("Previous item", Pick(editor, GestureDirection.Right).HistoryDirection.Label);
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task ExternalChangesRefreshBothPickersWithoutDiscardingDrafts()
    {
        await using var fixture = new Fixture();
        var zones = fixture.Zones;
        var editor = fixture.Editor;
        zones.Zones[0].Name = "Unsaved";
        var row = editor.Bindings.Single(b => b.Gesture == GestureKind.Tap);
        row.Action = row.Choices.Single(a => a.Id == ActionConfig.ShortcutType);
        row.Shortcut = new("V", "Win");
        var id = await AddProfile(fixture.Profiles, "Writer", "write.exe");
        Assert.Contains(zones.Profiles.Options, item => item.Id == id);
        Assert.Contains(editor.Profiles.Options, item => item.Id == id);
        Assert.True(editor.HasConflict && zones.HasConflict);
        Assert.Equal("Unsaved", zones.Zones[0].Name);
        Assert.Equal("Win+V", editor.Bindings.Single(b => b.Gesture == GestureKind.Tap).RowStatus);
        zones.Profiles.SelectedId = id;
        editor.Profiles.SelectedId = id;
        zones.Zones[0].Name = "Keep me";
        fixture.Confirmation.Accept = false;
        Assert.Equal(ConfigurationStatus.Success, fixture.Manager.Apply(fixture.Manager.GetCurrent() with { ApplicationProfiles = [] }).Status);
        Assert.Null(zones.Profiles.SelectedId);
        Assert.Equal("Keep me", zones.Zones[0].Name);
        Assert.False(zones.ApplyChangesCommand.CanExecute(null));
        Assert.Equal(fixture.Manager.GetCurrent().DefaultProfile.Id, editor.Profiles.SelectedId);
    }

    private sealed class QueuedDispatcher : IUiDispatcher
    {
        private readonly Queue<Action> queue = new();
        public void Post(Action callback) => queue.Enqueue(callback);
        public void Drain() { while (queue.TryDequeue(out var action)) action(); }
        public Task InvokeAsync(Action action, CancellationToken token) { action(); return Task.CompletedTask; }
    }

    private sealed class SharingDialogs : ISharingDialogs
    {
        public string? File;
        public bool Accept;
        public string? PickFile(bool export) => File;
        public (string, string)? EditPreset(PresetInfo? existing) => existing == null ? ("Studio", "Editing") : ("Work", "");
        public bool Confirm(string title, string message, string action) => Accept;
    }

    [Fact]
    public async Task SharingReviewIsInertUntilApprovedAndSynchronizesOnlyNewContacts()
    {
        await using var fixture = new Fixture();
        var dialogs = new SharingDialogs { File = Path.Combine(fixture.DirectoryPath, "portable.padx") };
        var vm = new SharingViewModel(fixture.Manager, fixture.Application,
            new PresetStore(Path.Combine(fixture.DirectoryPath, "Presets"), fixture.Manager), dialogs);
        var before = fixture.Manager.GetCurrent();
        var zone = before.DefaultProfile.Zones[0] with { Bindings = [
            new(GestureKind.Slide, new("volume")),
            new(GestureKind.Tap, new("keyboardShortcut") { Shortcut = new("C", "Ctrl") }),
            new(GestureKind.Slide, new("clipboardHistory")) { Direction = GestureDirection.Down }
        ] };
        var config = before with { DefaultProfile = before.DefaultProfile with { Zones = [zone] } };
        await fixture.Storage.ExportAsync(config, dialogs.File);
        await fixture.Process.StartAsync();
        var child = fixture.Child!;
        await vm.ImportCommand.ExecuteAsync(null);
        Assert.Contains("Ctrl+C", vm.Preview!.Details);
        Assert.Contains("disabled globally", vm.Preview.Warnings);
        Assert.Contains("3 bindings", vm.Preview.Counts);
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.True(vm.Reviewing);
        vm.CancelReviewCommand.Execute(null);
        Assert.False(vm.Reviewing);
        Assert.Same(before, fixture.Manager.GetCurrent());
        Assert.Equal(0, child.Reloads);
        await vm.ImportCommand.ExecuteAsync(null);
        await File.WriteAllTextAsync(dialogs.File, "changed after review");
        child.Frame(0, .60);
        dialogs.Accept = true;
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.False(vm.Reviewing);
        Assert.Equal(ConfigurationRevision.Compute(config), child.LoadedRevision);
        Assert.Equal(1, child.Reloads);
        child.Frame(20, .55);
        child.Frame(40, .52);
        child.Frame(60, .52, false);
        Assert.Equal("brightness", await fixture.NextWrite());
        child.Slide(120, -.05);
        Assert.Equal("volume", await fixture.NextWrite());
        var saved = fixture.Manager.GetCurrent();
        await vm.ImportCommand.ExecuteAsync(null);
        Assert.Null(vm.Preview);
        Assert.NotEmpty(vm.Message!);
        Assert.Same(saved, fixture.Manager.GetCurrent());
    }

    [Fact]
    public async Task PresetReviewRejectsStaleSnapshotAndRestoresThroughExistingBackupPath()
    {
        await using var fixture = new Fixture();
        var dialogs = new SharingDialogs { Accept = true };
        var vm = new SharingViewModel(fixture.Manager, fixture.Application,
            new PresetStore(Path.Combine(fixture.DirectoryPath, "Presets"), fixture.Manager), dialogs);
        await AddProfile(fixture.Profiles, "Writer", "writer.exe");
        await vm.SavePresetCommand.ExecuteAsync(null);
        await vm.RenameCommand.ExecuteAsync(null);
        Assert.Equal("Work", vm.Selected!.Name);
        await vm.DefaultsCommand.ExecuteAsync(null);
        Assert.Contains("0 app profiles", vm.Preview!.Counts);
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Empty(fixture.Manager.GetCurrent().ApplicationProfiles);
        await vm.ReviewPresetCommand.ExecuteAsync(null);
        var current = fixture.Manager.GetCurrent();
        var change = await fixture.Application.ApplyAsync(current with
            { Global = current.Global with { StartMinimized = true } }, current, default);
        Assert.Equal(ConfigurationStatus.Success, change.Desktop.Status);
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Contains("changed", vm.Message!);
        Assert.Empty(fixture.Manager.GetCurrent().ApplicationProfiles);
        await vm.ReviewPresetCommand.ExecuteAsync(null);
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Equal("Writer", Assert.Single(fixture.Manager.GetCurrent().ApplicationProfiles).DisplayName);
        var storage = new FileConfigurationStorage(fixture.DirectoryPath);
        var backup = await fixture.Manager.ImportAsync(storage.BackupPath);
        Assert.True(backup.Configuration!.Global.StartMinimized);
        dialogs.Accept = false;
        await vm.DeleteCommand.ExecuteAsync(null);
        Assert.Single(vm.Presets);
        dialogs.Accept = true;
        await vm.DeleteCommand.ExecuteAsync(null);
        Assert.Empty(vm.Presets);
        Assert.Single(fixture.Manager.GetCurrent().ApplicationProfiles);
        await File.WriteAllTextAsync(storage.PrimaryPath, "{");
        Assert.Equal(ConfigurationStatus.Recovered, (await fixture.Manager.ReloadAsync()).Status);
        Assert.True(fixture.Manager.GetCurrent().Global.StartMinimized);
    }

    [Fact]
    public async Task PortableDialogsProtectExistingFilesAndRejectRelativePaths()
    {
        await using var fixture = new Fixture();
        var dialogs = new SharingDialogs { File = "../unsafe.padx" };
        var vm = new SharingViewModel(fixture.Manager, fixture.Application,
            new PresetStore(Path.Combine(fixture.DirectoryPath, "Presets"), fixture.Manager), dialogs);
        await vm.ImportCommand.ExecuteAsync(null);
        Assert.Contains("local", vm.Message!);
        dialogs.File = Path.Combine(fixture.DirectoryPath, "settings.padx");
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.Equal(ConfigurationStatus.Success, (await fixture.Manager.ImportAsync(dialogs.File)).Status);
        await File.WriteAllTextAsync(dialogs.File, "existing");
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.Equal("existing", await File.ReadAllTextAsync(dialogs.File));
        Assert.Contains("protected", vm.Message!);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("padx-live-sync-");
        private readonly SlideActionRunner desktopRunner = new(_ => throw new InvalidOperationException(), _ => { });
        private readonly SlideActionRunner hardware;
        public Channel<int> Levels { get; } = Channel.CreateUnbounded<int>();
        public Channel<string> Writes { get; } = Channel.CreateUnbounded<string>();
        public ConfigurationService Storage { get; }
        public IPadXConfigurationManager Manager { get; }
        public ReaderProcessManager Process { get; }
        public ReaderControlsViewModel Controls { get; }
        public ConfigurationApplication Application { get; }
        public GesturesViewModel Editor { get; }
        public ApplicationProfilesViewModel Profiles { get; }
        public ZoneEditorViewModel Zones { get; }
        public Approve Confirmation { get; } = new();
        public string DirectoryPath => directory.FullName;
        public Child? Child { get; private set; }
        public int Launches { get; private set; }

        public Fixture()
        {
            var files = new FileConfigurationStorage(directory.FullName);
            Storage = new ConfigurationService(files);
            Manager = new PadXConfigurationManager(Storage, new PadXEngine(PadXConfiguration.CreateDefault(), desktopRunner));
            hardware = new(action => new FakeLevel(value => { Levels.Writer.TryWrite(value); Writes.Writer.TryWrite(action); }), error => Writes.Writer.TryWrite(error.Message));
            Process = new(() => "reader", _ =>
            {
                Launches++;
                return Child = new Child(Storage, files.PrimaryPath, hardware);
            }, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
            Application = new(Manager, Process);
            var dispatcher = new InlineDispatcher();
            Controls = new(Process, dispatcher, new ReaderDiagnosticBuffer(), Application);
            var registry = new LevelActionRegistry([new("brightness", _ => throw new NotSupportedException()),
                new("volume", _ => throw new NotSupportedException())]);
            Editor = new(Manager, dispatcher, Confirmation, registry, Controls, Application);
            Profiles = new(Manager, dispatcher, Confirmation, Application, Controls);
            Zones = new(Manager, dispatcher, Confirmation, Controls, Application);
        }

        public Task<string> NextWrite() => Writes.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        public async ValueTask DisposeAsync()
        {
            Editor.Dispose();
            Zones.Dispose();
            Profiles.Dispose();
            Controls.Dispose();
            await Application.StopAsync();
            await Process.DisposeAsync();
            await hardware.DisposeAsync();
            await desktopRunner.DisposeAsync();
            directory.Delete(recursive: true);
        }
    }

    private static GestureBindingDraft Pick(GesturesViewModel editor, GestureDirection direction) =>
        editor.Bindings.Single(binding => binding.Gesture == GestureKind.Slide && binding.Direction == direction);

    private sealed class Child : IReaderChild, IReaderRuntimeInfo, IReaderConfigurationChannel, IForegroundApplicationProvider
    {
        private readonly ConfigurationService storage;
        private readonly string primaryPath;
        private readonly TaskCompletionSource<int> exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private PadXEngine engine = null!;
        public Task Ready { get; }
        public Task<int> Exit => exit.Task;
        public string? LastError => null;
        public string? LoadedRevision { get; private set; }
        public string? PauseReason => null;
        public event Action? RuntimeChanged { add { } remove { } }
        public bool RejectReload { get; set; }
        public bool ExitDuringReload { get; set; }
        public int Reloads { get; private set; }
        public string? Foreground { get; set; }
        public string? GetForegroundExecutable() => Foreground;

        public Child(ConfigurationService storage, string primaryPath, SlideActionRunner runner)
        {
            this.storage = storage;
            this.primaryPath = primaryPath;
            Ready = InitializeAsync(runner);
        }

        private async Task InitializeAsync(SlideActionRunner runner)
        {
            var startup = await RuntimeConfiguration.LoadAsync(storage);
            engine = new(startup.Configuration, runner, this);
            LoadedRevision = ConfigurationRevision.Compute(startup.Configuration);
        }

        public async Task<string> ReloadAsync(string revision, CancellationToken cancellationToken)
        {
            Reloads++;
            if (ExitDuringReload)
            {
                exit.TrySetResult(1);
                return "INVALID";
            }
            if (RejectReload)
                return "INVALID";
            var outcome = await ReaderConfigurationReload.ActivateAsync(storage, primaryPath, revision, engine, cancellationToken);
            if (outcome.Snapshot is not null)
                LoadedRevision = ConfigurationRevision.Compute(outcome.Snapshot);
            return outcome.Code;
        }

        public void RequestStop() => exit.TrySetResult(0);
        public void Kill() => exit.TrySetResult(1);
        public void Dispose() => engine.Shutdown();

        public void Frame(int time, double y, bool down = true) =>
            engine.ProcessFrame(new(DateTimeOffset.UnixEpoch.AddMilliseconds(time), [new(1, .08, y, down, true)]));

        public void Slide(int time, double delta)
        {
            Frame(time, .5);
            Frame(time + 20, .5 + delta);
            Frame(time + 40, .5 + 1.5 * delta);
            Frame(time + 60, .5 + 1.5 * delta, down: false);
        }
    }

    private sealed class FakeLevel(Action<int> write) : ILevelControl
    {
        public int ReadLevel() => 50;
        public LevelChange SetLevel(int percent) { write(percent); return new(50, percent); }
        public void Dispose() { }
    }

    private sealed class Approve : IZoneEditorConfirmation
    {
        public bool Accept { get; set; } = true;
        public bool Confirm(string title, string message) => Accept;
    }

    private sealed class InlineDispatcher : IUiDispatcher
    {
        public void Post(Action callback) => callback();
        public Task InvokeAsync(Action action, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            action();
            return Task.CompletedTask;
        }
    }
}
