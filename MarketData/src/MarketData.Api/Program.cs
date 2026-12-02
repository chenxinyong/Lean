using System.Text.Json.Serialization;
using MarketData.Abstractions;
using MarketData.Api;
using MarketData.Api.Middleware;
using MarketData.Consumer;
using MarketData.Archive.Parquet;
using MarketData.Core;
using MarketData.Persistence.DuckDB;
using Microsoft.AspNetCore.Http.Json;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOpenApi();
builder.Services.AddValidation();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.Configure<ApiOptions>(
    builder.Configuration.GetSection(ApiOptions.SectionName));
builder.Services.AddSingleton<MarketEventHub>();
builder.Services.AddSingleton<DuckDbRawMarketDataStore>(provider =>
{
    var options = provider
        .GetRequiredService<Microsoft.Extensions.Options.IOptions<ApiOptions>>()
        .Value;
    return new DuckDbRawMarketDataStore(options.DatabasePath);
});
builder.Services.AddSingleton<IMinuteBarStore>(provider =>
    provider.GetRequiredService<DuckDbRawMarketDataStore>());
builder.Services.AddSingleton<IDerivedBarStore>(provider =>
    provider.GetRequiredService<DuckDbRawMarketDataStore>());
builder.Services.AddSingleton<IMarketDataConsumer, InProcessMarketDataConsumer>();
builder.Services.AddScoped<IMarketDataQueryService, MarketDataQueryService>();
builder.Services.AddSingleton<ParquetArchive>(provider =>
{
    var options = provider
        .GetRequiredService<Microsoft.Extensions.Options.IOptions<ApiOptions>>()
        .Value;
    return new ParquetArchive(options.ArchivePath);
});
builder.Services.AddScoped<IMarketDataArchiveService, MarketDataArchiveService>();
builder.Services.AddGrpc();

var app = builder.Build();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.MapOpenApi();
app.MapMarketDataEndpoints();
app.MapGrpcService<GrpcMarketDataFeedService>();
await app.RunAsync();
