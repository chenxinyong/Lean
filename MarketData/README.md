# Market Data Platform

This directory is an independent market-data solution. LEAN and CTP-specific types stay
outside the neutral abstractions, core, aggregation, and storage projects.

## Build M0 components

```powershell
dotnet restore MarketData\MarketData.sln
dotnet build MarketData\MarketData.sln --configuration Release --no-restore
dotnet test MarketData\MarketData.sln --configuration Release --no-build --no-restore
```

## SimNow smoke test

`MarketData.Adapters.Ctp` uses `FtdcNet.CTP 1.5.0`, which is currently supplied from the
local `C:\Works\LocalNuGet` source rather than nuget.org.

Credentials are never stored in this repository. The smoke tool reads them in this order:

1. Command-line options.
2. `SIMNOW_*` environment variables.
3. `%LOCALAPPDATA%\FtdcNet.CTP\collector.json`, which remains outside Git.

Run with the current local configuration:

```powershell
dotnet run --project MarketData\tools\simnow-smoke\SimNowSmoke\SimNowSmoke.csproj `
  --configuration Release
```

Or provide explicit configuration without writing it to disk:

```powershell
dotnet run --project MarketData\tools\simnow-smoke\SimNowSmoke\SimNowSmoke.csproj -- `
  --broker 9999 `
  --user <user> `
  --password <password> `
  --md-front tcp://<md-host>:<port> `
  --td-front tcp://<td-host>:<port> `
  --appid <app-id> `
  --authcode <auth-code>
```

The smoke test is read-only. It verifies MD and TD login, settlement confirmation,
representative future-instrument queries, and one representative market-data subscription.
Using targeted queries avoids SimNow rate limits on repeated full-market queries.

## Instrument catalog and sessions

The neutral `InstrumentCatalog` creates a deterministic integer `InstrumentId` from an
`InstrumentKey`. The CTP adapter retains the front-facing symbol only in a supplier
mapping and canonicalizes CZCE 3-digit contract years when expiry metadata is available.

`ChinaFuturesSessions` supplies the first supported SHFE, DCE, CZCE, INE, and GFEX
schedules. Session matching resolves China market time to regular day sessions, break
periods, night sessions, post-midnight sessions, and the next business trading day.

## Real-time event pipeline

The CTP native callback only copies a fixed depth snapshot into a bounded channel.
`CtpMarketEventNormalizer` converts each snapshot into neutral Trade, Quote, and
InstrumentState envelopes after checking supplier mappings, session membership, trading
day, and event ordering. `CtpEventPipeline` broadcasts the same envelopes to independent
bounded consumer subscriptions and reports consumer drops. `CtpMdShardSet` assigns each
instrument to a stable market-data shard and aggregates queue health metrics.

## Raw DuckDB persistence

`MarketData.Persistence.DuckDB` stores neutral envelopes as versioned raw events. Each
batch uses DuckDB Appender, updates the durable sequence checkpoint, and can be replayed
in exchange-time/sequence order after reopening. `RawMarketDataWriter` owns a bounded
queue, flushes time- or size-based batches away from the native callback, reports drops,
and drains accepted events during shutdown.

Run the persistence tests with:

```powershell
dotnet test MarketData\tests\MarketData.Persistence.DuckDB.Tests\MarketData.Persistence.DuckDB.Tests.csproj `
  --configuration Release
```

## One-minute aggregation

`MinuteBarAggregator` consumes neutral market-data envelopes and maintains independent
per-instrument state. It derives volume and turnover from cumulative CTP-normalized
fields without treating the first snapshot as trade volume, completes bars at the next
event-time minute, and preserves completed bars so late snapshots can produce explicit
revisions. Cumulative resets are represented as gaps and corrected quality rather than
negative volume.

`DuckDbRawMarketDataStore` also implements `IMinuteBarStore`, providing transactional
one-minute upsert and time-range reads from `market_bars_1m`. Trading day, session,
completeness, gap, revision, quality, and schema version are persisted together.

## Rebuild from raw events

`MinuteBarRebuilder` replays an instrument range, orders events by exchange time and
sequence, removes duplicate instrument/sequence/kind records, rebuilds the minute bars,
increments replacement revisions, and atomically replaces only that instrument and
range. Raw events for other instruments and existing bars outside the range are not
modified.

After minute replacement, the rebuild command immediately rebuilds 3m, 5m, 15m, 30m,
1h, and trading-day bars from the persisted one-minute source. A derived row is only
complete when its source range contains a complete bucket; a session-tail bucket is
persisted as partial.

```powershell
dotnet run --project MarketData\tools\rebuild\MarketData.Rebuild\MarketData.Rebuild.csproj -- `
  --database C:\data\market.duckdb `
  --exchange SHFE `
  --product RB `
  --symbol RB2701 `
  --expiry 20270115 `
  --start 2026-12-03T21:00:00+08:00 `
  --end 2026-12-04T02:30:00+08:00
```

## Parquet archive

`MarketData.Archive.Parquet` writes vendor-neutral Raw and Bar rows with Zstd compression.
Partitions use stable `trading_day`, `resolution`, and `instrument_id` paths. The
`archive-catalog.json` records row count, byte count, SHA-256, writer version, source
adapter version, and schema version for each file. Reading methods reconstruct the
original neutral records, while `VerifyAsync` checks every catalog entry.

Export an instrument range without deleting hot DuckDB data:

```powershell
dotnet run --project MarketData\tools\export-parquet\MarketData.Export.Parquet\MarketData.Export.Parquet.csproj -- `
  --database C:\data\market.duckdb `
  --archive C:\data\archive `
  --exchange SHFE `
  --product RB `
  --symbol RB2701 `
  --expiry 20270115 `
  --trading-day 20261203 `
  --start 2026-12-02T20:00:00+08:00 `
  --end 2026-12-03T16:00:00+08:00
```

## Performance validation

The benchmark executable generates deterministic synthetic CTP-style snapshots and
neutral events, then measures:

- CTP snapshot enqueue on a bounded Channel for `struct` and `class` payloads;
- a value-type SPSC ring comparison;
- one-minute aggregation latency;
- DuckDB batch writer throughput and flush P99;
- Raw-event DuckDB replay throughput;
- producer-thread allocation and GC counts.

Run the default 200,000-operation gates with:

```powershell
dotnet run --project MarketData\benchmarks\MarketData.Benchmarks `
  --configuration Release
```

The run writes `market-data-benchmarks.json` beside the executable and exits non-zero
when the documented P99, throughput, allocation, or one-second-to-disk gates regress.

## Worker resilience

`ReconnectController` owns session recreation, exponential reconnect backoff, and
subscription restoration. A disconnected feed resets the per-instrument cumulative
volume/turnover baseline and marks the active minute as a gap so reconnect traffic is
never interpreted as volume accumulated during the outage.

`MarketData.Worker` is a Generic Host and Windows Service. It opens the Raw store
checkpoint before processing, drains the bounded writer during shutdown, and atomically
writes queue, checkpoint, failure, and connection state to
`MarketData:HealthPath`. Install or run the published executable through the host's
Windows Service configuration as `MarketDataWorker`.

## Production Worker

The worker now performs the complete CTP collection lifecycle:

```text
TD discovery
→ InstrumentCatalog and subscription plan
→ MD shard connection and subscription
→ neutral Trade/Quote/State events
→ Raw DuckDB Writer + Minute/Derived Bar Writers + Event Hub
→ startup recovery
→ scheduled Parquet archive
```

Run directly with the configured instrument list and external CTP secrets:

```powershell
dotnet run --project MarketData\src\MarketData.Worker `
  --configuration Release `
  -- `
  --MarketData:Instruments:0 rb2612 `
  --MarketData:Instruments:1 au2612
```

The health file reports MD connection state, active instruments, queue depths,
checkpoint, written/dropped events, reconnect count, rejected snapshots, last tick,
last completed bar, and last archived trading day.

For a production Windows package:

```powershell
powershell -ExecutionPolicy Bypass `
  -File MarketData\tools\deploy\publish-worker.ps1
```

The service installation and credential guidance are in
[tools/deploy/README.md](/C:/Works/Github/Lean/MarketData/tools/deploy/README.md).

## Consumer interfaces

`MarketData.Consumer` exposes in-process streams, schema metadata, and historical bar
queries without LEAN or CTP types. `MarketData.Api` provides:

- `/api/schema`
- `/api/stream` server-sent events with optional instrument and event-kind filters
- `/api/bars` DuckDB-backed minute or derived history
- `/api/archive/bars` verified Parquet archive history
- `/openapi/v1.json`
- gRPC `MarketDataFeed.StreamEvents` and `Schema` on `http://127.0.0.1:5081`

The public Protobuf definition is
[market_data.proto](/C:/Works/Github/Lean/MarketData/src/MarketData.Api/Protos/market_data.proto).
The neutral console example in
[NeutralConsumer](/C:/Works/Github/Lean/MarketData/examples/NeutralConsumer)
uses only HTTP/SSE and JSON, and can be run without referencing MarketData or LEAN
assemblies.

Run the focused CTP catalog, session, and pipeline tests with:

```powershell
dotnet test MarketData\tests\MarketData.Ctp.Tests\MarketData.Ctp.Tests.csproj `
  --configuration Release
```
