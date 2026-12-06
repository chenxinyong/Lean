using System.Text.Json.Serialization;
using MarketData.Api.Hubs;
using MarketData.Api.Security;
using MarketData.Consumer;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Configuration;

namespace MarketData.Api;

public static class MarketDataApiExtensions
{
    public static IServiceCollection AddMarketDataApi(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddOpenApi();
        services.AddValidation();
        services.AddProblemDetails();
        services.AddExceptionHandler<Middleware.ApiExceptionHandler>();
        services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.Converters.Add(
                new JsonStringEnumConverter()));
        services.AddOptions<ApiKeyOptions>()
            .Bind(configuration.GetSection(ApiKeyOptions.SectionName))
            .Validate(
                options => !options.Enabled ||
                    (options.Keys.Length > 0 &&
                     options.Keys.All(key =>
                         !string.IsNullOrWhiteSpace(key.Hash))),
                "ApiKey.Enabled=true requires at least one hashed key.")
            .ValidateOnStart();
        services.AddAuthentication(ApiKeyAuthenticationDefaults.Scheme)
            .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(
                ApiKeyAuthenticationDefaults.Scheme,
                _ => { });
        services.AddAuthorization(options =>
        {
            options.AddPolicy(
                ApiKeyPolicies.Read,
                policy => policy
                    .RequireAuthenticatedUser()
                    .RequireClaim("scope", ApiKeyPolicies.ReadScope));
            options.AddPolicy(
                ApiKeyPolicies.Stream,
                policy => policy
                    .RequireAuthenticatedUser()
                    .RequireClaim("scope", ApiKeyPolicies.StreamScope));
        });
        services.AddSignalR()
            .AddJsonProtocol(options =>
                options.PayloadSerializerOptions.Converters.Add(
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
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapOpenApi();
        app.MapMarketDataEndpoints();
        app.MapGrpcService<GrpcMarketDataFeedService>();
        app.MapHub<MarketDataHub>("/hub/marketdata");
        return app;
    }
}
