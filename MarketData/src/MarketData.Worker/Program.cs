using MarketData.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(
    new HostApplicationBuilderSettings
    {
        Args = args,
        ContentRootPath = AppContext.BaseDirectory
    });
builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "MarketDataWorker";
});
builder.Services
    .AddOptions<WorkerOptions>()
    .BindConfiguration(WorkerOptions.SectionName)
    .Validate(options =>
        !string.IsNullOrWhiteSpace(options.DatabasePath),
        "MarketData:DatabasePath is required.")
    .Validate(options =>
        !string.IsNullOrWhiteSpace(options.HealthPath),
        "MarketData:HealthPath is required.")
    .Validate(options =>
        options.RawQueueCapacity > 0 &&
        options.BarQueueCapacity > 0 &&
        options.BatchSize > 0 &&
        options.HealthIntervalSeconds > 0 &&
        options.MdShards > 0 &&
        options.ReconnectInitialMilliseconds > 0 &&
        options.ReconnectMaximumMilliseconds >=
            options.ReconnectInitialMilliseconds,
        "MarketData capacity, batch size, and health interval must be positive.")
    .Validate(options =>
        options.Instruments.Length > 0,
        "MarketData:Instruments must contain at least one contract.")
    .Validate(options =>
        TimeOnly.TryParse(options.ArchiveSchedule, out _),
        "MarketData:ArchiveSchedule must be a valid time.");
builder.Services.AddSingleton<WorkerHealth>();
builder.Services.AddHostedService<MarketDataWorker>();

await builder.Build().RunAsync();
