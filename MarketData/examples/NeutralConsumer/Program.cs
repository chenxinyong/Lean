using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

var baseAddress = args.FirstOrDefault() ?? "http://127.0.0.1:5080";
var instrumentId = args.Length > 1 ? int.Parse(args[1]) : 42;
using var client = new HttpClient { BaseAddress = new Uri(baseAddress) };
var schema = await client.GetFromJsonAsync<JsonElement>(
    "/api/schema");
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

using var response = await client.GetAsync(
    $"/api/stream?instrumentId={instrumentId}&kind=Quote",
    HttpCompletionOption.ResponseHeadersRead);
response.EnsureSuccessStatusCode();
await using var stream = await response.Content.ReadAsStreamAsync();
using var reader = new StreamReader(stream, Encoding.UTF8);
var count = 0;
while (count < 10)
{
    var line = await reader.ReadLineAsync();
    if (line is null)
    {
        break;
    }

    if (line.StartsWith("data: ", StringComparison.Ordinal))
    {
        Console.WriteLine(line[6..]);
        count++;
    }
}
