using System.Windows.Threading;

namespace StockFloat.App.Services;

public interface IUiDispatcher
{
    void Post(Action action);
}

/// <summary>Marshals work to the WPF UI thread (network I/O never runs there — constitution III).</summary>
public sealed class UiDispatcher(Dispatcher dispatcher) : IUiDispatcher
{
    public void Post(Action action)
    {
        if (dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.BeginInvoke(action, DispatcherPriority.DataBind);
        }
    }
}
