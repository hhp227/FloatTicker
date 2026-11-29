namespace StockFloat.Domain.Interfaces;

/// <summary>Optional provider capability: skip the current backoff wait and reconnect now (network/power resume).</summary>
public interface IReconnectable
{
    void ReconnectNow();
}
