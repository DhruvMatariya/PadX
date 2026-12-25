using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PadX.App.ViewModels;

namespace PadX.App.Controls;

public partial class TouchpadPreview : UserControl
{
    public static readonly DependencyProperty IsEditableProperty = DependencyProperty.Register(
        nameof(IsEditable), typeof(bool), typeof(TouchpadPreview), new PropertyMetadata(false));

    private const double HandleSize = 12;
    private ZoneEditorViewModel? pointerEditor;
    private ZoneEditorViewModel? editingContext;
    private Window? owner;
    private Point pointerStart;
    private Size pointerViewport;
    private bool pointerMoved;

    public TouchpadPreview()
    {
        InitializeComponent();
        AddHandler(PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(OnPointerReleased), handledEventsToo: true);
        AddHandler(LostMouseCaptureEvent, new MouseEventHandler(OnPointerCaptureLost), handledEventsToo: true);
        Loaded += (_, _) =>
        {
            if (IsEditable)
            {
                LayoutUpdated += UpdateHandles;
                owner = Window.GetWindow(this);
                if (owner is not null)
                    owner.Deactivated += OnWindowDeactivated;
                editingContext = DataContext as ZoneEditorViewModel;
                if (editingContext is not null)
                    editingContext.PointerEditDiscarded += OnPointerEditDiscarded;
            }
        };
        Unloaded += (_, _) =>
        {
            LayoutUpdated -= UpdateHandles;
            if (owner is not null)
                owner.Deactivated -= OnWindowDeactivated;
            owner = null;
            if (editingContext is not null)
                editingContext.PointerEditDiscarded -= OnPointerEditDiscarded;
            editingContext = null;
            FinishPointerEdit(commit: false);
        };
    }

    public bool IsEditable
    {
        get => (bool)GetValue(IsEditableProperty);
        set => SetValue(IsEditableProperty, value);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e) => FinishPointerEdit(commit: false);

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        if (!IsEditable || DataContext is not ZoneEditorViewModel editor ||
            e.OriginalSource is not DependencyObject source || Map.ActualWidth <= 0 || Map.ActualHeight <= 0)
            return;

        var edges = FindHandle(source);
        var item = ItemsControl.ContainerFromElement(Map, source) as ListBoxItem;
        var zone = edges == ZoneEdges.None ? item?.DataContext as EditableZone : editor.SelectedZone;
        if (zone is null || !editor.BeginPointerEdit(zone, edges))
            return;

        (item ?? Map.ItemContainerGenerator.ContainerFromItem(zone) as ListBoxItem)?.Focus();
        pointerEditor = editor;
        pointerStart = e.GetPosition(Map);
        pointerViewport = Map.RenderSize;
        pointerMoved = false;
        if (!Mouse.Capture(Map))
            FinishPointerEdit(commit: false);
        e.Handled = true;
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (pointerEditor is null)
            return;
        if (e.LeftButton != MouseButtonState.Pressed || Map.RenderSize != pointerViewport)
            FinishPointerEdit(commit: false);
        else
            UpdatePointer(e.GetPosition(Map));
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, MouseButtonEventArgs e)
    {
        if (pointerEditor is null)
            return;
        if (Map.RenderSize == pointerViewport)
            UpdatePointer(e.GetPosition(Map));
        FinishPointerEdit(commit: Map.RenderSize == pointerViewport && pointerMoved);
        e.Handled = true;
    }

    private void OnPointerCaptureLost(object sender, MouseEventArgs e)
    {
        if (e.OriginalSource == Map && Mouse.Captured != Map)
            FinishPointerEdit(commit: false);
    }

    private void OnPointerEditDiscarded() => FinishPointerEdit(commit: false);

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && pointerEditor is not null)
        {
            FinishPointerEdit(commit: false);
            e.Handled = true;
        }
    }

    private void UpdatePointer(Point current)
    {
        var offset = current - pointerStart;
        pointerMoved |= Math.Abs(offset.X) >= SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(offset.Y) >= SystemParameters.MinimumVerticalDragDistance;
        if (pointerMoved)
            pointerEditor?.UpdatePointerEdit(offset.X / pointerViewport.Width, offset.Y / pointerViewport.Height);
    }

    private void FinishPointerEdit(bool commit)
    {
        var editor = pointerEditor;
        pointerEditor = null;
        if (editor is null)
            return;
        if (Mouse.Captured == Map)
            Mouse.Capture(null);
        editor.EndPointerEdit(commit);
    }

    private ZoneEdges FindHandle(DependencyObject source)
    {
        for (var element = source; element is Visual; element = VisualTreeHelper.GetParent(element))
        {
            if (element is FrameworkElement { Tag: ZoneEdges edges } handle && Handles.Children.Contains(handle))
                return edges;
            if (element == this)
                break;
        }
        return ZoneEdges.None;
    }

    private void UpdateHandles(object? sender, EventArgs e)
    {
        if (DataContext is not ZoneEditorViewModel { CanEdit: true, SelectedZone: { } zone } ||
            Map.ActualWidth < 36 || Map.ActualHeight < 36)
        {
            Handles.Visibility = Visibility.Collapsed;
            return;
        }

        if (Handles.Children.Count == 0)
        {
            AddHandle(ZoneEdges.Left | ZoneEdges.Top, Cursors.SizeNWSE);
            AddHandle(ZoneEdges.Top, Cursors.SizeNS);
            AddHandle(ZoneEdges.Right | ZoneEdges.Top, Cursors.SizeNESW);
            AddHandle(ZoneEdges.Right, Cursors.SizeWE);
            AddHandle(ZoneEdges.Right | ZoneEdges.Bottom, Cursors.SizeNWSE);
            AddHandle(ZoneEdges.Bottom, Cursors.SizeNS);
            AddHandle(ZoneEdges.Left | ZoneEdges.Bottom, Cursors.SizeNESW);
            AddHandle(ZoneEdges.Left, Cursors.SizeWE);
        }

        var bounds = TouchpadLayout.Scale(zone.Geometry, Map.ActualWidth, Map.ActualHeight);
        var (left, right) = HandleSpan(bounds.X, bounds.Width, Map.ActualWidth);
        var (top, bottom) = HandleSpan(bounds.Y, bounds.Height, Map.ActualHeight);
        foreach (FrameworkElement handle in Handles.Children)
        {
            var edges = (ZoneEdges)handle.Tag;
            var x = edges.HasFlag(ZoneEdges.Left) ? left : edges.HasFlag(ZoneEdges.Right) ? right : (left + right) / 2;
            var y = edges.HasFlag(ZoneEdges.Top) ? top : edges.HasFlag(ZoneEdges.Bottom) ? bottom : (top + bottom) / 2;
            Canvas.SetLeft(handle, x - HandleSize / 2);
            Canvas.SetTop(handle, y - HandleSize / 2);
        }
        Handles.Visibility = Visibility.Visible;
    }

    private static (double Near, double Far) HandleSpan(double origin, double length, double limit)
    {
        var half = HandleSize / 2;
        var near = Math.Clamp(origin, half, limit - half);
        var far = Math.Clamp(origin + length, half, limit - half);
        if (far - near >= 2 * HandleSize)
            return (near, far);

        near = Math.Clamp(origin + length / 2 - HandleSize, half, limit - half - 2 * HandleSize);
        return (near, near + 2 * HandleSize);
    }

    private void AddHandle(ZoneEdges edges, Cursor cursor)
    {
        var glyph = new Border { Width = 8, Height = 8, CornerRadius = new(1), BorderThickness = new(1) };
        glyph.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        glyph.SetResourceReference(Border.BorderBrushProperty, "TouchpadSurfaceBrush");
        Handles.Children.Add(new Border
        {
            Width = HandleSize, Height = HandleSize, Background = Brushes.Transparent, Child = glyph,
            Cursor = cursor, Tag = edges, ToolTip = $"Resize {edges.ToString().ToLowerInvariant()}"
        });
    }
}
