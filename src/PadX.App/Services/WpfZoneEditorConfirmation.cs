using PadX.App.Views;

namespace PadX.App.Services;

internal sealed class WpfZoneEditorConfirmation : IZoneEditorConfirmation
{
    public bool Confirm(string title, string message) => ConfigurationDialog.Confirm(title, message);
}
