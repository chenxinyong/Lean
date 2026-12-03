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

    public override string ToString() =>
        $"CtpSettings {{ BrokerId = {BrokerId}, " +
        $"UserId = {Mask(UserId)}, Password = [REDACTED], " +
        $"MarketDataFrontAddress = {MarketDataFrontAddress}, " +
        $"TradingFrontAddress = {TradingFrontAddress}, " +
        $"AppId = {Mask(AppId)}, AuthCode = [REDACTED] }}";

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

    private static string Mask(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "<not-configured>";
        }

        var visible = Math.Min(2, value.Length);
        return value[..visible] + new string('*', Math.Max(2, value.Length - visible));
    }
}
