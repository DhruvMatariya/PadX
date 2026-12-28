using System.Windows;
using System.Windows.Controls;
using PadX.App.Services;
using Windows.ApplicationModel.DataTransfer;

namespace PadX.App.Views;

internal partial class ClipboardManagerDialog : Window
{
    private sealed class Row(HistoryEntry entry)
    {
        public HistoryRecord Record { get; } = new(entry.Native, ((ClipboardHistoryItem)entry.Native).Timestamp);
        public string Preview => string.IsNullOrWhiteSpace(entry.Preview) ? "Blank text" : entry.Preview;
        public string Icon => entry.IsImage ? "\uEB9F" : entry.IsText ? "\uE8A5" : "\uE7BA";
        public string Time => Record.Timestamp.ToLocalTime().ToString("g");
    }

    private readonly WindowsHistoryCleanup cleanup;
    private readonly CancellationTokenSource lifetime = new();
    private Row[] snapshot = [];
    private bool refreshing;
    private bool pending;

    internal ClipboardManagerDialog(WindowsHistoryCleanup cleanup)
    {
        InitializeComponent();
        this.cleanup = cleanup;
        SourceInitialized += DesktopCaption.UseDarkCaption;
        AutoCleanup.IsChecked = cleanup.Enabled;
        Loaded += (_, _) =>
        {
            cleanup.Changed += UpdateList;
            UpdateList();
        };
        Closed += (_, _) =>
        {
            cleanup.Changed -= UpdateList;
            lifetime.Cancel();
            Rows.ItemsSource = snapshot = [];
            lifetime.Dispose();
        };
    }

    private void RefreshList(object sender, RoutedEventArgs args) => UpdateList();

    private async void UpdateList()
    {
        if (refreshing)
        {
            pending = true;
            return;
        }
        refreshing = true;
        Reload.IsEnabled = ClearAll.IsEnabled = Rows.IsEnabled = false;
        Status.Text = "Reading Windows clipboard history…";
        var token = lifetime.Token;
        try
        {
            do
            {
                pending = false;
                Warning.Text = cleanup.Warning;
                var (status, entries) = await new WindowsHistory().ReadAsync(token);
                if (token.IsCancellationRequested) return;
                snapshot = entries.Select(entry => new Row(entry)).ToArray();
                Empty.Text = status switch
                {
                    HistoryResult.Disabled => "Turn on Clipboard history in Windows Settings to manage items.",
                    HistoryResult.Denied => "Windows denied access. Bring PadX to the foreground and refresh.",
                    _ when snapshot.Length == 0 => "Your clipboard history is empty.",
                    _ => ""
                };
                Rows.ItemsSource = snapshot;
                Status.Text = snapshot.Length == 1 ? "1 item" : $"{snapshot.Length} items";
            } while (pending);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            Rows.ItemsSource = snapshot = [];
            Empty.Text = "Could not read Windows clipboard history. Try refreshing.";
            Status.Text = "History unavailable";
        }
        finally
        {
            refreshing = false;
            Reload.IsEnabled = Rows.IsEnabled = true;
            ClearAll.IsEnabled = snapshot.Length > 0;
        }
    }

    private void DeleteItem(object sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: Row row })
            Remove([row], "Delete item?", "Remove this item from Windows clipboard history? This cannot be undone.", "Delete");
    }

    private void ClearHistory(object sender, RoutedEventArgs args) =>
        Remove(snapshot, "Clear clipboard history?", $"Delete all {snapshot.Length} listed items from Windows history across all apps? This includes pinned items and cannot be undone.", "Clear all");

    private void Remove(Row[] items, string title, string message, string action)
    {
        if (!ConfigurationDialog.Confirm(this, title, message, action)) return;
        // Only remove the snapshot that was reviewed, even if another app copied something meanwhile.
        int deleted = ClipboardRetention.Remove(items.Select(row => row.Record), WindowsHistoryCleanup.Delete);
        UpdateList();
        if (deleted != items.Length)
            MessageBox.Show(this, $"Deleted {deleted} of {items.Length} items. Windows kept the others or they were already removed.",
                "Clipboard history", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void ToggleCleanup(object sender, RoutedEventArgs args)
    {
        bool enabled = AutoCleanup.IsChecked == true;
        if (enabled && !ConfigurationDialog.Confirm(this, "Enable automatic cleanup?",
            "PadX will delete Windows history items aged 24 hours or more, including existing and pinned items. This applies across apps and cannot be undone.", "Enable cleanup"))
        {
            AutoCleanup.IsChecked = false;
            return;
        }
        try
        {
            cleanup.SetEnabled(enabled);
            Warning.Text = cleanup.Warning;
        }
        catch (Exception)
        {
            AutoCleanup.IsChecked = cleanup.Enabled;
            Warning.Text = "Could not save your cleanup preference.";
        }
    }
}
