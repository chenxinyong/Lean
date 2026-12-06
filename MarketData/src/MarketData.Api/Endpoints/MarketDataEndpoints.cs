using System.Text.Json;
using MarketData.Abstractions;
using MarketData.Api.Security;
using MarketData.Consumer;
using Microsoft.AspNetCore.Http.HttpResults;

namespace MarketData.Api;

public static class MarketDataEndpoints
{
    public static WebApplication MapMarketDataEndpoints(this WebApplication app)
    {
        app.MapGet(
                "/api/schema",
                async Task<Ok<SchemaResponse>> (
                    IMarketDataConsumer consumer,
                    CancellationToken cancellationToken) =>
                {
                    var schema = await consumer.GetSchemaAsync(cancellationToken);
                    return TypedResults.Ok(new SchemaResponse(
                        schema.CoreVersion,
                        schema.ArchiveVersion,
                        schema.EventKinds,
                        schema.Resolutions,
                        schema.TransportProtocols));
                })
            .WithName("GetMarketDataSchema")
            .WithSummary("Get market-data schema metadata")
            .WithDescription(
                "Returns supported event kinds, resolutions, schema versions, and transports.")
            .Produces<SchemaResponse>(StatusCodes.Status200OK)
            .RequireAuthorization(ApiKeyPolicies.Read);

        app.MapGet(
                "/api/bars",
                async Task<Ok<MarketBarListResponse>> (
                    int instrumentId,
                    string resolution,
                    DateTimeOffset start,
                    DateTimeOffset end,
                    IMarketDataQueryService service,
                    CancellationToken cancellationToken) =>
                {
                    var result = await service.GetBarsAsync(
                        instrumentId,
                        resolution,
                        start,
                        end,
                        cancellationToken);
                    return TypedResults.Ok(result);
                })
            .WithName("GetHistoricalBars")
            .WithSummary("Query historical market bars")
            .WithDescription(
                "Reads one-minute or derived bars for a half-open [start, end) range.")
            .Produces<MarketBarListResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .RequireAuthorization(ApiKeyPolicies.Read);

        app.MapGet(
                "/api/archive/bars",
                async Task<Ok<MarketBarListResponse>> (
                    int instrumentId,
                    DateOnly tradingDay,
                    string resolution,
                    IMarketDataArchiveService service,
                    CancellationToken cancellationToken) =>
                {
                    return TypedResults.Ok(await service.GetBarsAsync(
                        instrumentId,
                        tradingDay,
                        resolution,
                        cancellationToken));
                })
            .WithName("GetArchivedBars")
            .WithSummary("Read bars from a Parquet archive")
            .WithDescription(
                "Locates a verified archive partition by trading day, instrument, and resolution.")
            .Produces<MarketBarListResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .RequireAuthorization(ApiKeyPolicies.Read);

        app.MapGet(
                "/api/stream",
                async (
                    HttpContext httpContext,
                    IMarketDataConsumer consumer,
                    int? instrumentId,
                    string? kind,
                    CancellationToken cancellationToken) =>
                {
                    MarketEventKind? parsedKind = null;
                    if (kind is not null)
                    {
                        if (!Enum.TryParse(
                            kind,
                            ignoreCase: true,
                            out MarketEventKind parsed))
                        {
                            return Results.BadRequest($"不支持的事件类型“{kind}”。");
                        }

                        parsedKind = parsed;
                    }

                    httpContext.Response.Headers.ContentType = "text/event-stream";
                    httpContext.Response.Headers.CacheControl = "no-cache";
                    await httpContext.Response.StartAsync(cancellationToken);
                    await foreach (var marketEvent in consumer.StreamAsync(
                        instrumentId.HasValue ? new InstrumentId(instrumentId.Value) : null,
                        parsedKind,
                        cancellationToken))
                    {
                        var json = JsonSerializer.Serialize(
                            marketEvent,
                            httpContext.RequestServices
                                .GetRequiredService<
                                    Microsoft.Extensions.Options.IOptions<
                                        Microsoft.AspNetCore.Http.Json.JsonOptions>>()
                                .Value
                                .SerializerOptions);
                        await httpContext.Response.WriteAsync(
                            $"id: {marketEvent.Header.Sequence}\n" +
                            $"event: {marketEvent.Header.Kind}\n" +
                            $"data: {json}\n\n",
                            cancellationToken);
                        await httpContext.Response.Body.FlushAsync(cancellationToken);
                    }

                    return Results.Empty;
                })
            .WithName("StreamMarketEvents")
            .WithSummary("Stream neutral market events")
            .WithDescription(
                "Streams server-sent events filtered by optional instrument id and kind.")
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .RequireAuthorization(ApiKeyPolicies.Stream);

        return app;
    }
}
