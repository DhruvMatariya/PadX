using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PadX.App.ViewModels;
using PadX.Core.Configuration;

namespace PadX.App.Views;

public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();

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
