namespace MarketData.Abstractions;

public enum SessionConnectionState
{
    Stopped,
    Connecting,
    Connected,
    Disconnected,
    Reconnecting,
    Faulted
}
