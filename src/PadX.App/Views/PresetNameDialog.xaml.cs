using System.Windows;
using PadX.Core.Configuration;

namespace PadX.App.Views;

internal partial class PresetNameDialog : Window
{
    public PresetNameDialog(PresetInfo? existing)
    {
        InitializeComponent();
        SourceInitialized += DesktopCaption.UseDarkCaption;
        Title = existing == null ? "Save preset" : "Rename preset";
        Accept.Content = existing == null ? "Save preset" : "Rename";
        NameField.Text = existing?.Name ?? "";
        NameField.SelectAll();
        Details.Visibility = existing == null ? Visibility.Visible : Visibility.Collapsed;
    }

    public (string, string) Values => (NameField.Text, Description.Text);
    private void Confirm(object sender, RoutedEventArgs args) => DialogResult = true;
}
