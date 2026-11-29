using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using StockFloat.App.Services;
using StockFloat.App.ViewModels;
using StockFloat.Domain.Enums;

namespace StockFloat.App.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly SettingsService _settings;
    private readonly IWindowService _windows;
    private readonly WindowPlacementService _placement;
    private readonly DispatcherTimer _tick;

    public MainWindow(MainViewModel vm, SettingsService settings, IWindowService windows, WindowPlacementService placement)
    {
        InitializeComponent();
        _vm = vm;
        _settings = settings;
        _windows = windows;
        _placement = placement;
        DataContext = vm;

        _tick = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => _vm.Tick(), Dispatcher);
        _vm.DisplayModeChanging += (_, next) => _placement.SwitchMode(this, _vm.DisplayMode, next);
        IsVisibleChanged += (_, e) =>
        {
            var visible = (bool)e.NewValue;
            _vm.SetWindowVisible(visible);
            if (visible)
            {
                _tick.Start();
            }
            else
            {
                _tick.Stop();
            }
        };
        Closing += OnClosing;
        _placement.Attach(this, settings.Current.DisplayMode);
    }

    /// <summary>Set by the app during shutdown so Closing is not converted to Hide.</summary>
    public bool IsShuttingDown { get; set; }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            _vm.ToggleModeCommand.Execute(null);
            return;
        }

        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (IsShuttingDown)
        {
            return;
        }

        e.Cancel = true;
        if (_settings.Current.CloseBehavior == CloseBehavior.HideToTray)
        {
            _windows.HideMain();
        }
        else
        {
            _ = _windows.ExitAsync();
        }
    }
}
