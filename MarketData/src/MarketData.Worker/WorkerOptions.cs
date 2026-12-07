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

    /// <summary>
    /// 每批订阅等待 CTP 确认的超时秒数，而不是所有批次共用一个超时。
    /// </summary>
    public int SubscriptionTimeoutSeconds { get; set; } = 15;

    /// <summary>
    /// 分片启动错峰间隔，毫秒。全市场多分片时避免同时冲击前置。
    /// </summary>
    public int SubscriptionBatchStaggerMilliseconds { get; set; }

    public int MaxConsecutiveRejections { get; set; } = 100;

    public string UniverseRegistryPath { get; set; } =
        "data/universes/futures.json";

    public string QualityReportPath { get; set; } = "quality";

    /// <summary>
    /// 优雅停止标记文件。外部脚本创建该文件后，Worker 完成队列排空再退出。
    /// </summary>
    public string StopFilePath { get; set; } = "data/worker.stop";

    public string TradingCalendarPath { get; set; } = "data/calendars";

    public int MdShards { get; set; } = 1;

    public int RawQueueCapacity { get; set; } = 100_000;

    public int BarQueueCapacity { get; set; } = 10_000;

    public int BatchSize { get; set; } = 2_000;

    /// <summary>
    /// 是否在分钟线写入后立即重建派生线。全市场高负载时应关闭，
    /// 收盘后或按需重建。
    /// </summary>
    public bool LiveDerivedRebuild { get; set; } = true;

    public int HealthIntervalSeconds { get; set; } = 5;

    /// <summary>
    /// 交易节开始后的无行情告警宽限秒数，避免休市边界误报。
    /// </summary>
    public int StaleTickGraceSeconds { get; set; } = 60;

    public int ReconnectInitialMilliseconds { get; set; } = 1_000;

    public int ReconnectMaximumMilliseconds { get; set; } = 30_000;

    public string ArchiveSchedule { get; set; } = "00:30";

    public bool ValidateCtpSecrets { get; set; } = true;
}
