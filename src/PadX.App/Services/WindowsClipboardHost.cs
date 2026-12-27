#if WINDOWS
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.IO.Pipes;
using System.Windows;
using System.Windows.Controls;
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
            if (!content.Contains(StandardDataFormats.Text))
            {
                var kind = content.Contains(StandardDataFormats.Bitmap) ? "Image" :
                    content.Contains(StandardDataFormats.StorageItems) ? "Files" : "Non-text item";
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
    private StackPanel? contentPanel;
    private StackPanel Panel => contentPanel ??= new StackPanel();

    public WindowsClipboardHost(ProcessStartInfo start)
    {
        dispatcher = Application.Current.Dispatcher;
        start.Environment["PADX_CLIPBOARD_PIPE"] = name;
        _ = Task.Run(ServeAsync);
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
                var session = new ClipboardSession(new WpfUiDispatcher(dispatcher), new WindowsHistory(), Render, Hide, Notice);
                try { await session.RunAsync(pipe, token); }
                catch (IOException) { }
                catch (Exception) when (!token.IsCancellationRequested)
                {
                    Trace.TraceWarning("Clipboard selection cancelled.");
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { Trace.TraceWarning("Clipboard navigation stopped."); }
    }

    private static Window Card(StackPanel content)
    {
        var area = SystemParameters.WorkArea;
        var window = new Window
        {
            Title = "PadX", WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowActivated = false, ShowInTaskbar = false, Topmost = true, Focusable = false,
            AllowsTransparency = true, Background = Brushes.Transparent, IsHitTestVisible = false,
            Width = Math.Min(area.Width, 390), SizeToContent = SizeToContent.Height,
            Left = area.Left + Math.Max(0, (area.Width - 390) / 2), Top = Math.Max(area.Top, area.Bottom - 310),
            Content = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(43, 38, 57)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(119, 107, 144)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14), Child = content
            }
        };
        window.SourceInitialized += (_, _) =>
        {
            const int extendedStyle = -20;
            const int passThroughToolWindowNoActivate = 0x00000020 | 0x00000080 | 0x08000000;
            var handle = new WindowInteropHelper(window).Handle;
            SetWindowLongW(handle, extendedStyle, GetWindowLongW(handle, extendedStyle) | passThroughToolWindowNoActivate);
        };
        return window;
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLongW(nint window, int index);
    [DllImport("user32.dll")]
    private static extern int SetWindowLongW(nint window, int index, int value);

    private static TextBlock Line(string text) => new()
    {
        Text = text, Foreground = Brushes.White, FontFamily = new FontFamily("Corbel, Segoe UI"), FontSize = 15, Padding = new Thickness(8, 6, 8, 6),
        TextTrimming = TextTrimming.CharacterEllipsis, FlowDirection = FlowDirection.LeftToRight
    };

    private void Render(ClipboardSelection selection)
    {
        Panel.Children.Clear();
        var entries = selection.Entries;
        var heading = Line($"Clipboard history · {selection.Index + 1} of {entries.Count}");
        heading.FontWeight = FontWeights.SemiBold;
        Panel.Children.Add(heading);
        var first = Math.Clamp(selection.Index - 2, 0, Math.Max(0, entries.Count - 5));
        for (var i = first; i < Math.Min(first + 5, entries.Count); i++)
        {
            var row = Line($"{i + 1}   {entries[i].Preview}");
            if (i == selection.Index)
                row.Background = new SolidColorBrush(Color.FromRgb(80, 66, 110));
            Panel.Children.Add(row);
        }
        var hint = Line(entries[selection.Index].IsText ? "Lift to copy · two fingers cancel" : "Unsupported · lift to close");
        hint.Foreground = new SolidColorBrush(Color.FromRgb(195, 187, 210));
        Panel.Children.Add(hint);
        overlay ??= Card(Panel);
        if (!overlay.IsVisible)
            overlay.Show();
    }

    private static void Notice(HistoryResult status)
    {
        var message = status switch
        {
            HistoryResult.Disabled => "Turn on Clipboard history in Windows Settings.",
            HistoryResult.Empty => "Windows Clipboard History is empty.",
            HistoryResult.Denied => "Windows denied access to Clipboard History.",
            HistoryResult.Deleted => "This item is no longer available.",
            HistoryResult.Unsupported => "Only text items can be selected.",
            _ => "Windows could not complete the clipboard request."
        };
        var content = new StackPanel();
        content.Children.Add(Line(message));
        var notice = Card(content);
        notice.Show();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) => { timer.Stop(); notice.Close(); };
        timer.Start();
    }

    private void Hide()
    {
        overlay?.Hide();
        Panel.Children.Clear();
    }

    public void Dispose()
    {
        stopping.Cancel();
        dispatcher.InvokeAsync(() =>
        {
            Hide();
            overlay?.Close();
        });
    }
}
#endif
