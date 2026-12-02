using MarketData.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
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
        options.QueueCapacity > 0 &&
        options.BatchSize > 0 &&
        options.HealthIntervalSeconds > 0,
        "MarketData capacity, batch size, and health interval must be positive.");
builder.Services.AddSingleton<WorkerHealth>();
builder.Services.AddHostedService<MarketDataWorker>();

await builder.Build().RunAsync();
