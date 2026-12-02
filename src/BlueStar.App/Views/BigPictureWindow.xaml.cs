using System.Windows;
using System.Windows.Input;
using BlueStar.App.ViewModels;

namespace BlueStar.App.Views;

public partial class BigPictureWindow : Window
{
    public BigPictureWindow(BigPictureViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        vm.OnExitRequested = () => Close();
        Loaded += async (_, _) => await vm.InitializeAsync().ConfigureAwait(true);
        Closed += (_, _) => vm.Dispose();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not BigPictureViewModel vm) return;

        switch (e.Key)
        {
            case Key.Left:
                vm.MoveLeftCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Right:
                vm.MoveRightCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Enter:
                vm.LaunchSelectedCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.X:
                vm.CycleReFixProfileCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Tab:
                vm.ToggleSectionCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Escape:
            case Key.Back:
                vm.ExitBigPictureCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }
}
