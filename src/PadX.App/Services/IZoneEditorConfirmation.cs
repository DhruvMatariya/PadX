namespace PadX.App.Services;

internal interface IZoneEditorConfirmation
{
    bool Confirm(string title, string message);
}
