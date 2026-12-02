namespace MarketData.Worker;

public sealed class WorkerOptions
{
    public const string SectionName = "MarketData";

    public required string DatabasePath { get; set; }

    public required string HealthPath { get; set; }

    public int QueueCapacity { get; set; } = 100_000;

    public int BatchSize { get; set; } = 2_000;

    public int HealthIntervalSeconds { get; set; } = 5;
}
