using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PadX.App.ViewModels;
using PadX.Core;

namespace PadX.App.Views;

public partial class GesturesView : UserControl
{
    public GesturesView() => InitializeComponent();

    private void ClearShortcut(object sender, RoutedEventArgs e) =>
        ((GestureBindingDraft)((Button)sender).DataContext).Shortcut = null;

    private void RecordShortcut(object sender, RoutedEventArgs e)
    {
        var draft = (GestureBindingDraft)((Button)sender).DataContext;
        var panel = new StackPanel { Margin = new Thickness(20) };
        var dialog = new Window
        {
            Owner = Window.GetWindow(this), Title = "Record Shortcut", Width = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, Background = new SolidColorBrush(Color.FromRgb(28, 33, 43)),
            Content = panel
        };
        panel.Children.Add(new TextBlock { Text = "Press a combination or choose the keys below.", Foreground = Brushes.White });
        var preview = new TextBlock { Foreground = Brushes.White, FontSize = 20, Margin = new Thickness(0, 14, 0, 14) };
        panel.Children.Add(preview);
        var modifiers = new WrapPanel();
        panel.Children.Add(modifiers);
        var boxes = new[] { "Ctrl", "Shift", "Alt", "Win" }.Select(name => new CheckBox
        {
            Content = name, Style = (Style)FindResource("DarkCheckBox"), Margin = new Thickness(0, 0, 10, 10),
            IsChecked = draft.Shortcut?.Modifiers.Split('+').Contains(name) == true
        }).ToArray();
        var keys = new ComboBox { ItemsSource = KeyboardShortcut.Keys.Keys, SelectedItem = draft.Shortcut?.Key,
            Style = (Style)FindResource("DarkDropDown") };
        panel.Children.Add(keys);
        var buttons = new WrapPanel { Margin = new Thickness(0, 16, 0, 0) };
        panel.Children.Add(buttons);
        var confirm = new Button { Content = "Confirm", Style = (Style)FindResource("PrimaryButton") };
        var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("DarkButton"), IsCancel = true };
        buttons.Children.Add(confirm);
        buttons.Children.Add(cancel);
        KeyboardShortcut Candidate() => new(keys.SelectedItem as string ?? "",
            string.Join("+", boxes.Where(b => b.IsChecked == true).Select(b => b.Content)));
        void Refresh()
        {
            var candidate = Candidate();
            confirm.IsEnabled = candidate.Valid();
            preview.Text = confirm.IsEnabled ? candidate.ToString() : "Choose a supported shortcut";
        }
        foreach (var box in boxes)
        {
            modifiers.Children.Add(box);
            box.Click += (_, _) => Refresh();
        }
        keys.SelectionChanged += (_, _) => Refresh();
        dialog.PreviewKeyDown += (_, args) =>
        {
            args.Handled = true;
            var key = args.Key == Key.System ? args.SystemKey : args.Key;
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or
                Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin || args.IsRepeat)
                return;
            var flags = new[] { ModifierKeys.Control, ModifierKeys.Shift, ModifierKeys.Alt, ModifierKeys.Windows };
            for (var i = 0; i < boxes.Length; i++)
                boxes[i].IsChecked = Keyboard.Modifiers.HasFlag(flags[i]);
            keys.SelectedItem = KeyboardShortcut.Keys.FirstOrDefault(p => p.Value == KeyInterop.VirtualKeyFromKey(key)).Key;
            Refresh();
        };
        confirm.Click += (_, _) => dialog.DialogResult = true;
        Refresh();
        if (dialog.ShowDialog() == true && Candidate().Valid())
            draft.Shortcut = Candidate();
    }
}
