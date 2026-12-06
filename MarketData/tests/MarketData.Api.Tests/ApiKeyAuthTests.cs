using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using MarketData.Abstractions;
using MarketData.Api;
using MarketData.Consumer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace MarketData.Api.Tests;

public sealed class ApiKeyAuthTests
{
    private const string FullKey = "full-test-key";
    private const string ReadOnlyKey = "read-test-key";

    [Test]
    public async Task RejectsMissingApiKey()
    {
        using var factory = new ApiKeyApiFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/schema");

        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(
            response.Headers.WwwAuthenticate.ToString(),
            Does.Contain("ApiKey"));
    }

    [Test]
    public async Task ReadKeyCanReadButCannotStream()
    {
        using var factory = new ApiKeyApiFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-API-Key", ReadOnlyKey);

        var schema = await client.GetAsync("/api/schema");
        var stream = await client.GetAsync(
            "/api/stream?instrumentId=42&kind=Quote");

        Assert.Multiple(() =>
        {
            Assert.That(schema.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(
                stream.StatusCode,
                Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task FullKeyCanStreamServerSentEvents()
    {
        using var factory = new ApiKeyApiFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-API-Key", FullKey);

        using var response = await client.GetAsync(
            "/api/stream?instrumentId=42&kind=Quote",
            HttpCompletionOption.ResponseHeadersRead);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body, Does.Contain("event: Quote"));
            Assert.That(body, Does.Contain("data:"));
        });
    }

    [Test]
    public async Task SignalRRequiresKeyAndStreamsWithFullKey()
    {
        using var factory = new ApiKeyApiFactory();
        using var client = factory.CreateClient();

        var negotiateWithoutKey = await client.PostAsync(
            "/hub/marketdata/negotiate?negotiateVersion=1",
            content: null);
        Assert.That(
            negotiateWithoutKey.StatusCode,
            Is.EqualTo(HttpStatusCode.Unauthorized));

        await using var connection = new HubConnectionBuilder()
            .WithUrl(
                new Uri(factory.Server.BaseAddress, "hub/marketdata"),
                options =>
                {
                    options.HttpMessageHandlerFactory =
                        _ => factory.Server.CreateHandler();
                    options.Headers.Add("X-API-Key", FullKey);
                    options.Transports = HttpTransportType.LongPolling;
                })
            .AddJsonProtocol(options =>
                options.PayloadSerializerOptions.Converters.Add(
                    new JsonStringEnumConverter()))
            .Build();
        await connection.StartAsync();

        using var cancellation = new CancellationTokenSource(
            TimeSpan.FromSeconds(10));
        var events = new List<MarketDataEnvelope>();
        await foreach (var marketEvent in connection.StreamAsync<MarketDataEnvelope>(
            "Stream",
            (int?)42,
            (MarketEventKind?)MarketEventKind.Quote,
            cancellation.Token))
        {
            events.Add(marketEvent);
            break;
        }

        Assert.That(events, Has.Count.EqualTo(1));
        Assert.That(events[0].Header.Kind, Is.EqualTo(MarketEventKind.Quote));
    }

    private static string Hash(string value) =>
        "sha256:" + Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(value)))
            .ToLowerInvariant();

    private sealed class ApiKeyApiFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                configuration.AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["ApiKey:Enabled"] = "true",
                        ["ApiKey:HeaderName"] = "X-API-Key",
                        ["ApiKey:Keys:0:Name"] = "full",
                        ["ApiKey:Keys:0:Hash"] = Hash(FullKey),
                        ["ApiKey:Keys:0:Scopes:0"] = "marketdata.read",
                        ["ApiKey:Keys:0:Scopes:1"] = "marketdata.stream",
                        ["ApiKey:Keys:1:Name"] = "read",
                        ["ApiKey:Keys:1:Hash"] = Hash(ReadOnlyKey),
                        ["ApiKey:Keys:1:Scopes:0"] = "marketdata.read"
                    });
            });
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IMarketDataConsumer>(
                    new FakeMarketDataConsumer());
                services.AddSingleton<IMarketDataArchiveService>(
                    new FakeArchiveService());
            });
        }
    }

    private sealed class FakeMarketDataConsumer : IMarketDataConsumer
    {
        public ValueTask<MarketDataSchemaInfo> GetSchemaAsync(
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(new MarketDataSchemaInfo(
                1,
                1,
                Enum.GetNames<MarketEventKind>(),
                Enum.GetNames<BarResolution>(),
                ["json", "sse", "signalr", "grpc", "parquet"]));

        public async IAsyncEnumerable<MarketDataEnvelope> StreamAsync(
            InstrumentId? instrument,
            MarketEventKind? kind,
            [System.Runtime.CompilerServices.EnumeratorCancellation]
            CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield return new MarketDataEnvelope(
                new MarketEventHeader(
                    instrument ?? new InstrumentId(42),
                    DateTimeOffset.UtcNow,
                    DateTimeOffset.UtcNow,
                    1,
                    kind ?? MarketEventKind.Quote,
                    "test",
                    DataQuality.Complete),
                new QuoteEvent(99m, 2, 101m, 3));
        }

        public ValueTask<IReadOnlyList<MarketBar>> GetBarsAsync(
            InstrumentId instrument,
            BarResolution resolution,
            DateTimeOffset start,
            DateTimeOffset end,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<MarketBar>>([]);
    }

    private sealed class FakeArchiveService : IMarketDataArchiveService
    {
        public ValueTask<MarketBarListResponse> GetBarsAsync(
            int instrumentId,
            DateOnly tradingDay,
            string resolution,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(new MarketBarListResponse(
                instrumentId,
                resolution,
                new DateTimeOffset(
                    tradingDay.ToDateTime(TimeOnly.MinValue),
                    TimeSpan.Zero),
                new DateTimeOffset(
                    tradingDay.AddDays(1).ToDateTime(TimeOnly.MinValue),
                    TimeSpan.Zero),
                []));
    }
}
