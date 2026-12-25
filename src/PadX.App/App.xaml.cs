using System.Windows;

namespace PadX.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        MainWindow = new MainWindow
        {
            DataContext = new MainWindowViewModel(new FoundationEngine())
        };
        MainWindow.Show();
    }
}
