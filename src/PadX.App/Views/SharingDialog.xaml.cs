using System.Windows;
using Microsoft.Win32;
using PadX.App.ViewModels;
using PadX.Core.Configuration;

namespace PadX.App.Views;

internal partial class SharingDialog : Window, ISharingDialogs
{
    public SharingDialog(SettingsViewModel settings)
    {
        InitializeComponent();
        SourceInitialized += DesktopCaption.UseDarkCaption;
        var model = settings.CreateSharing(this);
        DataContext = model;
        Loaded += async (_, _) => await model.RefreshCommand.ExecuteAsync(null);
        Closing += (_, args) => args.Cancel = model.Busy;
    }

    public string? PickFile(bool export)
    {
        FileDialog dialog = export
            ? new SaveFileDialog { Title = "Export configuration to a new file", FileName = "PadX.padx", OverwritePrompt = false }
            : new OpenFileDialog { Title = "Review configuration", CheckFileExists = true };
        dialog.Filter = "PadX configuration (*.padx)|*.padx";
        dialog.DefaultExt = ".padx";
        dialog.AddExtension = true;
        dialog.DereferenceLinks = false;
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    public (string, string)? EditPreset(PresetInfo? existing)
    {
        var editor = new PresetNameDialog(existing) { Owner = this };
        return editor.ShowDialog() == true ? editor.Values : null;
    }

    public bool Confirm(string title, string message, string action) =>
        ConfigurationDialog.Confirm(this, title, message, action);
}
