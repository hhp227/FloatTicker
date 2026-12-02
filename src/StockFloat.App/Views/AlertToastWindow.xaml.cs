using System.Media;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace StockFloat.App.Views;

/// <summary>
/// In-app notification shown at the bottom-right of the screen. Used instead of the tray balloon, which Windows may
/// silently drop after the first one (notification settings, Focus Assist, coalescing). Every call shows again.
/// </summary>
public partial class AlertToastWindow : Window
{
    private static readonly TimeSpan VisibleFor = TimeSpan.FromSeconds(12);
    private readonly DispatcherTimer _timer;

    public AlertToastWindow()
    {
        InitializeComponent();
        _timer = new DispatcherTimer { Interval = VisibleFor };
        _timer.Tick += (_, _) => Hide();
        SizeChanged += (_, _) => PlaceBottomRight();
        MouseEnter += (_, _) => _timer.Stop(); // keep it while the user is reading
        MouseLeave += (_, _) => _timer.Start();
    }

    /// <summary>Raised when the user clicks the notification body.</summary>
    public event EventHandler? Clicked;

    public void ShowAlert(string title, string body)
    {
        TitleText.Text = title;
        BodyText.Text = body;
        Show();
        PlaceBottomRight();
        _timer.Stop();
        _timer.Start();
        SystemSounds.Asterisk.Play();
    }

    private void PlaceBottomRight()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth - 8;
        Top = area.Bottom - ActualHeight - 8;
    }

    private void Body_Click(object sender, MouseButtonEventArgs e)
    {
        _timer.Stop();
        Hide();
        Clicked?.Invoke(this, EventArgs.Empty);
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        _timer.Stop();
        Hide();
    }
}
