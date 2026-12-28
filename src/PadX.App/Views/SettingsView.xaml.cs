using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using PadX.Core;
using PadX.Presentation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using PadX.App.ViewModels;
using PadX.Core.Configuration;

namespace PadX.App.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        DataContextChanged += async (_, args) =>
        {
            if (args.OldValue is SettingsViewModel previous)
                await previous.FlushAsync();
        };
        Unloaded += async (_, _) =>
        {
            if (DataContext is SettingsViewModel settings)
                await settings.FlushAsync();
        };
    }

    private async void SaveSwitch(object sender, RoutedEventArgs args)
    {
        if (DataContext is SettingsViewModel settings && sender is ToggleButton toggle &&
            toggle.GetBindingExpression(ToggleButton.IsCheckedProperty) is { } binding)
        {
            binding.UpdateSource();
            await settings.FlushAsync();
        }
    }

    private async void ManagePresets(object sender, RoutedEventArgs args)
    {
        if (DataContext is not SettingsViewModel settings) return;
        await settings.FlushAsync();
        if (!IsLoaded) return;
        if (settings.IsDirty || settings.NeedsReload)
        {
            ConfigurationDialog.ShowError("Review settings", "Resolve unsaved settings or reload them before managing presets.");
            return;
        }
        new SharingDialog(settings) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    private void ManageClipboard(object sender, RoutedEventArgs args)
    {
        if (Application.Current is App { HistoryCleanup: { } cleanup })
            new ClipboardManagerDialog(cleanup) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    private void PickAccent(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel settings)
            return;
        using var picker = new System.Windows.Forms.ColorDialog { FullOpen = true };
        if (WidgetDesign.IsAccent(settings.WidgetAccent))
            picker.Color = System.Drawing.ColorTranslator.FromHtml(settings.WidgetAccent);
        if (picker.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            settings.WidgetAccent = $"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}";
    }

    private void OpenPlacement(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel settings)
            return;

        var dialog = new WidgetPlacementDialog(settings) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true && dialog.Anchor is { } anchor)
            settings.PlaceWidget(anchor, dialog.Rotated, dialog.SavedWidth, dialog.SavedHeight);
    }
}

public sealed class PaletteStripConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values is not [WidgetPalette palette, string action])
            return Brushes.Transparent;

        var colors = LevelWidget.PaletteColors(palette, action == DefaultSlideConfiguration.Brightness);
        var strip = new LinearGradientBrush { StartPoint = new Point(0, .5), EndPoint = new Point(1, .5) };
        string[] bands = [colors.End, colors.Tile, colors.Rail, colors.Accent];
        for (int i = 0; i < bands.Length; i++)
        {
            var color = (Color)ColorConverter.ConvertFromString(bands[i]);
            strip.GradientStops.Add(new GradientStop(color, i / 4d));
            strip.GradientStops.Add(new GradientStop(color, (i + 1) / 4d));
        }
        strip.Freeze();
        return strip;
    }

    public object[] ConvertBack(object value, Type[] types, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
