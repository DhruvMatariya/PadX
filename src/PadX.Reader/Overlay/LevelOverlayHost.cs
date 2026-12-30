#if WINDOWS
using System.Windows.Threading;
using System.Windows.Interop;
using PadX.Core;

namespace PadX.Reader.Overlay;

/// <summary>Runs one reusable WPF overlay on an STA independent of Raw Input and hardware calls.</summary>
internal sealed class LevelOverlayHost(Action<string> reportError) : IAsyncDisposable
{
    private readonly object gate = new();
    private readonly LevelFeedbackBuffer buffer = new(TimeSpan.FromMilliseconds(1200));
    private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Dispatcher? dispatcher;
    private Action? redraw;
    public PerformanceSample? Metrics { get; set; }
    private bool started;
    private bool disposed;

    public void WarmUp()
    {
        lock (gate)
        {
            if (!disposed && !started)
                Start();
        }
    }

    public void Publish(LevelFeedback level)
    {
        if (level.ActionType is not (DefaultSlideConfiguration.Brightness or DefaultSlideConfiguration.Volume))
            return;

        lock (gate)
        {
            if (disposed || !level.Settings.Enabled || level.Settings.DesignFor(level.ActionType)?.InTray == true ||
                !buffer.Publish(level, TimeSpan.FromMilliseconds(level.Settings.DurationMilliseconds)))
                return;

            if (!started)
                Start();
            else if (dispatcher is not null && redraw is not null)
            {
                dispatcher.BeginInvoke(DispatcherPriority.Render, redraw);
            }
        }
    }

    private void Start()
    {
        started = true;
        try
        {
            var thread = new Thread(Run) { IsBackground = true, Name = "PadX level overlay" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
        catch (Exception ex)
        {
            disposed = true;
            buffer.Dispose();
            completion.TrySetResult();
            ReportFailure(ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (!disposed)
            {
                disposed = true;
                buffer.Dispose();
                dispatcher?.BeginInvokeShutdown(DispatcherPriority.Send);
                if (!started)
                    completion.TrySetResult();
            }
        }
        await completion.Task.ConfigureAwait(false);
    }

    private void Run()
    {
        try
        {
            var ui = Dispatcher.CurrentDispatcher;
            var timer = new DispatcherTimer(DispatcherPriority.Background, ui);
            LevelOverlayWindow? window = null;

            void Refresh()
            {
                timer.Stop();
                var (value, remaining) = buffer.Read();
                if (value is not { } level)
                {
                    if (window?.IsVisible == true) Metrics?.Hidden();
                    window?.Hide();
                    return;
                }
                Metrics?.Updated();
                window!.ShowLevel(level, remaining);
                timer.Interval = remaining;
                timer.Start();
            }

            timer.Tick += (_, _) => Refresh();
            ui.ShutdownStarted += (_, _) =>
            {
                timer.Stop();
                window?.Close();
                if (window != null) Metrics?.Closed();
                window = null;
            };

            try
            {
                window = new LevelOverlayWindow();
                Metrics?.Created();
                _ = new WindowInteropHelper(window).EnsureHandle();
                lock (gate)
                {
                    if (disposed)
                        return;
                    dispatcher = ui;
                    redraw = Refresh;
                }

                Refresh();
                Dispatcher.Run();
            }
            finally
            {
                if (!ui.HasShutdownStarted)
                    ui.InvokeShutdown();
            }
        }
        catch (Exception ex)
        {
            ReportFailure(ex);
        }
        finally
        {
            lock (gate)
            {
                disposed = true;
                buffer.Dispose();
                dispatcher = null;
                redraw = null;
            }
            completion.TrySetResult();
        }
    }

    private void ReportFailure(Exception ex)
    {
        try { reportError($"Level overlay unavailable: {ex.Message}"); }
        catch (Exception) { /* The overlay must not stop gesture control. */ }
    }
}
#endif
