using System.Windows;

namespace PadX.App.Views;

public partial class ConfigurationDialog : Window
{
    private ConfigurationDialog(string title, string message, bool isConfirmation)
    {
        InitializeComponent();
        SourceInitialized += DesktopCaption.UseDarkCaption;
        Title = Heading.Text = title;
        Message.Text = message;
        if (!isConfirmation)
        {
            CancelButton.Visibility = Visibility.Collapsed;
            AcceptButton.Content = "_Close";
            AcceptButton.IsDefault = true;
            AcceptButton.Style = (Style)FindResource("PrimaryButton");
        }
        if (Application.Current.MainWindow is { IsVisible: true } owner)
            Owner = owner;
        else
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Loaded += (_, _) => (isConfirmation ? CancelButton : AcceptButton).Focus();
    }

    internal static bool Confirm(string title, string message) =>
        new ConfigurationDialog(title, message, isConfirmation: true).ShowDialog() == true;

    internal static bool Confirm(Window owner, string title, string message, string action)
    {
        var dialog = new ConfigurationDialog(title, message, true) { Owner = owner };
        dialog.AcceptButton.Content = action;
        return dialog.ShowDialog() == true;
    }

    internal static void ShowError(string title, string message) =>
        new ConfigurationDialog(title, message, isConfirmation: false).ShowDialog();

    private void Accept(object sender, RoutedEventArgs e) => DialogResult = true;
}
