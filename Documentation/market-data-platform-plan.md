# 中立市场数据平台实施计划

## 1. 目标

建立独立于 LEAN 和 CTP 的高性能行情采集、Tick 存储、K 线聚合和数据分发平台。

首批目标：

- 使用 FtdcNet.CTP 采集国内期货实时行情。
- 生成与供应商无关的 Trade、Quote、Depth 和 Instrument State 事件。
- 从 Tick 生成 1 分钟 K 线。
- 从已完成的 1 分钟 K 线派生 3m、5m、15m、30m、1h 和日线。
- 持久化 Raw Tick、1 分钟和派生 K 线。
- 支持从 Raw Tick 重建数据。
- 兼容股票、期货、期权、外汇、债券和加密资产。
- LEAN 作为消费者和可选导出目标，不进入核心模型依赖。

## 2. 设计约束

### 2.1 强制边界

以下依赖必须满足：

```text
MarketData.Core        不能引用 QuantConnect
MarketData.Core        不能引用 CTP
MarketData.Aggregation 不能引用 QuantConnect
MarketData.Aggregation 不能引用 CTP
MarketData.Storage     不能引用 QuantConnect
MarketData.Storage     不能引用 CTP
```

允许的方向：

```text
MarketData.Adapter.Ctp  -> FtdcNet.CTP + MarketData.Core
MarketData.Export.Lean  -> MarketData.Core + LEAN Contracts
MarketData.Worker       -> Adapter + Core + Aggregation + Storage
```

### 2.2 数据原则

- 1 分钟 K 线是所有更高周期的唯一派生源。
- Raw Tick 是审计、修复和重建基础。
- K 线只使用已定义的交易时段。
- 数据必须包含 Source、Quality、Gap 和 Revision。
- 供应商字段不得进入公共 Schema。
- LEAN Symbol 不得进入公共 Schema。
- 历史数据不得依赖实时进程仍在线。

### 2.3 性能原则

- CTP Native 回调不得执行 I/O。
- 每个 Instrument 只由一个 Aggregator Shard 处理。
- 热路径使用值类型和整数 InstrumentKey。
- 不在每 Tick 中创建 Task、LINQ、JSON、字符串或数据库连接。
- 数据写入与实时聚合解耦。
- 正常运行不允许静默丢 Tick。
- Unsafe、NativeMemory 只在压测证明必要后引入。

## 3. 推荐解决方案结构

```text
MarketData.sln
├── src/
│   ├── MarketData.Abstractions/
│   ├── MarketData.Core/
│   ├── MarketData.Aggregation/
│   ├── MarketData.Storage/
│   ├── MarketData.Persistence.DuckDB/
│   ├── MarketData.Persistence.Parquet/
│   ├── MarketData.Adapters.Ctp/
│   ├── MarketData.Export.Lean/
│   ├── MarketData.Replay/
│   └── MarketData.Worker/
├── tests/
│   ├── MarketData.Core.Tests/
│   ├── MarketData.Aggregation.Tests/
│   ├── MarketData.Storage.Tests/
│   ├── MarketData.Adapters.Ctp.Tests/
│   ├── MarketData.Replay.Tests/
│   └── MarketData.Integration.Tests/
├── benchmarks/
│   └── MarketData.Benchmarks/
└── tools/
    ├── replay/
    ├── rebuild/
    └── export-lean/
```

## 4. 关键交付物

### 4.1 Abstractions

定义：

- `InstrumentKey`
- `InstrumentId`
- `SecurityType`
- `MarketDataEnvelope`
- `TradeEvent`
- `QuoteEvent`
- `DepthEvent`
- `InstrumentStateEvent`
- `MarketBar`
- `BarResolution`
- `TradingSession`
- `DataGap`
- `DataQuality`
- `IMarketDataAdapter`
- `IMarketDataStore`
- `IBarAggregator`

### 4.2 Core

实现：

- Instrument Catalog
- 供应商 Symbol 映射
- Session Calendar
- 市场时间转换
- Event Envelope
- Source Priority
- Quality 规则
- Schema Version

### 4.3 CTP Adapter

实现：

- `FtdcMdAdapter` 会话
- MD 登录、断线和重订阅
- `FtdcTdAdapter` 合约查询
- `CzceInstrumentResolver` 集成
- Tick 快照复制
- Ftdc 字段到中立 Event 的转换
- MD Shard 分片

### 4.4 Aggregation

实现：

- Tick 1 分钟聚合
- 累计成交量差计算
- 累计成交额差计算
- 迟到 Tick 处理
- Bar 水位线和完成判断
- 1 分钟 Revision
- 5m/15m/30m/1h/日线派生
- Session、休市和夜盘规则

### 4.5 Storage

实现：

- DuckDB Raw Tick Store
- DuckDB 1 分钟和派生 Bar Store
- Parquet 日归档
- Checkpoint
- Journal/顺序日志
- Upsert 和事务提交
- 数据缺口记录
- Raw Tick 重建工具

### 4.6 Worker

实现：

- Generic Host
- 配置和秘密管理
- 生命周期管理
- MD/TD Session 启动和关闭
- 背压策略
- 健康检查
- 结构化指标
- 自动重连
- Windows Service 支持

## 5. 实施里程碑

## 5.1 M0：项目骨架和边界

### 任务

1. 创建独立 MarketData 解决方案。
2. 创建 Abstractions、Core、Aggregation、Storage 和 Worker 项目。
3. 配置统一 `net` 目标框架和代码分析规则。
4. 添加架构测试，禁止 Core 反向引用 LEAN 或 CTP。
5. 定义 Instrument、Event、Bar 和 Store 契约。
6. 建立 CI 构建、测试和打包。

### 交付物

- 空白但可构建的解决方案。
- 核心领域模型。
- 依赖边界测试。
- Benchmark 项目。

### 验收

- 解决方案可独立构建。
- Core PackageReference 中没有 FtdcNet.CTP。
- Core PackageReference 中没有 QuantConnect。
- 架构测试通过。

## 5.2 M1：FtdcNet.CTP 行情登录

### 任务

1. 本地打包 FtdcNet.CTP。
2. `MarketData.Adapters.Ctp` 引用 `FtdcNet.CTP 1.5.0`。
3. 包装 `FtdcMdAdapter`。
4. 包装 `FtdcTdAdapter`。
5. 实现认证、登录和结算确认。
6. 查询全部期货合约。
7. 验证 Native DLL 在 x64 输出目录可用。

### 交付物

- MD/TD Session。
- 合约查询服务。
- SimNow 冒烟工具。

### 验收

- SimNow MD 登录成功。
- TD 登录和结算确认成功。
- 可以查询 SHFE、DCE、CZCE 合约。
- CTP 类型只存在于 Adapter 项目。

## 5.3 M2：合约目录和交易时段

### 任务

1. 实现 Instrument Catalog。
2. 建立 CTP InstrumentID 映射。
3. 集成 CZCE 3 位/4 位代码解析。
4. 定义首批品种和交易所。
5. 建立期货夜盘、日盘和休市 Session Calendar。
6. 实现 TradingDay 计算。
7. 生成稳定整数 InstrumentId。

### 交付物

- 合约目录缓存。
- CTP Symbol Mapper。
- Session Calendar。
- 时间转换单元测试。

### 验收

- `rb`、`au`、`m` 和郑商所代表合约可映射。
- 日盘、夜盘和跨零点时间正确。
- 相同合约在进程重启后得到相同逻辑标识。

## 5.4 M3：实时 Tick 最小闭环

### 任务

1. 实现 MD 分片。
2. 使用 `Channel<CtpTickSnapshot>` 解耦 Native 回调。
3. 实现中立 Trade/Quote Event。
4. 实现 InstrumentKey 预解析。
5. 实现行情时间校验。
6. 实现订阅确认和失败统计。
7. 实现健康监控。

首轮只订阅 1～2 个合约，例如：

- SHFE 螺纹钢
- SHFE 黄金或 DCE 豆粕

### 交付物

- CTP Adapter 实时行情。
- 中立 Market Event 输出。
- SimNow Shadow 工具。

### 验收

- Tick 可以稳定接收。
- Queue Drop 为 0。
- Native 回调不执行 I/O。
- CTP 字段不会进入 Core。
- 同一 Tick 可被两个 Consumer 读取。

## 5.5 M4：Raw Tick 持久化

### 任务

1. 创建 `IMarketDataStore`。
2. 实现 DuckDB Store。
3. 使用 Appender 批量写 Tick。
4. 增加 `event_time`、`receive_time` 和 Source。
5. 增加 Writer Queue。
6. 实现 Checkpoint。
7. 实现启动后恢复。

### 交付物

- Raw Tick 表。
- 批量 Writer。
- 启动恢复测试。

### 验收

- Tick 批量写入成功。
- Writer 故障不会阻塞 MD 回调。
- 连续运行期间无逐条插入。
- 同一 Raw Tick 文件可以离线 Replay。

## 5.6 M5：1 分钟聚合

### 任务

1. 实现 `MinuteBarAggregator`。
2. 实现 OHLC、Volume、Turnover 和 OI。
3. 实现 Cumulative-to-Delta。
4. 实现成交量重置。
5. 使用 Event Time Watermark 完成 K 线。
6. 处理迟到 Tick。
7. 保存 Complete、Gap、Revision。
8. 实现 1 分钟 Upsert。

### 交付物

- 确定性 Minute Bar Aggregator。
- 1 分钟表。
- 聚合回归测试。

### 验收

- 同一 Tick 序列生成完全一致结果。
- 首个 Tick 不污染分钟成交量。
- 夜盘跨日期正确。
- 断线重连不重复累计量。
- 迟到 Tick 可修订或交给重建任务。

## 5.7 M6：数据修复与重建

### 任务

1. 实现 Raw Tick Replay。
2. 实现 Tick 去重和排序。
3. 重建指定合约、交易日或时间区间。
4. 事务替换 1 分钟数据。
5. 记录 Revision。
6. 验证重建结果。

### 交付物

- `rebuild` 工具。
- 数据修复服务。
- Replay 回归测试。

### 验收

- Raw Tick 可以生成与实时一致的 1 分钟。
- 部分数据可局部重建。
- 重建不影响其他合约。
- 重建完成后派生数据可以重新生成。

## 5.8 M7：多周期派生

### 任务

1. 从完整 1 分钟生成 3m。
2. 生成 5m、15m、30m、1h。
3. 生成交易日线。
4. 使用 Session Calendar 处理休市。
5. 实现派生水位线。
6. 1 分钟 Revision 后重建受影响派生周期。

### 交付物

- Derived Bar Aggregator。
- 统一派生表。
- Session 聚合测试。

### 验收

- 多周期只读取 1 分钟输入。
- 不直接从 Tick 重复聚合。
- 休市不会被拼接成错误连续周期。
- 夜盘数据归属正确交易日。

## 5.9 M8：Parquet 和归档

### 任务

1. 按交易日和合约分区导出。
2. 使用稳定公共 Schema。
3. 增加 Schema Version。
4. 增加 Zstd 压缩。
5. 实现热数据清理策略。
6. 实现归档校验和恢复。

### 交付物

- Parquet Writer。
- 日归档目录。
- Archive Catalog。

### 验收

- Raw Tick、1m 和派生 Bar 可独立读取。
- Schema 不包含 LEAN 或 CTP 专有字段。
- 归档数据可被第三方查询。

## 5.10 M9：高性能验证

### 任务

1. 增加合成 Tick Generator。
2. 增加 Replay Benchmark。
3. 测量 P50/P95/P99/P99.9。
4. 测量 GC、Queue Depth 和 Writer 延迟。
5. 比较 Channel 与 Ring Buffer。
6. 比较 Class Snapshot 与 Struct Snapshot。
7. 增加性能回归门槛。

### 首版目标

| 指标 | 目标 |
|---|---|
| Native 回调 P99 | 小于 20 微秒 |
| Tick 入队 P99 | 小于 50 微秒 |
| 1 分钟状态更新 P99 | 小于 1 毫秒 |
| 持续吞吐 | 至少 200,000 Tick/s |
| Queue Drop | 0 |
| K 线完成到落盘 P99 | 小于 1 秒 |

### 验收

- 目标合约数持续运行 30 分钟以上。
- 正常测试无丢包。
- 无热路径逐 Tick 分配。
- P99 回退受版本基线保护。

## 5.11 M10：断线、重启和生产保护

### 任务

1. 实现 MD 自动重连。
2. 实现订阅恢复。
3. 实现进程启动恢复。
4. 实现 Volume 基准重置。
5. 增加 Gap 标记。
6. 实现背压策略。
7. 增加 Worker 优雅退出。
8. 增加 Windows Service 配置。

### 验收

- 人为断网后自动重连。
- 重连后订阅恢复。
- 断线区间不会被误计为成交量。
- 重启后未完成分钟恢复或标记不完整。
- 关闭时 Channel 和 Writer 完成清空。

## 5.12 M11：消费者接口

### 任务

1. 实现进程内订阅 API。
2. 实现 gRPC Streaming。
3. 实现历史查询 API。
4. 发布 Protobuf/FlatBuffers Schema。
5. 实现 Parquet Reader。
6. 编写非 LEAN 消费示例。

### 验收

- Research Consumer 可读取 1 分钟。
- 风控 Consumer 可读取实时 Quote。
- Replay 工具可复现历史事件顺序。
- 第三方不需要引用 LEAN 或 CTP。

## 5.13 M12：LEAN 集成

### 任务

1. 创建 `MarketData.Export.Lean`。
2. 中立 Instrument 映射到 LEAN Symbol。
3. 中立 Bar 导出为 LEAN Future Data。
4. 实现 LEAN `IDataQueueHandler`。
5. 实现历史 Data Provider。
6. 增加 Symbol Properties 和 Market Hours。
7. 增加单个回测验证。

### 验收

- CTP 数据可在不修改 Core 的情况下被 LEAN 消费。
- LEAN 回测可读取导出的分钟数据。
- 实盘 Data Feed 可以接入统一 Stream。
- Core、Aggregation、Storage 中没有 QuantConnect 引用。

## 6. 推荐测试范围

### 6.1 单元测试

- Instrument Mapping
- CZCE 3/4 位代码
- 时间转换
- 日盘/夜盘跨日
- 盘口与成交转换
- 累计量差计算
- Volume Reset
- 1 分钟 OHLCV
- 迟到 Tick
- Session 休市
- 派生周期
- Revision
- Gap

### 6.2 集成测试

- SimNow MD 登录
- 合约查询
- 订阅确认
- Tick 接收
- DuckDB 写入
- 断线重连
- 启动恢复
- Parquet 导出

### 6.3 回归测试

固定输入：

```text
固定 Tick 文件
→ 聚合
→ 校验 Golden Bar 文件
```

必须覆盖：

- 夜盘跨零点。
- 郑商所合约。
- 累计成交量重置。
- 部分分钟。
- 迟到 Tick。
- 断线 Gap。
- 交易时段休市。

### 6.4 性能测试

- 100/500/1,000/5,000 合约。
- 每合约 2/10/100 Tick/s。
- 30 分钟稳定运行。
- 断线与 Queue 压力。
- CPU、GC、P99 和磁盘吞吐。

## 7. 首个可运行版本范围

首个版本不要覆盖所有资产和周期，只完成：

```text
CTP
→ 2 个代表合约
→ 中立 Tick Event
→ 1 分钟 K 线
→ DuckDB Raw + 1m
→ Raw Tick Replay
```

包含：

- `MarketData.Abstractions`
- `MarketData.Core`
- `MarketData.Aggregation`
- `MarketData.Persistence.DuckDB`
- `MarketData.Adapters.Ctp`
- `MarketData.Worker`
- `MarketData.Tests`

不包含：

- LEAN 集成。
- 全部交易所。
- gRPC。
- 复杂 Ring Buffer。
- NativeMemory。
- Unsafe。
- 全市场订阅。
- 多周期派生。

## 8. 当前建议执行顺序

1. 创建独立 `MarketData.sln`。
2. 完成 M0 架构边界。
3. 将现有 TickCollector 拆出 Models。
4. 迁移 CTP Adapter。
5. 完成两个合约的 SimNow 行情闭环。
6. 增加 1 分钟聚合。
7. 增加 DuckDB。
8. 增加 Replay 重建。
9. 稳定运行一个完整交易日。
10. 再进行性能优化和 LEAN 集成。

## 9. 风险与控制

| 风险 | 控制措施 |
|---|---|
| Core 逐渐耦合 CTP | 架构测试禁止 PackageReference 和 Namespace |
| Core 逐渐耦合 LEAN | LEAN 只允许位于 Export/Adapter |
| CTP Tick 丢失 | Queue 指标、Fail-Fast、Gap 标记 |
| 夜盘时间错误 | Session Calendar 和固定时间测试 |
| Volume 重复计算 | 累计量基准、断线重置和 Replay |
| 数据库阻塞实时路径 | 独立 Writer 和 Ring/Channel |
| 高周期重聚合不一致 | 高周期只从 1 分钟派生 |
| 数据结构过早优化 | 先 Channel，压测确认后再 Ring/Unsafe |
| 合约代码不稳定 | 以 QryInstrument 结果为权威 |
| 不同来源混合污染 | Source Priority 和明确切换事件 |

## 10. 发布门槛

任何里程碑完成前至少满足：

- 所有单元测试通过。
- 结构化日志无敏感信息。
- 没有未处理异常。
- 无编译警告退化。
- 性能基线不下降。
- 数据完整性测试通过。
- 依赖边界测试通过。
- SimNow 集成结果已记录。

首个生产候选版本还必须满足：

- 连续运行至少一个完整交易周。
- Queue Drop 为 0。
- 关键交易日无数据中断。
- 原始 Tick 可重建 1 分钟。
- 1 分钟可重建全部派生周期。
- 断网重连已验证。
- 进程重启已验证。
- DuckDB 和 Parquet 对账一致。

## 11. 下一次工作建议

下一次开发从 M0 开始，目标是完成独立解决方案和边界验证，不接入交易功能。

第一批代码应只包含：

```text
MarketData.Abstractions
MarketData.Core
MarketData.Aggregation
MarketData.Tests
MarketData.Benchmarks
```

完成后再迁移 FtdcNet.CTP TickCollector 的现有能力。
