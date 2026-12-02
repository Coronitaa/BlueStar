using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BlueStar.App.ViewModels;

namespace BlueStar.App.Controls;

public partial class CommandPaletteOverlay : UserControl
{
    public CommandPaletteOverlay()
    {
        InitializeComponent();
    }

    private void OnOverlayIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                SearchInput.Focus();
                Keyboard.Focus(SearchInput);
                SearchInput.SelectAll();
            }));
        }
    }

    private void OnSearchPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not CommandPaletteViewModel vm) return;

        switch (e.Key)
        {
            case Key.Down:
                vm.MoveSelection(1);
                if (vm.SelectedIndex >= 0 && vm.SelectedIndex < ResultsList.Items.Count)
                    ResultsList.ScrollIntoView(ResultsList.Items[vm.SelectedIndex]);
                e.Handled = true;
                break;
            case Key.Up:
                vm.MoveSelection(-1);
                if (vm.SelectedIndex >= 0 && vm.SelectedIndex < ResultsList.Items.Count)
                    ResultsList.ScrollIntoView(ResultsList.Items[vm.SelectedIndex]);
                e.Handled = true;
                break;
            case Key.Enter:
                vm.ExecuteSelectedCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Escape:
                vm.CloseCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    private void OnItemClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is CommandPaletteViewModel vm && sender is FrameworkElement fe && fe.DataContext is CommandPaletteItem item)
        {
            vm.ExecuteItemCommand.Execute(item);
        }
    }

    private void OnBackdropMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is CommandPaletteViewModel vm)
            vm.CloseCommand.Execute(null);
    }

    private void OnCardMouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
    }
}
