# Production Worker 独立部署实施计划

## 1. 目标

在 M12 LEAN 集成之前，完成独立、可部署、可持续运行的 MarketData Production Worker。

单个 Worker 进程需要完成以下闭环：

```text
CTP 配置
→ 合约发现
→ Tick 采集
→ 中立事件转换
→ Raw 持久化
→ 1 分钟聚合
→ 多周期派生
→ 启动修复与局部重建
→ Parquet 定时归档
→ 健康监控、重连和优雅退出
```

建议将本计划编号为 M11.5，作为 M11 Consumer API 与 M12 LEAN 集成之间的生产化阶段。

## 2. 当前状态

M0-M11 已完成以下能力：

- FtdcNet.CTP MD/TD 登录。
- CTP 合约查询、Symbol 映射和 CZCE 3/4 位代码处理。
- Trade、Quote、Depth、Instrument State 中立事件。
- Raw Tick DuckDB 批量写入、Checkpoint 和 Replay。
- 1 分钟 OHLCV、累计量差、Reset、Gap 和 Revision。
- 3m、5m、15m、30m、1h 和日线派生。
- Raw Replay 局部重建。
- Parquet/Zstd 分区归档、Catalog 和 SHA-256 验证。
- 自动重连、订阅恢复和累计量基准重置。
- Worker Generic Host、Windows Service、健康文件和优雅关闭骨架。
- HTTP、SSE、gRPC、OpenAPI、DuckDB 和 Parquet 消费接口。

当前主要缺口是：这些能力尚未在 `MarketData.Worker` 中编排成单一长期运行进程。

### 2.1 M11.5 实施状态

Production Worker 编排已经完成，覆盖 TD 合约发现、CTP MD 分片订阅、Raw/1m/EventHub
扇出、启动恢复、派生更新、定时 Parquet 归档、健康状态和 Windows Service 发布。

自动化验证已通过配置、订阅规划、CZCE 映射、重连、Raw/Bar Writer、恢复、归档、
完整事件扇出、API、架构和性能测试。

SimNow 两个代表合约已完成连接、订阅和健康验证；当前前置在验证窗口只返回开盘前
缓存 Tick，没有持续推送交易时段 Tick。因此 30 分钟、完整夜盘和完整日盘稳定性测试
仍需在活跃市场会话重复执行。

## 3. 设计约束

### 3.1 依赖边界

继续维持已有中立边界：

```text
MarketData.Worker
→ MarketData.Adapters.Ctp
→ MarketData.Core
→ MarketData.Aggregation
→ MarketData.Storage
→ MarketData.Persistence.DuckDB
→ MarketData.Archive.Parquet
```

以下项目禁止引用 QuantConnect 或 CTP：

- `MarketData.Core`
- `MarketData.Aggregation`
- `MarketData.Storage`
- `MarketData.Persistence.DuckDB`
- `MarketData.Archive.Parquet`
- `MarketData.Consumer`

CTP 类型只能存在于 `MarketData.Adapters.Ctp` 和明确的 CTP 工具项目。

### 3.2 热路径约束

- Native 回调不得执行文件系统、数据库或 JSON I/O。
- 每个 Instrument 只能由一个稳定 Aggregator Shard 处理。
- Raw、K 线和消费接口使用独立有界 Queue。
- 正常运行不允许静默 Drop。
- Writer 或归档失败必须进入 Faulted，不得继续报告健康。
- 敏感凭据不得写入 Git、日志或健康文件。

## 4. 实施阶段

## 4.1 阶段 A：Worker 配置和秘密加载

### 任务

1. 增强 `WorkerOptions`。
2. 支持 CTP MD/TD 前置机、BrokerID、AppID 和账户配置。
3. 凭据只从以下位置读取：
   - 环境变量。
   - Windows Service 环境变量。
   - 未入库的 `%LOCALAPPDATA%` 配置。
   - 显式命令行参数。
4. 增加配置验证和启动失败原因。
5. 禁止将 Password、AuthCode 或完整 UserID 写入日志。

推荐配置：

```json
{
  "MarketData": {
    "DatabasePath": "data\\market-data.duckdb",
    "ArchivePath": "archive",
    "HealthPath": "health\\worker.json",
    "MdShards": 1,
    "Instruments": ["rb2612", "au2702"],
    "RawQueueCapacity": 100000,
    "BarQueueCapacity": 10000,
    "BatchSize": 2000,
    "HealthIntervalSeconds": 5,
    "ArchiveSchedule": "00:30"
  }
}
```

### 验收

- 缺少凭据时启动明确失败。
- 健康文件、日志和异常消息不包含敏感值。
- 同一配置可用于控制台运行和 Windows Service。

## 4.2 阶段 B：合约发现和订阅计划

### 任务

1. Worker 启动 `FtdcTdSession`。
2. 完成认证、登录和结算确认。
3. 按配置合约执行 `ReqQryInstrument`。
4. 使用 `CtpSymbolMapper` 建立 `InstrumentCatalog`。
5. 支持 CZCE 3 位/4 位代码解析。
6. 将 CTP 原始代码、ExchangeID 和稳定 InstrumentId 写入 Subscription Plan。
7. 合约不存在时明确失败，不静默选择其他合约。

预期流程：

```text
TD 登录
→ QryInstrument
→ 过滤配置品种
→ CZCE 代码归一化
→ InstrumentCatalog
→ Subscription Plan
```

### 验收

- 至少支持 SHFE `rb/au` 或 DCE `m`。
- 订阅 Plan 包含 CTP 原始代码和中立 InstrumentId。
- 合约不存在、非交易合约或映射冲突有明确错误。

## 4.3 阶段 C：MD Shard 和 Tick Pump

### 任务

1. 创建 `CtpMdShardSet`。
2. 按稳定哈希将合约分配到 MD Shard。
3. MD 登录后恢复全部订阅。
4. 启动单消费者 Tick Pump。
5. 每个 Tick 只执行一次 `CtpMarketEventNormalizer`。
6. 生成 Trade、Quote 和 Instrument State Envelope。
7. 记录订阅请求、ACK、首 Tick 和归一化错误。

### 验收

- 同一合约始终由同一 Shard 和 Aggregator 状态处理。
- 断线后重新订阅全部活跃合约。
- Tick 正常运行 Queue Drop 为 0。
- Native 回调不执行 I/O。

## 4.4 阶段 D：Raw、聚合和消费扇出

### 数据流

```text
CtpTickSnapshot
→ 中立 MarketDataEnvelope[]
→ RawMarketDataWriter
→ MinuteBarAggregator
→ MarketEventHub
```

### 任务

1. 将 Raw Envelope 写入独立有界 Queue。
2. Trade/State 进入每合约 Aggregator。
3. 所有中立事件进入 `MarketEventHub`。
4. 增加 Raw、事件和聚合 Queue 指标。
5. 归一化失败不得静默丢弃。
6. 设置每个目标的背压策略和明确错误状态。

### 验收

- 一个 Tick 只归一化一次。
- Raw Store、Aggregator 和 EventHub 接收一致序列。
- 正常运行无 Queue Drop。
- 聚合错误不会破坏后续 Instrument 状态。

## 4.5 阶段 E：1 分钟及派生 Bar 持久化

### 任务

1. 增加异步 `MinuteBarWriter`。
2. 完成 Bar 使用批量写入。
3. Revision 使用 Upsert。
4. Gap、Quality、Open Interest 和 Session 一并持久化。
5. 1 分钟完成时更新受影响的 3m、5m、15m、30m、1h 和日线。
6. 1 分钟 Revision 后重建受影响派生周期。

预期流程：

```text
1m 完成/修订
→ Upsert market_bars_1m
→ 读取受影响交易时段 1m
→ 重建派生 Bar
→ Replace market_bars_derived
```

### 验收

- 1m 完成到 DuckDB P99 小于 1 秒。
- 迟到 Tick 提升 Revision。
- 受影响派生周期同步更新。
- 夜盘交易日归属正确。

## 4.6 阶段 F：启动恢复和数据修复

### 启动流程

```text
打开 DuckDB
→ 读取 Raw Checkpoint
→ 检查未完成分钟和 Gap
→ 必要时局部 Replay
→ Replace 1m
→ 重建派生 Bar
→ 开始实时采集
```

### 任务

1. 读取上一运行的最后时间和 Checkpoint。
2. 检查重启时未完成分钟。
3. 对指定合约和区间执行局部 Rebuild。
4. 重新初始化累计成交量和成交额基线。
5. 避免重复累计量跨进程或跨断线计入。
6. 对无法修复的数据记录 Gap 和 Quality。

### 验收

- 重启不会丢失已确认 Raw Event。
- 重启后首 Tick 只建立基线，不污染成交量。
- 局部修复不影响其他合约。
- Raw 可以确定性重建 1m。

## 4.7 阶段 G：定时 Parquet 归档

### 任务

1. 按交易日自动选择可归档区间。
2. 导出：
   - Raw Events。
   - 1 分钟。
   - 派生 Bar。
3. 按合约、交易日、周期分区。
4. 使用 Zstd 压缩。
5. 校验 Archive Catalog、行数、文件大小和 SHA-256。
6. 归档失败重试并保留可追溯错误。
7. M11.5 不自动删除 DuckDB 热数据。

### 验收

- 完整交易日可独立读取 Raw、1m 和派生 Bar。
- Parquet/DuckDB 范围和行数对账。
- 校验失败不得覆盖已验证归档。

## 4.8 阶段 H：健康和生产保护

健康文件至少包含：

- MD/TD 连接状态。
- 活跃合约和订阅数量。
- 已接收 Tick 数。
- Raw Queue Depth。
- Bar Queue Depth。
- Writer Written/Drop。
- 最后 Tick 时间。
- 最后 1m 完成时间。
- 最后归档交易日。
- Raw Checkpoint。
- 重连次数。
- 最后错误类别。

保护策略：

- Writer 失败进入 Faulted。
- Queue Drop 非零进入 Unhealthy。
- 订阅数为 0 时不得报告 Ready。
- Tick 心跳超时标记行情断流。
- 缺少凭据不得进入采集状态。

### 优雅退出顺序

1. 停止订阅。
2. 断开 MD/TD。
3. 清空 Tick 和 Event Queue。
4. 完成并写入 1m。
5. Checkpoint。
6. 关闭数据库。
7. 更新最终健康状态。

### 验收

- 正常停止时 Queue 清空。
- 未处理异常为 0。
- 健康文件不包含敏感信息。

## 4.9 阶段 I：Windows Service 部署

发布目录：

```text
publish/
├── MarketData.Worker.exe
├── appsettings.json
├── runtimes/win-x64/
├── install-service.ps1
├── uninstall-service.ps1
└── README.md
```

提供：

- 安装服务。
- 设置 delayed-auto 启动。
- 启动、停止、重启。
- 查看健康文件。
- 指定日志、数据库和归档路径。
- 使用环境变量覆盖凭据。

### 验收

- Windows Service 可重复安装和卸载。
- 重启服务后数据状态可恢复。
- 停止时退出码和健康状态可检查。

## 5. 测试计划

### 5.1 单元测试

- Worker 配置验证。
- 合约过滤和缺失合约失败。
- CTP 分片订阅计划。
- Tick 扇出到 Raw、Aggregator 和 EventHub。
- 订阅恢复。
- 断线累计量基线重置。
- Bar Writer Upsert/失败传播。
- Shutdown Queue Drain。

### 5.2 集成测试

- SimNow 两个代表合约。
- Raw → 1m → 派生 → DuckDB。
- Worker 人为重启恢复。
- 断线后订阅恢复。
- 交易日结束 Parquet 归档。
- API 可读取 Worker 写入的数据。

### 5.3 稳定性测试

- 连续运行 30 分钟。
- 完整夜盘。
- 完整日盘。
- 2、10、100 个合约逐级验证。
- Queue Drop 为 0。
- 1m/P95/P99 落盘指标满足基线。
- 无未处理异常。
- 停机 Writer Drain 100%。

## 6. 实施顺序

1. WorkerOptions 和 CTP 配置加载。
2. TD 合约发现与 Catalog 初始化。
3. MD 分片订阅与 Tick Pump。
4. Raw Writer、Aggregator 和 EventHub 接线。
5. 1m Bar Writer。
6. 派生周期重建与持久化。
7. 启动恢复和局部修复。
8. 定时 Parquet 归档。
9. 健康指标和生产保护。
10. Windows Service 部署脚本。
11. SimNow 30 分钟、夜盘和完整日盘验证。

## 7. 最终验收

M11.5 完成前必须同时满足：

- 单个 Worker 可独立启动。
- 至少两个代表合约持续接收 Tick。
- Raw、1m 和派生数据持续落库。
- 断网重连和订阅恢复成功。
- 重启后累计成交量不跨断线。
- Raw 可重建 1m。
- 1m 可重建全部派生周期。
- 交易日数据可生成并验证 Parquet。
- Queue Drop 为 0。
- 优雅退出后 Writer 和数据库没有未完成数据。
- Windows Service 安装、启动、停止和重启可复现。
- 完整交易日稳定运行通过。

完成上述验收后，再开始 M12 LEAN 集成。
