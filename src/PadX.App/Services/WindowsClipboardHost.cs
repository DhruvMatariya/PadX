#if WINDOWS
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.IO.Pipes;
using System.Windows;
using PadX.App.Views;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.ApplicationModel.DataTransfer;
using NativeClipboard = Windows.ApplicationModel.DataTransfer.Clipboard;

namespace PadX.App.Services;

internal sealed class WindowsHistory : IHistorySource
{
    public async Task<(HistoryResult, IReadOnlyList<HistoryEntry>)> ReadAsync(CancellationToken token)
    {
        if (!NativeClipboard.IsHistoryEnabled())
            return (HistoryResult.Disabled, []);
        var result = await NativeClipboard.GetHistoryItemsAsync().AsTask(token);
        if (result.Status != ClipboardHistoryItemsResultStatus.Success)
            return (result.Status == ClipboardHistoryItemsResultStatus.ClipboardHistoryDisabled
                ? HistoryResult.Disabled : HistoryResult.Denied, []);
        var entries = new List<HistoryEntry>();
        foreach (var item in result.Items)
        {
            token.ThrowIfCancellationRequested();
            var content = item.Content;
            if (content.Contains(StandardDataFormats.Bitmap))
            {
                // Windows owns the bitmap. Select its original history item without reading pixel data.
                entries.Add(new HistoryEntry("Image", false, item) { IsImage = true });
                continue;
            }
            if (!content.Contains(StandardDataFormats.Text))
            {
                var kind = content.Contains(StandardDataFormats.StorageItems) ? "Files" : "Other format";
                entries.Add(new($"{kind} · unsupported", false, item));
                continue;
            }
            try
            {
                var preview = HistoryEntry.Shorten(await content.GetTextAsync().AsTask(token));
                entries.Add(new(preview, true, item));
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                entries.Add(new("Unavailable item", false, item));
            }
        }
        return (HistoryResult.Ready, entries);
    }

    public HistoryResult Select(object native) => NativeClipboard.SetHistoryItemAsContent((ClipboardHistoryItem)native) switch
    {
        SetHistoryItemAsContentStatus.Success => HistoryResult.Ready,
        SetHistoryItemAsContentStatus.ItemDeleted => HistoryResult.Deleted,
        SetHistoryItemAsContentStatus.AccessDenied => HistoryResult.Denied,
        _ => HistoryResult.Failed
    };
}

internal sealed class WindowsClipboardHost : IDisposable
{
    private readonly Dispatcher dispatcher;
    private readonly CancellationTokenSource stopping = new();
    private readonly string name = $"PadX-clipboard-{Guid.NewGuid():N}";
    private Window? overlay;
    private ClipboardPanel? panel;
    private DispatcherTimer? dismiss;
    private bool reviewing;
    private Window? notice;
    private readonly Task worker;

    private readonly ReaderPeer peer;

    public WindowsClipboardHost(ProcessStartInfo start, ReaderPeer peer)
    {
        this.peer = peer;
        dispatcher = Application.Current.Dispatcher;
        start.Environment["PADX_CLIPBOARD_PIPE"] = name;
        worker = Task.Run(ServeAsync);
    }

    private async Task ServeAsync()
    {
        var token = stopping.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token);
                if (!await peer.AcceptAsync(pipe, token))
                {
                    Trace.TraceWarning("Clipboard connection rejected. Reader identity unavailable.");
                    continue;
                }
                var session = new ClipboardSession(new WpfUiDispatcher(dispatcher), new WindowsHistory(), Render, Hide, Notice, Review);
                try { await session.RunAsync(pipe, token); }
                catch (IOException) { }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    Trace.TraceWarning("Clipboard request timed out.");
                }
                catch (Exception) when (!token.IsCancellationRequested)
                {
                    Trace.TraceWarning("Clipboard selection cancelled.");
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { Trace.TraceWarning("Clipboard navigation stopped."); }
    }

    private static Window Card(ClipboardPanel content)
    {
        var window = new Window
        {
            Title = "PadX Clipboard", WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowActivated = false, ShowInTaskbar = false, Topmost = true, Focusable = false,
            AllowsTransparency = true, Background = Brushes.Transparent,
            SizeToContent = SizeToContent.Height, Content = content
        };
        void Position()
        {
            var area = SystemParameters.WorkArea;
            double gap = Math.Min(18, area.Width / 12);
            window.Width = Math.Min(area.Width - gap * 2, 392);
            window.MaxHeight = Math.Max(1, area.Height - gap * 2);
            window.Left = area.Right - gap - window.Width;
            window.Top = Math.Max(area.Top, area.Bottom - gap - window.ActualHeight);
        }
        Position();
        window.SizeChanged += (_, _) => Position();
        window.IsVisibleChanged += (_, _) => { if (window.IsVisible) Position(); };
        window.SourceInitialized += (_, _) =>
        {
            const int extendedStyle = -20;
            const int toolWindowNoActivate = 0x00000080 | 0x08000000;
            var handle = new WindowInteropHelper(window).Handle;
            SetWindowLongW(handle, extendedStyle, GetWindowLongW(handle, extendedStyle) | toolWindowNoActivate);
        };
        return window;
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLongW(nint window, int index);
    [DllImport("user32.dll")]
    private static extern int SetWindowLongW(nint window, int index, int value);

    private void Render(ClipboardSelection selection)
    {
        if (overlay == null)
        {
            panel = new ClipboardPanel();
            overlay = Card(panel);
            dismiss = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            dismiss.Tick += (_, _) => { if (overlay.IsMouseOver) dismiss.Stop(); else Hide(); };
            overlay.MouseEnter += (_, _) => dismiss.Stop();
            overlay.MouseLeave += (_, _) => { if (reviewing) dismiss.Start(); };
        }
        reviewing = false;
        dismiss!.Stop();
        panel!.ShowEntries(selection.Entries, selection.Index);
        if (!overlay.IsVisible)
            overlay.Show();
    }

    private void Review(IReadOnlyList<HistoryEntry> entries, int index)
    {
        if (panel == null || overlay == null || !overlay.IsVisible) return;
        reviewing = true;
        panel.Review(entries, index);
        if (!overlay.IsMouseOver) dismiss!.Start();
    }

    private void Notice(HistoryResult status)
    {
        this.notice?.Close();
        var message = status switch
        {
            HistoryResult.Disabled => "Turn on Clipboard history in Windows Settings.",
            HistoryResult.Empty => "Windows Clipboard History is empty.",
            HistoryResult.Denied => "Windows denied access to Clipboard History.",
            HistoryResult.Deleted => "This item is no longer available.",
            HistoryResult.Unsupported => "Choose a text item or an image.",
            _ => "Windows could not complete the clipboard request."
        };
        var content = new ClipboardPanel();
        content.ShowNotice(message);
        var notice = this.notice = Card(content);
        notice.Show();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        notice.Closed += (_, _) =>
        {
            timer.Stop();
            this.notice = null;
        };
        notice.MouseEnter += (_, _) => timer.Stop();
        notice.MouseLeave += (_, _) => timer.Start();
        timer.Tick += (_, _) => { timer.Stop(); notice.Close(); };
        timer.Start();
    }

    private void Hide()
    {
        reviewing = false;
        dismiss?.Stop();
        overlay?.Hide();
        panel?.Clear();
    }

    public void Dispose()
    {
        stopping.Cancel();
        _ = worker.ContinueWith(_ => stopping.Dispose(), TaskScheduler.Default);
        dispatcher.InvokeAsync(() =>
        {
            Hide();
            overlay?.Close();
            notice?.Close();
        });
    }
}
#endif
