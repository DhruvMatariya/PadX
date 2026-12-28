#if WINDOWS
using System.Windows;
using System.Windows.Threading;
using Windows.ApplicationModel.DataTransfer;
using NativeClipboard = Windows.ApplicationModel.DataTransfer.Clipboard;

namespace PadX.App.Services;

internal sealed class WindowsHistoryCleanup : IDisposable
{
    private readonly string preference = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PadX", "expire-clipboard-24h");
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMinutes(1) };
    private bool disposed;
    private bool busy;
    public bool Enabled => timer.IsEnabled;
    public string? Warning { get; private set; }
    public event Action? Changed;

    public WindowsHistoryCleanup()
    {
        timer.Tick += Check;
        Application.Current.Activated += Check;
        if (File.Exists(preference))
        {
            timer.Start();
            Check(null, EventArgs.Empty);
        }
    }

    public void SetEnabled(bool enabled)
    {
        if (enabled)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(preference)!);
            File.WriteAllText(preference, "");
            timer.Start();
            Check(null, EventArgs.Empty);
        }
        else
        {
            File.Delete(preference);
            timer.Stop();
            Warning = null;
        }
    }

    public static bool Delete(object item)
    {
        try { return NativeClipboard.DeleteItemFromHistory((ClipboardHistoryItem)item); }
        catch (Exception) { return false; }
    }

    private async void Check(object? sender, EventArgs args)
    {
        if (disposed || !Enabled || busy) return;
        busy = true;
        int removed = 0;
        string? warning = null;
        try
        {
            // Automatic cleanup needs timestamps only. Never request the item payload here.
            if (NativeClipboard.IsHistoryEnabled())
            {
                var history = await NativeClipboard.GetHistoryItemsAsync();
                if (disposed || !Enabled) return;
                if (history.Status != ClipboardHistoryItemsResultStatus.Success)
                    warning = "Cleanup is waiting for access to Windows clipboard history.";
                else
                {
                    var snapshot = history.Items.Select(item => new HistoryRecord(item, item.Timestamp)).ToArray();
                    bool failed = false;
                    removed = ClipboardRetention.Remove(snapshot, item =>
                    {
                        bool ok = Delete(item);
                        failed |= !ok;
                        return ok;
                    }, DateTimeOffset.UtcNow);
                    if (failed) warning = "Windows kept some expired items. PadX will retry.";
                }
            }
        }
        catch (Exception) { warning = "Cleanup is pending. PadX will retry when Windows allows access."; }
        finally { busy = false; }

        if (disposed || !Enabled) return;
        bool changed = warning != Warning || removed > 0;
        Warning = warning;
        if (changed) Changed?.Invoke();
    }

    public void Dispose()
    {
        disposed = true;
        timer.Stop();
        timer.Tick -= Check;
        Application.Current.Activated -= Check;
    }
}
#endif
