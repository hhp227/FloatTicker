using System.Windows;
using System.Windows.Input;
using StockFloat.App.ViewModels;

namespace StockFloat.App.Views;

public partial class WatchlistManagerWindow : Window
{
    public WatchlistManagerWindow(WatchlistManagerViewModel vm)
    {
        InitializeComponent();
        vm.Confirm = message =>
            MessageBox.Show(this, message, "StockFloat", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
        DataContext = vm;
        Closed += (_, _) => vm.Dispose();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void Close_Executed(object sender, ExecutedRoutedEventArgs e) => Close();
}
