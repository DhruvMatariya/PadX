using System.Windows;
using System.Windows.Controls;

namespace PadX.App.Views;

public partial class ProfileNameDialog : Window
{
    public ProfileNameDialog(string? current)
    {
        InitializeComponent();
        Title = current == null ? "New profile" : "Rename profile";
        Hint.Text = current == null ? "Next, assign one or more apps and save your profile."
            : "Select Save on the profiles page to apply your changes.";
        Accept.Content = current == null ? "Assign apps" : "Rename";
        NameField.Text = current ?? "";
        NameField.SelectAll();
    }

    public string ProfileName => NameField.Text.Trim();
    private void CheckName(object sender, TextChangedEventArgs args) =>
        Accept.IsEnabled = !string.IsNullOrWhiteSpace(ProfileName);
    private void Confirm(object sender, RoutedEventArgs args) => DialogResult = true;
}
