using System.Windows;
using System.Windows.Input;
using StockFloat.App.ViewModels;

namespace StockFloat.App.Views;

/// <summary>Detail chart popup opened by clicking a row in the main window.</summary>
public partial class ChartWindow : Window
{
    public ChartWindow()
    {
        InitializeComponent();
        Closed += (_, _) => (DataContext as IDisposable)?.Dispose();
    }

    /// <summary>Shows another row in the same popup.</summary>
    public void SetDetail(ChartDetailViewModel vm)
    {
        (DataContext as IDisposable)?.Dispose();
        DataContext = vm;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void CostBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            Dispatcher.BeginInvoke(() =>
            {
                CostBox.Focus();
                CostBox.SelectAll();
            });
        }
    }

    private void Close_Executed(object sender, ExecutedRoutedEventArgs e) => Close();
}
