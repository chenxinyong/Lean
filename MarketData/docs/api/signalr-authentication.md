# MarketData 实时推送与 API Key 认证

本文说明 MarketData.Api / Worker 内置 API 的三种实时数据消费方式、SignalR
服务端到客户端流，以及 API Key 的配置、授权范围、客户端接入和运维要求。

## 1. 传输方式对比

| 传输 | 端点 | 方向 | 适用场景 |
| --- | --- | --- | --- |
| SignalR | `/hub/marketdata` | 服务端到客户端流（客户端可取消、可重连） | 浏览器、.NET 客户端、需要自动重连/多传输回退的场景（推荐） |
| SSE | `/api/stream` | 服务端单向 | 简单 HTTP 客户端、脚本、兼容旧调用方 |
| gRPC | `http://127.0.0.1:5081` `MarketDataFeed.StreamEvents` | 服务端到客户端流 | 低延迟、强类型、跨语言后端服务 |

SignalR 和 gRPC 都支持按 `instrumentId` 与事件类型过滤；SSE 使用查询字符串过滤。
SignalR 的连接由 ASP.NET Core 管理，支持 WebSocket、Server-Sent Events 和
Long Polling 三种底层传输，浏览器无法使用 WebSocket 时自动回退。

SignalR 的服务端方法为：

```csharp
IAsyncEnumerable<MarketDataEnvelope> Stream(
    int? instrumentId,
    MarketEventKind? kind,
    CancellationToken cancellationToken)
```

`instrumentId` 和 `kind` 均可为 `null`，表示不过滤。服务端到客户端流不保证
逐条重传；断线重连后只接收新事件，历史数据请使用 `/api/bars` 或
`/api/archive/bars`。

## 2. 认证与授权模型

### 2.1 API Key 传递方式

服务端按以下顺序读取 API Key：

1. `X-API-Key: <key>` 请求头（推荐，所有 HTTP/gRPC 客户端可用）。
2. `Authorization: ApiKey <key>`。
3. `Authorization: Bearer <key>`（SignalR .NET 客户端默认把 access token
   放在这里；该值仍按 API Key 校验，不解析 JWT）。
4. `access_token=<key>` 查询字符串，仅对 `/hub/marketdata` 生效；用于浏览器
   WebSocket 无法设置自定义请求头的场景。

缺少 Key 返回 `401` 并带 `WWW-Authenticate: ApiKey`；Key 有效但 Scope 不足
返回 `403`。

### 2.2 Scope 与端点

| Scope | 允许访问 |
| --- | --- |
| `marketdata.read` | `/api/schema`、`/api/bars`、`/api/archive/bars` |
| `marketdata.stream` | `/api/stream`（SSE）、`/hub/marketdata`（SignalR）、gRPC `MarketDataFeed` |

建议按调用方最小授权：查询程序只发 `marketdata.read`，实时采集/交易程序只发
`marketdata.stream`。健康端点 `/live`、`/health`、`/metrics` 和
`/openapi/v1.json` 保持匿名，默认只监听 `127.0.0.1`；如需对外暴露，应在反向
代理层限制来源并启用 HTTPS。

### 2.3 默认行为

`ApiKey:Enabled` 默认为 `false`，此时认证处理器返回带全部 Scope 的匿名主体，
现有本地开发和测试无需 Key。生产环境必须显式开启：

- `ApiKey:Enabled=true` 时至少配置一个带 `Hash` 的 Key，否则启动校验失败；
- 仓库和 `appsettings.json` 只保存 SHA-256 哈希，不保存明文 Key；
- 修改 Key 后重启 Worker/API 生效。

## 3. 配置与密钥生成

在 Worker 的 `appsettings.json` 或独立 API 的 `appsettings.Api.json` 中配置：

```json
"ApiKey": {
  "Enabled": true,
  "HeaderName": "X-API-Key",
  "Keys": [
    {
      "Name": "quant-reader",
      "Hash": "sha256:2f1c...（64 位小写十六进制）",
      "Scopes": [ "marketdata.read" ]
    },
    {
      "Name": "live-trader",
      "Hash": "sha256:9a7e...（64 位小写十六进制）",
      "Scopes": [ "marketdata.read", "marketdata.stream" ]
    }
  ]
}
```

使用仓库内的脚本生成随机 Key、哈希和配置片段：

```powershell
.\MarketData\tools\security\new-apikey.ps1 -Name "quant-reader" -Scope read
```

脚本只在内存中生成随机值，明文 Key 仅打印一次，不写磁盘。将明文保存到密码
管理器或密钥管理服务，将 `Hash` 放入配置。也可把哈希放到环境变量，例如：

```powershell
$env:ApiKey__Enabled = "true"
$env:ApiKey__Keys__0__Name = "quant-reader"
$env:ApiKey__Keys__0__Hash = "sha256:..."
$env:ApiKey__Keys__0__Scopes__0 = "marketdata.read"
```

`Hash` 支持带 `sha256:` 前缀或纯十六进制；服务端对每个候选 Key 做 SHA-256
后使用固定时间比较，避免时序侧信道。

## 4. 客户端接入

### 4.1 .NET SignalR 客户端

```csharp
using System.Text.Json.Serialization;
using MarketData.Abstractions;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;

var connection = new HubConnectionBuilder()
    .WithUrl("https://marketdata.example.com/hub/marketdata", options =>
    {
        options.Headers["X-API-Key"] = apiKey;
        options.Transports = HttpTransportType.WebSockets;
    })
    .AddJsonProtocol(options =>
        options.PayloadSerializerOptions.Converters.Add(
            new JsonStringEnumConverter()))
    .WithAutomaticReconnect()
    .Build();

await connection.StartAsync();

await foreach (var marketEvent in connection.StreamAsync<MarketDataEnvelope>(
    "Stream",
    instrumentId: 42,
    kind: MarketEventKind.Quote))
{
    Console.WriteLine(
        $"{marketEvent.Header.Kind} " +
        $"{marketEvent.Header.ExchangeTime:O} " +
        $"{marketEvent.Quote?.AskPrice}");
}
```

- `AddJsonProtocol` + `JsonStringEnumConverter` 与服务端保持一致，使
  `MarketEventKind` 以字符串 `"Quote"` 传输；省略转换器时发送数字枚举值，
  服务端同样可以接收。
- `MarketDataEnvelope` 的属性使用 `init` 访问器，客户端可以正常反序列化。
- 断线后使用 `WithAutomaticReconnect()`；重连成功需要重新调用 `Stream`，
  订阅不会在服务端保留。

### 4.2 浏览器 JavaScript

```html
<script src="https://cdn.jsdelivr.net/npm/@microsoft/signalr@10.0.0/dist/browser/signalr.min.js"></script>
<script>
const connection = new signalR.HubConnectionBuilder()
    .withUrl("/hub/marketdata", {
        accessTokenFactory: () => apiKey
    })
    .withAutomaticReconnect()
    .build();

await connection.start();

const subscription = connection
    .stream("Stream", 42, "Quote")
    .subscribe({
        next: (marketEvent) =>
            console.log(marketEvent.header.kind,
                        marketEvent.quote?.askPrice),
        complete: () => console.log("stream completed"),
        error: (error) => console.error(error)
    });

// 取消订阅
// subscription.dispose();
```

浏览器 WebSocket 不能设置自定义请求头，`accessTokenFactory` 会把 Key 放入
`access_token` 查询参数。**生产环境必须使用 HTTPS**，并确保反向代理不把
完整查询字符串写入访问日志。

### 4.3 SSE（兼容方式）

```powershell
curl.exe -N `
  -H "X-API-Key: $env:MARKETDATA_API_KEY" `
  "http://127.0.0.1:5080/api/stream?instrumentId=42&kind=Quote"
```

SSE 仍是单向流，不支持客户端消息；新客户端建议使用 SignalR。

### 4.4 gRPC

```csharp
using Grpc.Core;
using MarketData.Api.Grpc;

var channel = GrpcChannel.ForAddress("https://marketdata.example.com:5081");
var client = new MarketDataFeed.MarketDataFeedClient(channel);
var metadata = new Metadata { { "x-api-key", apiKey } };

using var call = client.StreamEvents(
    new StreamRequest { InstrumentId = 42, EventKind = 1 },
    metadata: metadata);

await foreach (var marketEvent in call.ResponseStream.ReadAllAsync())
{
    Console.WriteLine($"{marketEvent.EventKind} {marketEvent.Sequence}");
}
```

gRPC 与 HTTP 使用同一套 API Key 和 Scope；gRPC 端点默认是 HTTP/2 明文
`http://127.0.0.1:5081`，生产环境应放在 TLS 终止/反向代理之后。

## 5. 运维与安全

- **只存哈希**：仓库、日志、配置片段中不能出现明文 Key。泄露后删除对应
  `Keys` 条目并重启，再为新调用方生成新 Key。
- **最小权限**：查询与实时流使用不同 Key，分别授予 `marketdata.read` 和
  `marketdata.stream`。
- **HTTPS**：SignalR 的查询字符串 Key、gRPC 元数据都可能被中间链路看到；
  公网或跨主机访问必须启用 TLS。
- **轮换**：支持同时配置多个 Key，可先加入新 Key，切换调用方后再删除旧 Key。
- **审计**：认证主体名称为 `Name` 字段，可在日志/网关中关联调用方；当前认证
  处理器不记录明文 Key。
- **绑定地址**：默认 Kestrel 仅监听 `127.0.0.1`。对外提供服务时，在反向代理
  上限制来源、启用 HTTPS，并避免把 `/metrics` 暴露到公网。

## 6. 验证

API 测试覆盖以下场景（`MarketData/tests/MarketData.Api.Tests/ApiKeyAuthTests.cs`）：

1. 缺少 Key 访问 `/api/schema` 返回 `401` 和 `WWW-Authenticate: ApiKey`；
2. 只有 `marketdata.read` 的 Key 可以查询，访问 `/api/stream` 返回 `403`；
3. 具有 `marketdata.stream` 的 Key 可以接收 SSE；
4. SignalR negotiate 无 Key 返回 `401`；
5. 有效 Key 通过 SignalR 长轮询成功接收 `Quote` 事件。

运行：

```powershell
dotnet test MarketData\tests\MarketData.Api.Tests\MarketData.Api.Tests.csproj `
  --configuration Release
```
