namespace StockFloat.Domain.Enums;

public enum ConnectionState
{
    Loading = 0,
    Connected,
    Reconnecting,
    Disconnected,
    RateLimited,
    AuthFailed,
}
