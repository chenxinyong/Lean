namespace MarketData.Worker;

public sealed class WorkerOptions
{
    public const string SectionName = "MarketData";

    public required string DatabasePath { get; set; }

    public required string HealthPath { get; set; }

    public string ArchivePath { get; set; } = "archive";

    public string? BrokerId { get; set; }

    public string? UserId { get; set; }

    public string? Password { get; set; }

    public string? AppId { get; set; }

    public string? AuthCode { get; set; }

    public string? MdFront { get; set; }

    public string? TdFront { get; set; }

    public string? ContractCachePath { get; set; }

    public bool AllowContractCacheFallback { get; set; } = true;

    public string[] Instruments { get; set; } = [];

    public bool AutoDiscover { get; set; }

    public string[] AutoDiscoverExchanges { get; set; } = [];

    public int UniverseRefreshMinutes { get; set; } = 30;

    public int ExpiryGraceDays { get; set; } = 1;

    public int MaxInstruments { get; set; } = 2000;

    public int SubscriptionBatchSize { get; set; } = 100;

    public int MaxConsecutiveRejections { get; set; } = 100;

    public string UniverseRegistryPath { get; set; } =
        "data/universes/futures.json";

    public string QualityReportPath { get; set; } = "quality";

    public string TradingCalendarPath { get; set; } = "data/calendars";

    public int MdShards { get; set; } = 1;

    public int RawQueueCapacity { get; set; } = 100_000;

    public int BarQueueCapacity { get; set; } = 10_000;

    public int BatchSize { get; set; } = 2_000;

    public int HealthIntervalSeconds { get; set; } = 5;

    public int ReconnectInitialMilliseconds { get; set; } = 1_000;

    public int ReconnectMaximumMilliseconds { get; set; } = 30_000;

    public string ArchiveSchedule { get; set; } = "00:30";

    public bool ValidateCtpSecrets { get; set; } = true;
}
