using System.Windows;
using System.Windows.Input;
using StockFloat.App.ViewModels;

namespace StockFloat.App.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _vm;

    public SettingsWindow(SettingsViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
    }

    private void ApplyDataSource_Click(object sender, RoutedEventArgs e)
    {
        // PasswordBox does not bind; the key goes straight to the encrypted store and the box is cleared.
        _vm.ApplyDataSourceCommand.Execute(ApiKeyBox.Password);
        ApiKeyBox.Clear();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void Close_Executed(object sender, ExecutedRoutedEventArgs e) => Close();
}
