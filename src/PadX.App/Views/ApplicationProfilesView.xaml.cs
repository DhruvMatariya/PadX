using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using PadX.App.ViewModels;

namespace PadX.App.Views;

public partial class ApplicationProfilesView : UserControl
{
    public ApplicationProfilesView() => InitializeComponent();

    private void AssignmentsVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (args.NewValue is true && SystemParameters.ClientAreaAnimation)
            ((FrameworkElement)sender).BeginAnimation(OpacityProperty,
                new DoubleAnimation(.3, 1, TimeSpan.FromMilliseconds(160)) { FillBehavior = FillBehavior.Stop });
    }

    private void NewProfile(object sender, RoutedEventArgs args)
    {
        if (DataContext is not ApplicationProfilesViewModel vm || !vm.CreateProfileCommand.CanExecute(null))
            return;
        var dialog = new ProfileNameDialog(null) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true || !vm.CreateProfileCommand.CanExecute(null))
            return;

        vm.SelectedApplication = null;
        vm.Search = "";
        vm.CreateProfileCommand.Execute(null);
        vm.DisplayName = dialog.ProfileName;
        AppSearch.Focus();
    }

    private void RenameProfile(object sender, RoutedEventArgs args)
    {
        if (DataContext is not ApplicationProfilesViewModel vm ||
            sender is not Button { DataContext: ProfileListItem item } || item.IsFallback)
            return;
        var dialog = new ProfileNameDialog(item.Profile.DisplayName) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true && vm.Profiles.Contains(item) && vm.CanSelect && !vm.HasConflict)
        {
            vm.SelectedProfile = item;
            vm.DisplayName = dialog.ProfileName;
        }
    }

    private void DeleteProfile(object sender, RoutedEventArgs args)
    {
        if (DataContext is not ApplicationProfilesViewModel vm ||
            sender is not Button { DataContext: ProfileListItem item } || item.IsFallback)
            return;
        vm.SelectedProfile = item;
        if (vm.SelectedProfile == item && vm.DeleteProfileCommand.CanExecute(null))
            vm.DeleteProfileCommand.Execute(null);
    }
}
