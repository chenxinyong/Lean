namespace MarketData.Adapters.Ctp;

public sealed record CtpSettings
{
    public required string BrokerId { get; init; }

    public required string UserId { get; init; }

    public required string Password { get; init; }

    public required string MarketDataFrontAddress { get; init; }

    public required string TradingFrontAddress { get; init; }

    public string? AppId { get; init; }

    public string? AuthCode { get; init; }

    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(BrokerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(UserId);
        ArgumentException.ThrowIfNullOrWhiteSpace(Password);
        ArgumentException.ThrowIfNullOrWhiteSpace(MarketDataFrontAddress);
        ArgumentException.ThrowIfNullOrWhiteSpace(TradingFrontAddress);

        if (!string.IsNullOrWhiteSpace(AppId) != !string.IsNullOrWhiteSpace(AuthCode))
        {
            throw new InvalidOperationException(
                "AppId and AuthCode must either both be provided or both be omitted.");
        }
    }
}
