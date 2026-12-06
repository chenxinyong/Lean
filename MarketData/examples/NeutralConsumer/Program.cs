using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;

var baseAddress = args.FirstOrDefault() ?? "http://127.0.0.1:5080";
var instrumentId = args.Length > 1 ? int.Parse(args[1]) : 42;
var apiKey = Environment.GetEnvironmentVariable("MARKETDATA_API_KEY");

using var client = new HttpClient { BaseAddress = new Uri(baseAddress) };
if (!string.IsNullOrWhiteSpace(apiKey))
{
    client.DefaultRequestHeaders.Add("X-API-Key", apiKey);
}

var schema = await client.GetFromJsonAsync<JsonElement>("/api/schema");
Console.WriteLine(
    $"schema core={schema.GetProperty("coreVersion")} " +
    $"archive={schema.GetProperty("archiveVersion")}");

var start = DateTimeOffset.UtcNow.AddDays(-1).ToString("O");
var end = DateTimeOffset.UtcNow.ToString("O");
var bars = await client.GetFromJsonAsync<JsonElement>(
    $"/api/bars?instrumentId={instrumentId}" +
    $"&resolution=Minute&start={Uri.EscapeDataString(start)}" +
    $"&end={Uri.EscapeDataString(end)}");
Console.WriteLine($"historical bars={bars.GetProperty("bars").GetArrayLength()}");

await using var connection = new HubConnectionBuilder()
    .WithUrl(
        new Uri(new Uri(baseAddress), "hub/marketdata"),
        options =>
        {
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                options.Headers.Add("X-API-Key", apiKey);
            }

            options.Transports = HttpTransportType.WebSockets;
        })
    .WithAutomaticReconnect()
    .Build();
await connection.StartAsync();

var subscription = new
{
    instrumentIds = new[] { instrumentId },
    kind = "Quote",
    mode = "Latest"
};
using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
var count = 0;
await foreach (var batch in connection.StreamAsync<JsonElement>(
    "Stream",
    subscription,
    cancellation.Token))
{
    foreach (var tick in batch.GetProperty("ticks").EnumerateArray())
    {
        Console.WriteLine(
            $"instrument={tick.GetProperty("instrumentId").GetInt32()} " +
            $"seq={tick.GetProperty("sequence").GetInt64()} " +
            $"bid={tick.GetProperty("bidPrice1")} " +
            $"ask={tick.GetProperty("askPrice1")}");
        if (++count >= 10)
        {
            return;
        }
    }
}
