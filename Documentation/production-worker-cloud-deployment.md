# MarketData Worker 云端测试部署方案

## 1. 文档目标

本文用于指导将已完成的 MarketData CTP 对接与 Production Worker 部署到云端测试环境，验证：

- CTP 行情连接与订阅。
- Raw Tick 持久化。
- 1 分钟 K 线与多周期派生。
- 重连、重启恢复和断线 Gap。
- DuckDB 与 Parquet 数据一致性。
- Windows Service 长期运行。
- 健康监控、告警和优雅退出。

本文描述的是测试/预生产部署方案，不代表已经通过生产数据连续运行验收。

## 2. 当前实现进展

MarketData M0-M11 及 Production Worker 编排已完成以下能力：

- FtdcNet.CTP 1.5.0 MD/TD 登录。
- CTP 合约查询、缓存降级和 CZCE 3/4 位映射。
- Trade、Quote、Depth、Instrument State 中立事件。
- MD Shard、稳定合约路由和订阅恢复。
- Raw Event DuckDB 批量写入、Checkpoint 和 Replay。
- 1 分钟 OHLCV、累计量差、Volume Reset、Gap 和 Revision。
- 3m、5m、15m、30m、1h 和日线派生。
- Raw → 1m → 派生周期局部重建。
- Zstd Parquet 分区归档、Archive Catalog 和 SHA-256 校验。
- Windows Generic Host、Service、Content Root 和优雅 Drain。
- HTTP、SSE、gRPC、OpenAPI、DuckDB 和 Parquet 消费接口。
- 配置、订阅、Worker、恢复、归档和 Writer 集成测试。

当前本地验证结果：

- Release Build：0 警告、0 错误。
- 自动化测试：73/73 通过。
- NuGet 漏洞审计：无已知漏洞。
- 性能门槛：通过。
- SimNow 两个代表合约连接和订阅：通过。
- SimNow 空闲会话重连计数：0。
- SimNow 空闲会话 Queue Drop：0。
- Windows x64 发布包：通过。
- 发布程序从其他工作目录启动时，相对路径正确落在可执行程序目录。

当前未完成的外部验证：

- 30 分钟连续 Tick 采集。
- 完整夜盘。
- 完整日盘。
- 云端网络下的长时间重连。
- 云端磁盘、归档和服务重启韧性。

## 3. 推荐云端拓扑

### 3.1 首选测试拓扑

```text
Windows x64 VM / 云主机
├── MarketData.Worker.exe
│   ├── CTP MD/TD Native DLL
│   ├── DuckDB 热数据
│   ├── Parquet 归档
│   └── health\worker.json
└── MarketData.Api.exe
    ├── SSE/gRPC/HTTP
    ├── DuckDB 历史读取
    └── Parquet 历史读取
```

建议首版使用一台 Windows Server VM 同机运行 Worker 和 API，避免过早引入分布式存储或消息中间件。

### 3.2 推荐云环境

- 区域：中国大陆可连接 SimNow/目标 CTP 前置的网络区域。
- 操作系统：Windows Server 2022 x64。
- CPU：4 vCPU 起步。
- 内存：8 GB 起步，推荐 16 GB。
- 系统盘：Premium SSD。
- 数据盘：独立 SSD，至少 200 GB。
- 运行时：.NET 10 x64。
- 时区：`China Standard Time`。

先不要将 CTP Native 和 DuckDB 路径放到网络文件系统。数据库与实时热数据应使用 VM 本地数据盘。

## 4. 部署阶段

## 4.1 阶段 1：最小云端启动验证

目标：验证网络、Native DLL、CTP 配置、MD/TD 登录和两合约订阅。

步骤：

1. 创建 Windows Server x64 VM。
2. 挂载独立数据盘并固定盘符，例如 `D:`.
3. 部署 .NET 10 x64 Runtime。
4. 运行发布脚本：

```powershell
powershell -ExecutionPolicy Bypass -File tools\deploy\publish-worker.ps1
```

5. 将 `publish\worker` 复制到：

```text
C:\MarketData\Worker
```

6. 准备目录：

```text
D:\MarketData\data
D:\MarketData\archive
D:\MarketData\health
D:\MarketData\logs
```

7. 在 Service 账户环境配置：

```text
SIMNOW_BROKER_ID
SIMNOW_USER_ID
SIMNOW_PASSWORD
SIMNOW_MD_FRONT
SIMNOW_TD_FRONT
SIMNOW_APP_ID
SIMNOW_AUTH_CODE
SIMNOW_CONTRACTS_PATH
```

8. 使用两个代表合约启动，例如：

```text
rb
au
```

以当前可查询/可交易合约代码为准。

阶段验收：

- MD 登录成功。
- TD 登录和结算确认成功。
- 两个合约订阅成功。
- 状态为 `Connected`。
- `reconnects = 0`。
- `dropped = 0`。
- 健康文件持续更新。

## 4.2 阶段 2：30 分钟连续采集

在活跃交易时段运行至少 30 分钟。

重点检查：

- Raw Tick 持续增长。
- 1 分钟 K 线正常完成。
- 3m/5m/15m/30m/1h 正常更新。
- Volume/Turnover 无负值。
- Queue Depth 不持续上升。
- `dropped = 0`。
- `failed = null`。
- CPU 和内存稳定。
- 无 Native DLL 加载错误。

阶段验收：

- 两合约连续 30 分钟。
- 两合约均有 Raw Event。
- 至少生成 20 个完整 1 分钟。
- 派生周期与 1 分钟对账。
- 无未处理异常。

## 4.3 阶段 3：重连与重启

计划执行以下演练：

1. 短时阻断 CTP 前置网络 1 分钟。
2. 恢复网络。
3. 验证 MD 自动重连。
4. 验证全部订阅恢复。
5. 验证断线区间 Gap。
6. 验证断线前后累计成交量不会重复计入。
7. 重启 Windows Service。
8. 验证启动恢复未完成分钟和 Revision。

阶段验收：

- Reconnect 次数增加，但最终回到 `Connected`。
- 订阅数量恢复到配置数量。
- 断线时段无错误成交量。
- 重启后 Raw/1m 不丢失。
- 重启后的 1m 不覆盖重启前分钟数据。

## 4.4 阶段 4：交易日归档验证

在完整交易日结束后执行自动归档验证：

```text
DuckDB Raw
→ 1 分钟
→ 派生 K 线
→ Parquet/Zstd
→ Archive Catalog
→ SHA-256 验证
```

检查：

- 每个合约/交易日的 Raw Partition。
- 每个周期的 Bar Partition。
- Parquet 行数与 DuckDB 范围一致。
- Archive Catalog 可读取。
- SHA-256 验证通过。
- 没有删除 DuckDB 热数据。

阶段验收：

- 至少两个合约完成一个完整交易日归档。
- Raw、1m 和派生文件都可独立读取。
- DuckDB 与 Parquet 关键统计对账。

## 4.5 阶段 5：长稳测试

逐级运行：

1. 两个合约，完整日盘。
2. 两个合约，完整夜盘。
3. 10 个合约，完整交易日。
4. 100 个合约，至少 4 小时。
5. 500 个合约压力测试。

建议先扩大数据存储和订阅规模，不要同时改变网络、模型和写入逻辑。

验收：

- Queue Drop = 0。
- 1 分钟落盘 P99 < 1 秒。
- Worker RSS 稳定，无持续增长。
- Gen2 GC 不出现异常增长。
- Reconnect 后恢复成功。
- Parquet 归档不影响行情写入。

## 5. 网络要求

## 5.1 出站连接

预先放通云 VM 到目标 CTP MD/TD 前置机的 TCP 连接。

需要验证：

- MD front 地址。
- TD front 地址。
- Broker/App/Auth 认证。
- 云出口 IP 是否需要白名单。
- UDP/组播是否使用；默认测试使用 TCP。
- SimNow 在云环境是否允许当前账户连接。

## 5.2 Consumer API

首版仅开放内部网络：

- HTTP：`5080`
- gRPC/HTTP2：`5081`

禁止将未加鉴权的 API 直接暴露公网。

后续生产化再增加：

- mTLS。
- API Token。
- Cloud Load Balancer。
- Private Endpoint。
- IP allowlist。

## 6. 密钥管理

禁止在以下位置写入真实凭据：

- Git。
- `appsettings.json`。
- 日志。
- 健康 JSON。
- Parquet Catalog。
- 部署包。

推荐来源：

1. 云平台 Secret Manager。
2. Windows Service 系统环境变量。
3. 受 ACL 限制的 VM 本地配置。
4. `%LOCALAPPDATA%\FtdcNet.CTP\collector.json`。

执行原则：

- Service 账户只有运行所需文件和数据盘权限。
- 管理员账户不应作为长期运行账户。
- 凭据轮换后重启 Worker。
- 记录凭据版本，不记录凭据内容。

## 7. 存储方案

## 7.1 热数据

```text
D:\MarketData\data\market-data.duckdb
```

要求：

- SSD。
- 本地磁盘，不通过 SMB/NFS。
- 预留至少 Raw 数据量的 3 倍空间。
- 定期监控可用空间。
- 每日 DuckDB 文件快照前先执行 Checkpoint。

## 7.2 归档数据

```text
D:\MarketData\archive\
```

建议每日将已验证的 Parquet 和 Catalog 异步复制到对象存储：

```text
VM 本地 Parquet
→ 云对象存储
→ 独立校验任务
→ 保留 SHA-256/Catalog
```

首版不从 DuckDB 自动删除热数据，避免归档失败导致历史数据不可恢复。

## 8. 监控与告警

健康文件位于：

```text
D:\MarketData\health\worker.json
```

至少监控：

- `state`
- `healthy`
- `activeInstruments`
- `checkpoint`
- `written`
- `dropped`
- `rawQueueDepth`
- `barQueueDepth`
- `reconnects`
- `rejectedSnapshots`
- `lastTickAt`
- `lastBarAt`
- `lastArchivedDay`
- `failure`

建议告警：

| 条件 | 告警级别 |
|---|---|
| `healthy = false` | P1 |
| `dropped > 0` | P1 |
| `failure != null` | P1 |
| 交易时段无新 Tick 超过 60 秒 | P1 |
| 连接重连超过 3 次/小时 | P2 |
| Raw Queue 持续增长超过 5 分钟 | P1 |
| Bar Queue 持续增长超过 5 分钟 | P1 |
| 数据盘使用率超过 80% | P2 |
| 当日交易结束后未归档超过 2 小时 | P2 |
| 健康文件超过 60 秒未更新 | P1 |

## 9. 日志与诊断

建议增加 Windows Service 日志收集：

- Windows Event Log。
- 本地滚动 JSON 日志。
- 云日志代理。

日志必须包含：

- MD/TD 状态变化。
- 合约订阅与恢复。
- 归档开始/结束。
- Rebuild/Revision。
- Queue Drop。
- 异常类型和阶段。

日志禁止包含：

- Password。
- AuthCode。
- 完整 UserID。
- Token。

## 10. 备份与恢复

每日执行：

1. 停止或暂停 Worker 写入。
2. 执行 DuckDB Checkpoint。
3. 备份 DuckDB。
4. 上传已验证 Parquet。
5. 备份 Archive Catalog。
6. 恢复演练到独立目录。
7. 运行 Raw → 1m 重建对账。

每周至少执行一次恢复演练。

## 11. 发布与回滚

## 11.1 发布步骤

```powershell
powershell -ExecutionPolicy Bypass -File tools\deploy\publish-worker.ps1
Stop-Service MarketDataWorker
Copy-Item publish\worker\* C:\MarketData\Worker -Recurse -Force
Start-Service MarketDataWorker
```

## 11.2 回滚步骤

每次发布保留：

```text
C:\MarketData\releases\<version>\
```

回滚时：

1. 停止服务。
2. 切换到上一版本目录或恢复上一版二进制。
3. 保留同一数据库和配置路径。
4. 启动 Worker。
5. 验证启动恢复和健康状态。

数据库 Schema 升级必须单向兼容；如涉及破坏性变化，必须先备份并提供迁移工具。

## 12. 安全加固

- VM 不开放公网 RDP；使用 Bastion/VPN。
- 只允许内部地址访问 API。
- Windows Firewall 最小化入站端口。
- Service 使用非管理员账户。
- 限制发布目录写权限。
- 数据盘启用加密。
- API 后续增加 mTLS 或 Token。
- 禁止云端控制台截图或日志输出凭据。

## 13. 云端验收清单

### 功能

- [ ] MD 登录成功。
- [ ] TD 登录和结算确认成功。
- [ ] 两个以上合约订阅成功。
- [ ] Raw Tick 持续写入。
- [ ] 1m K 线持续生成。
- [ ] 派生周期持续生成。
- [ ] Raw Replay 可重建 1m。
- [ ] 1m 可重建派生周期。
- [ ] Parquet 归档与校验通过。

### 稳定性

- [ ] 30 分钟连续运行。
- [ ] 完整夜盘。
- [ ] 完整日盘。
- [ ] 断网重连。
- [ ] Worker 重启恢复。
- [ ] Queue Drop = 0。
- [ ] 1m 落盘 P99 < 1 秒。
- [ ] 无未处理异常。

### 运维

- [ ] Windows Service 安装成功。
- [ ] Service 自动启动成功。
- [ ] 健康文件和监控可观测。
- [ ] 告警规则可触发。
- [ ] 数据盘容量告警生效。
- [ ] 凭据轮换流程验证。
- [ ] DuckDB/Parquet 恢复演练通过。
- [ ] 回滚到上一版本通过。

## 14. 建议执行顺序

1. 建立单节点 Windows 云 VM。
2. 验证出站 CTP 网络和 IP 白名单。
3. 配置 Secret/Service 环境变量。
4. 两合约 30 分钟测试。
5. 断网和重启演练。
6. 完整夜盘和日盘。
7. 首次交易日 Parquet 归档。
8. DuckDB/Parquet 备份与恢复。
9. 10/100 合约扩容。
10. 增加监控、告警和对象存储备份。
11. 通过完整交易周后进入预生产/LEAN 集成。

## 15. 当前建议

可以开始云端测试部署，因为：

- 核心链路、测试、发布和服务框架已经具备。
- 73/73 自动化测试已通过。
- 性能和架构门槛已通过。
- 发布目录已包含 Worker 与 CTP/DuckDB/Parquet Native 依赖。
- 代码审查中发现的关键运行问题已经修复并加入测试。

但暂时不要定位为生产就绪。必须先完成活跃交易时段的连续 Tick、重连、完整交易日和归档验证。
