# MarketData Worker Windows Deployment

The Worker hosts the market-data API in the same process. It exposes the HTTP
endpoints on `127.0.0.1:5080` and gRPC on `127.0.0.1:5081` by default, using the
`Kestrel` section of `appsettings.json`. The API shares the Worker's DuckDB
connection and live event hub, so `/api/bars` and `/api/stream` work while the
collector is running.

Do not start the standalone `MarketData.Api` against the same live DuckDB file.
DuckDB allows only one read-write process per database; the standalone API is
intended for offline databases or archive-only queries.

The published Worker requires the ASP.NET Core Runtime in addition to the .NET
Runtime.

## 日志与监控

Worker 使用 MEL + Serilog + OpenTelemetry。默认将中文运行日志写入程序目录下的
`logs\`，按模块和级别分流，按天滚动，保留 14 个文件。日志通过 Serilog
Async sink 写入，不阻塞 CTP 回调线程。

```json
"Serilog": {
  "Path": "logs",
  "RetentionDays": 14,
  "FileSizeLimitBytes": 104857600,
  "MinimumLevel": {
    "Default": "Information",
    "Override": {
      "Microsoft": "Warning",
      "System": "Warning",
      "Microsoft.Hosting.Lifetime": "Warning"
    }
  },
  "Properties": {
    "Application": "MarketData.Worker",
    "Environment": "Production"
  }
},
"Observability": {
  "Enabled": true,
  "Environment": "Production",
  "OtlpEndpoint": ""
}
```

- `Serilog:Path` 为相对路径时按程序目录解析；服务账户需要对该目录有写权限。
- 日志文件：
  - `logs\marketdata\marketdata-yyyyMMdd.log`：行情运行日志（Information+）
  - `logs\ctp\ctp-yyyyMMdd.log`：CTP 模块（当前预留）
  - `logs\system\system-yyyyMMdd.log`：Warning+
  - `logs\system\system-error-yyyyMMdd.log`：Error+
- 日志级别显示为 `[信息]`、`[警告]`、`[错误]`、`[严重]`。
- 日志头带 `[Application/Module]`；关键事件带 `event=3201` 等 EventId；有活动 Span 时带 `trace=... span=...`，可直接关联 OTel 链路。
- 启动参数、CTP 前置（脱敏）、TD 合约发现、订阅计划、连接/重连、拒绝快照、
  队列丢弃、归档、停机排空统计都会记录。
- 每 5 分钟输出一次运行状态：队列深度、写入/丢弃计数、checkpoint、最后
  tick、最后 K 线；交易时段内 60 秒无行情会额外告警。
- Worker 内置的 API 与 Worker 共用同一套日志和 OTel 管道；独立运行
  `MarketData.Api.exe` 时使用自己的管道。

监控端点：

- `GET http://127.0.0.1:5080/health`：Worker 健康时返回 200，异常时返回 503。
- `GET http://127.0.0.1:5080/metrics`：Prometheus 指标，包含
  `marketdata_ticks_received_total`、`marketdata_ticks_rejected_total`、
  `marketdata_reconnects_total`、`marketdata_raw_written_total`、
  `marketdata_raw_dropped_total`、`marketdata_bars_written_total`、
  `marketdata_bars_dropped_total`、`marketdata_archive_duration`、
  `marketdata_raw_queue_depth`、`marketdata_bars_queue_depth`、
  `marketdata_raw_queue_capacity`、`marketdata_bars_queue_capacity`、
  `marketdata_last_tick_age`、`marketdata_worker_healthy`、`marketdata_in_session`、
  `marketdata_shards_expected`、`marketdata_shards_connected`、
  `marketdata_checkpoint`，以及 ASP.NET Core / HttpClient / .NET Runtime 指标。
- 配置 `Observability:OtlpEndpoint` 后，指标和链路通过 gRPC OTLP 导出到
  OpenTelemetry Collector；为空时只使用 Prometheus。

排查时优先搜索 `[严重]`、`[错误]`、`"已断开"`、`"正在重连"`、
`"拒绝行情快照"`、`"交易时段内已"`、`"归档"`，并同时查看 `/health` 和
`marketdata_last_tick_age`。

## Publish

```powershell
powershell -ExecutionPolicy Bypass -File tools\deploy\publish-worker.ps1
```

The command publishes `publish\worker`, including the service scripts.

## Configure

Edit `publish\worker\appsettings.json` for non-secret settings such as:

- DuckDB, Parquet archive, and health paths.
- MD shard count.
- instrument list.
- queue, batch, archive, and retry settings.

Set CTP secrets as machine-level environment variables (or for the dedicated
service account). The default `sc.exe` installation runs as `LocalSystem`, which
reads machine-level variables, not the variables of the administrator who
installed the service:

```text
SIMNOW_BROKER_ID
SIMNOW_USER_ID
SIMNOW_PASSWORD
SIMNOW_MD_FRONT
SIMNOW_TD_FRONT
SIMNOW_APP_ID
SIMNOW_AUTH_CODE
```

Do not put CTP credentials in `appsettings.json` or this repository.

## Install

Run PowerShell as Administrator from the published directory:

```powershell
.\install-service.ps1
Start-Service MarketDataWorker
Get-Content .\health\worker.json
```

## Stop and uninstall

```powershell
Stop-Service MarketDataWorker
.\uninstall-service.ps1
```

The Worker drains Raw and minute-bar queues before closing DuckDB.
