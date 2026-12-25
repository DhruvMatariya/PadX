using System.Windows;

namespace PadX.App.Services;

internal sealed class WpfZoneEditorConfirmation : IZoneEditorConfirmation
{
    public bool Confirm(string title, string message) =>
        MessageBox.Show(Application.Current.MainWindow, message, title,
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
}
