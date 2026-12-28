using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using PadX.App.Services;
using System.Windows.Media.Imaging;
using System.Windows.Automation;
using Windows.ApplicationModel.DataTransfer;

namespace PadX.App.Views;

internal partial class ClipboardPanel : UserControl
{
    private const int RowHeight = 52;
    private readonly List<HistoryEntry> review = [];
    private int copiedIndex;
    private readonly Dictionary<HistoryEntry, ImageSource?> thumbnails = [];
    private int generation;
    private const int Capacity = 5;
    private sealed record Line(TextBlock Icon, TextBlock Label, Image Thumbnail, Button Delete);
    private readonly Line[] lines = new Line[Capacity];
    private int previousFirst = -1;

    public ClipboardPanel()
    {
        InitializeComponent();
        MouseWheel += (_, args) =>
        {
            if (review.Count <= Capacity) return;
            int first = Math.Clamp(previousFirst - Math.Sign(args.Delta), 0, review.Count - Capacity);
            Draw(review, copiedIndex, first);
            args.Handled = true;
        };
        for (int i = 0; i < Capacity; i++)
        {
            var icon = new TextBlock
            {
                Width = 28, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 15, VerticalAlignment = VerticalAlignment.Center
            };
            var label = new TextBlock
            {
                FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
                MaxHeight = 40, LineHeight = 19, LineStackingStrategy = LineStackingStrategy.BlockLineHeight
            };
            var thumbnail = new Image { Width = 28, Height = 30, Stretch = Stretch.Uniform };
            var media = new Grid { Children = { icon, thumbnail }, Margin = new Thickness(0, 0, 7, 0) };
            var delete = new Button { Style = (Style)FindResource("DeleteClip"), Margin = new Thickness(5, 0, 0, 0),
                ToolTip = "Remove from Windows clipboard history" };
            DockPanel.SetDock(delete, Dock.Right);
            int row = i;
            delete.Click += (_, _) => Delete(row);
            lines[i] = new Line(icon, label, thumbnail, delete);
            Rows.Children.Add(new DockPanel
            {
                Height = RowHeight, Margin = new Thickness(12, 0, 6, 0), Children = { delete, media, label }
            });
        }
    }

    public void ShowEntries(IReadOnlyList<HistoryEntry> entries, int index)
    {
        if (review.Count > 0 || Notice.IsVisible) Clear();
        Hint.Text = entries[index].CanCopy ? "Lift to copy   ·   Two fingers to cancel" : "Unsupported format   ·   Lift to close";
        Draw(entries, index, Math.Clamp(index - Capacity / 2, 0, Math.Max(0, entries.Count - Capacity)));
    }

    public void Review(IReadOnlyList<HistoryEntry> entries, int index)
    {
        review.AddRange(entries);
        copiedIndex = index;
        Hint.Text = review.Count > Capacity ? "Copied   ·   Scroll to see more" : "Copied";
        Draw(review, index, Math.Clamp(index - Capacity / 2, 0, Math.Max(0, review.Count - Capacity)));
    }

    private void Delete(int row)
    {
        int index = previousFirst + row;
        if (index < 0 || index >= review.Count) return;
        var entry = review[index];
        if (!WindowsHistoryCleanup.Delete(entry.Native))
        {
            Hint.Text = "Windows couldn’t remove this item.";
            return;
        }
        thumbnails.Remove(entry);
        review.RemoveAt(index);
        if (index == copiedIndex) copiedIndex = -1;
        else if (index < copiedIndex) copiedIndex--;
        if (review.Count == 0)
        {
            Clear();
            ShowNotice("History is empty.");
            return;
        }
        Hint.Text = "Removed from history";
        Draw(review, copiedIndex, Math.Min(previousFirst, Math.Max(0, review.Count - Capacity)));
    }

    private void Draw(IReadOnlyList<HistoryEntry> entries, int index, int first)
    {
        int count = Math.Min(entries.Count, Capacity);
        Position.Text = review.Count == 0 ? $"{index + 1} of {entries.Count}" :
            entries.Count == 1 ? "1 item" : $"{entries.Count} items";
        Highlight.Visibility = index >= first && index < first + count ? Visibility.Visible : Visibility.Hidden;
        for (int i = 0; i < Capacity; i++)
        {
            Rows.Children[i].Visibility = i < count ? Visibility.Visible : Visibility.Collapsed;
            var (icon, label, thumbnail, delete) = lines[i];
            delete.Visibility = review.Count > 0 ? Visibility.Visible : Visibility.Hidden;
            if (i >= count)
            {
                label.Text = "";
                thumbnail.Source = null;
                thumbnail.Tag = null;
                continue;
            }
            AutomationProperties.SetName(delete, $"Remove clipboard item {first + i + 1}");
            var entry = entries[first + i];
            bool active = first + i == index;
            thumbnail.Tag = entry.IsImage ? entry : null;
            if (entry.IsImage && thumbnails.TryAdd(entry, null)) LoadThumbnail(entry, generation);
            thumbnail.Source = thumbnails.GetValueOrDefault(entry);
            icon.Visibility = thumbnail.Source == null ? Visibility.Visible : Visibility.Hidden;
            icon.Text = entry.IsImage ? "\uEB9F" : entry.IsText ? "\uE8A5" : "\uE7BA";
            icon.SetResourceReference(ForegroundProperty, active ? "TextBrush" : "MutedTextBrush");
            label.Text = string.IsNullOrWhiteSpace(entry.Preview) ? "Blank text" : entry.Preview;
            label.SetResourceReference(ForegroundProperty, active ? "TextBrush" : "MutedTextBrush");
            label.FontWeight = FontWeights.Normal;
        }

        double target = (index - first) * RowHeight;
        bool animate = previousFirst >= 0 && SystemParameters.ClientAreaAnimation;
        double from = Marker.Y;
        Marker.Y = target;
        Marker.BeginAnimation(TranslateTransform.YProperty, animate ? Motion(from, target, 125) : null);
        if (animate && previousFirst != first)
            Travel.BeginAnimation(TranslateTransform.YProperty, Motion(9 * Math.Sign(first - previousFirst), 0, 125));
        if (previousFirst < 0) Reveal();
        previousFirst = first;
    }

    public void ShowNotice(string message)
    {
        Position.Visibility = Viewport.Visibility = Visibility.Collapsed;
        Notice.Visibility = Visibility.Visible;
        Notice.Text = message;
        Hint.Text = "Windows clipboard";
        Reveal();
    }

    public void Clear()
    {
        previousFirst = -1;
        generation++;
        review.Clear();
        thumbnails.Clear();
        Notice.Visibility = Visibility.Collapsed;
        Position.Visibility = Viewport.Visibility = Visibility.Visible;
        foreach (var line in lines)
        {
            line.Label.Text = "";
            line.Thumbnail.Source = null;
            line.Thumbnail.Tag = null;
        }
        Travel.BeginAnimation(TranslateTransform.YProperty, null);
        Marker.BeginAnimation(TranslateTransform.YProperty, null);
    }

    private async void LoadThumbnail(HistoryEntry entry, int session)
    {
        if (entry.Native is not ClipboardHistoryItem native) return;
        try
        {
            var reference = await native.Content.GetBitmapAsync();
            using var stream = await reference.OpenReadAsync();
            if (session != generation || !thumbnails.ContainsKey(entry)) return;
            using var input = stream.AsStreamForRead();
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 64;
            image.StreamSource = input;
            image.EndInit();
            image.Freeze();
            thumbnails[entry] = image;
            foreach (var line in lines)
            {
                if (!ReferenceEquals(line.Thumbnail.Tag, entry)) continue;
                line.Thumbnail.Source = image;
                line.Icon.Visibility = Visibility.Hidden;
            }
        }
        catch (Exception)
        {
            // Windows can revoke access or remove the item during the gesture. Keep the image glyph.
        }
    }

    private void Reveal()
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        BeginAnimation(OpacityProperty, Motion(.2, 1, 135));
        RenderTransform.BeginAnimation(TranslateTransform.YProperty, Motion(8, 0, 185));
    }

    private static DoubleAnimation Motion(double from, double to, int ms) =>
        new(from, to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
}
