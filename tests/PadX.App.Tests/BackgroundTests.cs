using PadX.App.Services;
using PadX.App.ViewModels;
using PadX.Core;
using PadX.Core.Configuration;
using Xunit;

namespace PadX.App.Tests;

public sealed class BackgroundTests
{
    private static readonly string PathWithSpaces = Path.GetFullPath("My Programs/PadX.App.exe");

    [Fact]
    public void RegistrationQuotesPathAvoidsDuplicatesAndRepairsMoves()
    {
        var entry = new Entry();
        var startup = new StartupRegistration(entry, PathWithSpaces, _ => true);
        Assert.True(startup.Check(false).Matches);
        Assert.False(startup.Check(true).Matches);
        Assert.Equal(0, entry.Writes);
        Assert.True(startup.Check(true, true).Matches);
        Assert.Equal($"\"{PathWithSpaces}\" --startup", entry.Value);
        Assert.True(startup.Check(true, true).Matches);
        Assert.Equal(1, entry.Writes);
        var moved = new StartupRegistration(entry, Path.GetFullPath("New/PadX.App.exe"), _ => true);
        Assert.False(moved.Check(true).Matches);
        Assert.True(moved.Check(true, true).Matches);
        Assert.Contains("New", entry.Value);
        Assert.True(moved.Check(false, true).Matches);
        Assert.Null(entry.Value);
        Assert.True(moved.Check(false, true).Matches);
        Assert.Equal(3, entry.Writes);
    }

    [Fact]
    public void MissingBinaryDeniedWritesAndFailedReadbackAreUnconfirmed()
    {
        var entry = new Entry();
        Assert.False(new StartupRegistration(entry, PathWithSpaces, _ => false).Check(true, true).Matches);
        Assert.Equal(0, entry.Writes);
        var registration = new StartupRegistration(entry, PathWithSpaces, _ => true);
        entry.Denied = true;
        Assert.Contains("denied", registration.Check(true, true).Message);
        entry.Denied = false;
        entry.Ignore = true;
        Assert.False(registration.Check(true, true).Matches);
    }

    [Fact]
    public void SecondLaunchOnlySignalsOwnerAndAbandonedMutexPermitsReplacement()
    {
        int readers = 0, activations = 0;
        void Launch(Func<bool> acquire)
        {
            if (InstanceGate.Enter(acquire, () => activations++)) readers++;
        }
        Launch(() => true);
        Launch(() => false);
        Assert.Equal(1, activations);
        Assert.Equal(1, readers);
        Launch(() => throw new AbandonedMutexException());
        Assert.Equal(2, readers);
        Assert.Equal(1, activations);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PauseProtocolCorrelatesRequestsAndRejectsMalformedInput(bool paused)
    {
        var id = Guid.NewGuid();
        var line = ReaderConfigurationProtocol.Pause(id, paused);
        Assert.True(ReaderConfigurationProtocol.TryReadPause(line, out var echoed, out var value));
        Assert.Equal(id, echoed);
        Assert.Equal(paused, value);
        Assert.False(ReaderConfigurationProtocol.TryReadPause(line + "0", out _, out _));
        Assert.False(ReaderConfigurationProtocol.TryReadPause(line[..^1] + "2", out _, out _));
    }

    [Theory]
    [InlineData(true, true, true, "MANUAL")]
    [InlineData(false, true, true, "FULLSCREEN")]
    [InlineData(false, true, false, "PRACTICE")]
    [InlineData(false, false, null, "UNAVAILABLE")]
    [InlineData(false, false, false, "NONE")]
    public void ReaderConfirmsPausePrecedenceWithoutLosingPractice(bool manual, bool practice, bool? fullscreen, string expected)
    {
        var id = Guid.NewGuid();
        var line = ReaderConfigurationProtocol.Modes(id, manual, practice, fullscreen);
        Assert.True(ReaderConfigurationProtocol.TryReadModes(line, out var reply, out var enabled, out var reason));
        Assert.Equal(id, reply);
        Assert.Equal(practice, enabled);
        Assert.Equal(expected, reason);
        Assert.False(ReaderConfigurationProtocol.TryReadModes(line + "X", out _, out _, out _));
    }

    [Fact]
    public async Task HiddenLaunchRestoresSameShellAndExplicitExitDetachesTray()
    {
        await using var host = new Host();
        host.Session.ShowInitial(true);
        Assert.False(host.Visible);
        Assert.Equal(host.Reader.Status, host.Tray.Status);
        host.Tray.Click(TrayAction.Open);
        Assert.True(host.Visible);
        Assert.True(host.Session.HideOnClose());
        Assert.False(host.Visible);
        Assert.False(InstanceGate.Enter(() => false, () => host.Tray.Click(TrayAction.Open)));
        Assert.True(host.Visible);
        host.Tray.Click(TrayAction.Settings);
        Assert.True(host.SettingsOpened);
        Assert.False(host.Reader.Stopping);
        host.Tray.Click(TrayAction.Exit);
        Assert.True(host.Reader.Stopping);
        Assert.True(host.Exited);
        host.Session.Dispose();
        Assert.Equal(1, host.Tray.Disposals);
        Assert.False(host.Session.HideOnClose());
    }

    [Fact]
    public async Task TrayCyclesKeepTheSameReaderAndSubscriptionsUntilShutdown()
    {
        await using var host = new Host();
        host.Session.ShowInitial(false);
        for (int i = 0; i < 200; i++)
        {
            Assert.True(host.Session.HideOnClose());
            Assert.False(host.Visible);
            host.Tray.Click(TrayAction.Open);
            Assert.True(host.Visible);
            host.Reader.Publish(new(ReaderState.Running, i.ToString()));
            Assert.Equal(host.Reader.Status, host.Tray.Status);
        }
        Assert.Equal(0, host.Reader.Restarts);
        host.Session.Dispose();
        var last = host.Tray.Status;
        host.Reader.Publish(new(ReaderState.Stopped, ""));
        Assert.Same(last, host.Tray.Status);
    }

    [Fact]
    public async Task PreferencesPersistThroughTheSettingsSavePath()
    {
        await using var host = new Host();
        host.Settings.CloseToTray = false;
        host.Settings.StartWithWindows = true;
        host.Settings.ShowTrayStatus = false;
        host.Settings.RecoverReader = false;
        host.Settings.StartMinimized = true;
        await host.Settings.FlushAsync();
        var saved = (await host.Store.LoadAsync()).Configuration!.Global;
        Assert.True(saved.ExitOnClose && saved.HideTrayStatus && saved.DisableReaderRecovery && saved.StartWithWindows);
        Assert.Contains("--startup", host.Entry.Value);
        Assert.False(host.Session.HideOnClose());
        host.Session.ShowInitial(false);
        Assert.False(host.Visible);
        host.Settings.StartWithWindows = false;
        await host.Settings.FlushAsync();
        Assert.Null(host.Entry.Value);
    }

    [Fact]
    public async Task TrayAndDashboardUseAcknowledgedReaderState()
    {
        await using var host = new Host();
        host.Session.ShowInitial(false);
        Assert.True(host.Visible);
        await host.Session.ExecuteAsync(TrayAction.Pause);
        Assert.True(host.Tray.Status!.ManuallyPaused);
        await host.Session.ExecuteAsync(TrayAction.Pause);
        Assert.False(host.Tray.Status.ManuallyPaused);
        await host.Session.ExecuteAsync(TrayAction.Practice);
        Assert.True(host.Tray.Status.PracticeMode);
        Assert.True((await host.Store.LoadAsync()).Configuration!.Global.StartInPracticeMode);
        await host.Session.ExecuteAsync(TrayAction.Practice);
        Assert.False(host.Tray.Status.PracticeMode);
        host.Reader.Publish(new(ReaderState.Running, "") { PauseReason = "Fullscreen" });
        Assert.Equal(host.Controls.Status, host.Tray.Status);
        Assert.False(host.Tray.Status.ManuallyPaused);
        host.Reader.Publish(new(ReaderState.Failed, "Recovery 1/3"));
        Assert.Equal(host.Controls.Status, host.Tray.Status);
        await host.Session.ExecuteAsync(TrayAction.Restart);
        Assert.Equal(1, host.Reader.Restarts);
        Assert.Null(host.Tray.Error);
    }

    private sealed class Entry : IStartupEntry
    {
        public string? Value;
        public bool Denied, Ignore;
        public int Writes;
        public string? Read() => Value;
        public void Write(string? command)
        {
            if (Denied) throw new UnauthorizedAccessException("denied");
            if (!Ignore) Value = command;
            Writes++;
        }
    }

    private sealed class Host : IAsyncDisposable, IUiDispatcher, IZoneEditorConfirmation
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory();
        private readonly SlideActionRunner runner = new(_ => throw new InvalidOperationException(), _ => { });
        public readonly Entry Entry = new();
        public readonly Tray Tray = new();
        public readonly ConfigurationService Store;
        public readonly Reader Reader;
        public readonly ReaderControlsViewModel Controls;
        public readonly SettingsViewModel Settings;
        public readonly DesktopSession Session;
        public bool Visible, Exited, SettingsOpened;

        public Host()
        {
            Store = new(new FileConfigurationStorage(directory.FullName));
            var manager = new PadXConfigurationManager(Store, new PadXEngine(PadXConfiguration.CreateDefault(), runner));
            Reader = new(manager);
            Controls = new(Reader, this, new());
            Settings = new(manager, this, this, Controls, new(manager, Reader),
                registration: new(Entry, PathWithSpaces, _ => true));
            Session = new(Tray, Settings, Controls, Reader, manager,
                settings => { Visible = true; SettingsOpened = settings; }, () => Visible = false, () => Exited = true);
        }
        public void Post(Action action) => action();
        public Task InvokeAsync(Action action, CancellationToken token) => throw new NotSupportedException();
        public bool Confirm(string title, string message) => true;
        public async ValueTask DisposeAsync()
        {
            Session.Dispose();
            Settings.Dispose();
            Controls.Dispose();
            await runner.DisposeAsync();
            directory.Delete(true);
        }
    }

    private sealed class Tray : IDesktopTray
    {
        public event Action<TrayAction>? Requested;
        public ReaderStatus? Status;
        public string? Error;
        public int Disposals;
        public void Click(TrayAction action) => Requested?.Invoke(action);
        public void Update(ReaderStatus status, bool busy) => Status = status;
        public void Report(string message) => Error = message;
        public void Dispose() => Disposals++;
    }

    private sealed class Reader(IPadXConfigurationManager config) : IReaderProcessManager
    {
        public ReaderStatus Status { get; private set; } = new(ReaderState.Running, "");
        public event EventHandler<ReaderStatus>? StatusChanged;
        public bool Stopping;
        public int Restarts;
        public void BeginShutdown() => Stopping = true;
        public void Publish(ReaderStatus status) => StatusChanged?.Invoke(this, Status = status);
        public Task StartAsync(CancellationToken token) => throw new NotSupportedException();
        public Task StopAsync() => throw new NotSupportedException();
        public Task RestartAsync(CancellationToken token) { Restarts++; return Task.CompletedTask; }
        public Task SetPausedAsync(bool paused)
        {
            Publish(Status with { ManuallyPaused = paused });
            return Task.CompletedTask;
        }
        public Task<ReaderSyncResult> SynchronizeAsync(string revision, CancellationToken token)
        {
            Publish(Status with { PracticeMode = config.GetCurrent().Global.StartInPracticeMode });
            return Task.FromResult(new ReaderSyncResult(ReaderSyncState.Acknowledged, ""));
        }
    }
}
