using System.Text.Json.Serialization;
using MarketData.Consumer;
using Microsoft.AspNetCore.Http.Json;

namespace MarketData.Api;

public static class MarketDataApiExtensions
{
    public static IServiceCollection AddMarketDataApi(
        this IServiceCollection services)
    {
        services.AddOpenApi();
        services.AddValidation();
        services.AddProblemDetails();
        services.AddExceptionHandler<Middleware.ApiExceptionHandler>();
        services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.Converters.Add(
                new JsonStringEnumConverter()));
        services.AddSingleton<IMarketDataConsumer, InProcessMarketDataConsumer>();
        services.AddScoped<IMarketDataQueryService, MarketDataQueryService>();
        services.AddScoped<IMarketDataArchiveService, MarketDataArchiveService>();
        services.AddGrpc();
        return services;
    }

    public static WebApplication MapMarketDataApi(
        this WebApplication app)
    {
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.MapOpenApi();
        app.MapMarketDataEndpoints();
        app.MapGrpcService<GrpcMarketDataFeedService>();
        return app;
    }
}
