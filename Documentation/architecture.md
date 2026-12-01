# LEAN 架构文档

## 1. 概述

LEAN 是一个事件驱动的量化交易引擎。它通过替换基础设施组件，使同一套策略代码可以同时运行于历史回测和实盘交易。

主要架构特征：

- 基于 .NET 的模块化单体。
- 支持 C# 和 Python 策略。
- 回测与实盘共享统一的 `IAlgorithm` 契约。
- 按时间顺序将市场数据封装为 `TimeSlice`。
- Setup、Data Feed、Transaction、Real-time、Result 等组件均可配置。
- 使用 `Composer` 进行组件发现和组装。
- 通过接口扩展数据源、券商、任务队列、对象存储和结果输出。
- 同时支持直接编写 `QCAlgorithm` 和 Algorithm Framework 两种策略模式。

引擎将任务与策略程序集转换为时间切片流。策略对数据做出响应，产生状态变化和订单；交易与结果组件负责更新投资组合并发布运行结果。

## 2. 系统上下文

```mermaid
flowchart TB
    User[策略开发者] --> Build[C# 程序集或 Python 模块]
    Config[运行配置] --> Launcher
    Build --> Queue[任务队列]
    Queue --> Launcher[LEAN Launcher]
    Launcher --> Engine[LEAN Engine]

    Data[(本地文件 / 远程数据 / 实时行情)] --> Feed[Data Feed]
    Feed --> Engine
    Engine --> Algorithm[用户策略]
    Algorithm --> Transaction[交易处理器]
    Transaction --> Brokerage[回测券商或实盘券商]
    Brokerage --> Transaction

    Engine --> Results[结果处理器]
    Results --> Output[日志 / 图表 / 统计 / 状态]
    Engine --> Realtime[实时事件处理器]
```

一个完整的 LEAN 运行任务还包含：

- 证券和市场元数据。
- Symbol Mapping 和 Factor File。
- 数据权限和历史数据访问。
- 券商账户同步。
- 定时任务和收盘事件。
- 手续费、滑点、结算、保证金和成交模型。
- 日志、图表、采样、统计和报告。

## 3. 解决方案结构

| 目录 | 职责 |
|---|---|
| `Launcher` | 进程入口、命令行解析、任务获取、引擎启动与退出清理。 |
| `Engine` | 运行时编排、数据同步、初始化、交易、实时事件和结果处理。 |
| `Algorithm` | `QCAlgorithm`、交易 API、Universe、指标、绘图、历史数据与框架模型。 |
| `AlgorithmFactory` | 加载 C# 程序集或 Python 模块，并将其包装为 `IAlgorithm`。 |
| `Common` | 公共领域模型、接口、证券、订单、投资组合、消息包和工具类。 |
| `Brokerages` | 券商接口、公共实现、账户事件、纸交易和回测支持。 |
| `Algorithm.Framework` | Algorithm Framework 模型和实现。 |
| `Indicators` | 技术指标、滚动窗口和指标基础设施。 |
| `Configuration` | 配置读取和命令行参数集成。 |
| `Api` | QuantConnect API 通信。 |
| `Messaging` | 运行时消息、数据包和通知。 |
| `Queues` | 策略任务队列实现。 |
| `Compression` | 数据压缩和归档访问。 |
| `Logging` | 日志抽象和日志处理器。 |
| `Optimizer` | 参数优化与回测编排。 |
| `Optimizer.Launcher` | 优化器进程入口。 |
| `Research` | 研究环境和 Notebook 历史数据访问。 |
| `Report` | 回测统计与报告生成。 |
| `ToolBox` | 数据下载、转换和维护工具。 |
| `Tests` | 单元测试、集成测试和回归算法。 |

`Common` 是公共基础层，`Algorithm` 将基础能力封装为策略 API，`Engine` 则是连接策略、数据、交易和外部基础设施的组装中心。

## 4. 依赖方向

```mermaid
flowchart BT
    Configuration[Configuration / Logging / Compression] --> Common
    Common[公共领域模型与接口] --> Indicators
    Common --> Brokerages
    Common --> Messaging
    Common --> Queues
    Indicators --> Algorithm
    Common --> Algorithm
    Common --> AlgorithmFactory
    Algorithm --> Engine
    AlgorithmFactory --> Engine
    Brokerages --> Engine
    Messaging --> Engine
    Queues --> Engine
    Engine --> Launcher
```

主要依赖方向为：

```text
Launcher
  -> Engine
    -> Algorithm
    -> AlgorithmFactory
    -> Brokerages
    -> Common
    -> Configuration / Logging / Compression
```

运行时实现通过配置和 `Composer` 选择，因此静态项目依赖并不能完整描述实际运行关系。

## 5. 运行时组装

### 5.1 进程入口

`Launcher/Program.cs` 负责进程级启动：

1. 解析命令行参数。
2. 将命令行参数合并到配置。
3. 初始化日志和公共服务。
4. 创建 System Handlers。
5. 从 Job Queue 获取 `AlgorithmNodePacket`。
6. 创建 Algorithm Handlers。
7. 创建 `AlgorithmManager`。
8. 调用 `Engine.Engine.Run`。
9. 确认任务完成并释放所有资源。

在创建 Python 策略前会激活对应的 Python 环境，并在进程退出时关闭 Python 运行时。

### 5.2 系统级处理器

`LeanEngineSystemHandlers` 负责进程或宿主级依赖：

- `IJobQueueHandler`：提供待处理任务。
- `IApi`：更新任务状态并与宿主服务通信。
- `IMessagingHandler`：发送日志、运行时错误和通知。
- `ILeanManager`：观察和扩展引擎生命周期。

### 5.3 策略级处理器

`LeanEngineAlgorithmHandlers` 负责单个策略任务所需的组件：

- `ISetupHandler`
- `IDataFeed`
- `ITransactionHandler`
- `IRealTimeHandler`
- `IResultHandler`
- `IDataProvider`
- `IMapFileProvider`
- `IFactorFileProvider`
- `IObjectStore`
- `IDataPermissionManager`
- `IDataMonitor`

这些实现从配置中选择，因此回测与实盘共享相同主循环，仅替换基础设施。

## 6. 策略加载

`AlgorithmFactory.Loader` 将用户代码转换为统一的 `IAlgorithm`。

### C# 策略

1. 加载策略程序集。
2. 查找实现 `IAlgorithm` 的具体类型。
3. 排除 LEAN 自身基类。
4. 当存在多个策略类型时，根据配置选择目标类型。
5. 使用公开的无参构造函数创建实例。

### Python 策略

1. 初始化 Python.NET。
2. 导入配置指定的 Python 模块。
3. 查找策略实现。
4. 使用 `AlgorithmPythonWrapper` 包装策略。
5. 将包装后的对象作为 `IAlgorithm` 提供给引擎。

Python 集成位于包装层内部，核心引擎主要只依赖 `IAlgorithm` 和公共数据模型。

## 7. Engine 初始化

`Engine.Engine.Run` 协调一次完整任务，其初始化流程为：

1. 初始化结果处理器。
2. 选择回测或实盘 Synchronizer。
3. 加载市场交易时间元数据。
4. 通过 Setup Handler 创建策略。
5. 设置任务信息和部署参数。
6. 初始化 Object Store 和数据权限。
7. 创建 Brokerage 及消息处理器。
8. 创建 Security Service、Symbol 数据库和数据提供器。
9. 创建 `DataManager` 和 Universe 处理逻辑。
10. 初始化 Synchronizer 和 Data Feed。
11. 初始化 History Provider。
12. 执行 Setup，包括用户策略的 `Initialize()`。
13. 将初始化后的策略和初始净值传给 Result Handler。
14. 锁定策略，限制初始化完成后的结构变更。
15. 初始化 Transaction 和 Real-time Handler。
16. 启动 `AlgorithmManager`。

`Engine` 负责生命周期协调，`AlgorithmManager` 负责逐个时间切片执行。

## 8. 主事件循环

`AlgorithmManager.Run` 是 LEAN 的核心事件循环，它持续消费 Data Feed 生成的 `TimeSlice`。

```mermaid
flowchart TD
    Start[获取下一个 TimeSlice] --> Guard[检查取消请求和时间限制]
    Guard --> PastEvents[扫描延迟的计划事件]
    PastEvents --> Scan[扫描过期 Consolidator]
    Scan --> Time[更新策略时间]
    Time --> Universe[处理 Universe 和证券变化]
    Universe --> Securities[更新证券价格和投资组合]
    Securities --> Cash[更新现金转换]
    Cash --> OrdersBefore[处理同步订单事件]
    OrdersBefore --> Schedule[执行当前时间的调度事件]
    Schedule --> Corp[处理拆股、分红、映射和退市]
    Corp --> Consolidators[更新 Consolidator]
    Consolidators --> Custom[调用自定义数据回调]
    Custom --> User[调用 OnData]
    User --> Framework[运行 Algorithm Framework]
    Framework --> OrdersAfter[处理新产生的订单事件]
    OrdersAfter --> Results[采样并处理结果事件]
    Results --> EndStep[调用 OnEndOfTimeStep]
    EndStep --> Start
```

关键时序约束：

- 用户回调执行前已更新证券价格。
- 价格变化后同步更新或失效投资组合净值缓存。
- `CurrentSlice` 在计划事件和 `OnData` 之前可用。
- Transaction Handler 会在用户事件前后处理相关成交。
- 公司行为在同一时间轴中处理，保证持仓与 Symbol 一致。
- 策略代码主要在单一算法时间线执行，后台基础设施通过队列和同步机制交付事件。

数据流结束后，引擎调用 `OnEndOfAlgorithm`，处理剩余结果事件，执行清算或停止逻辑，并发送最终状态。

## 9. 数据架构

### 9.1 数据路径

```mermaid
flowchart LR
    Source[文件 / API / Brokerage] --> Provider[IDataProvider 或 IDataQueueHandler]
    Provider --> Subscription[Subscription]
    Subscription --> Reader[Reader 和 Enumerator 管线]
    Reader --> Normalize[时间、Mapping、Factor、Fill Forward]
    Normalize --> Sync[SubscriptionSynchronizer]
    Sync --> SliceFactory[TimeSliceFactory]
    SliceFactory --> Slice[TimeSlice]
    Slice --> Manager[AlgorithmManager]
```

Subscription 描述：

- Symbol。
- 证券类型。
- 分辨率。
- Tick 类型。
- 起止时间。
- 时区和市场时间。
- 盘前盘后数据设置。
- 价格归一化模式。
- 数据类型。

### 9.2 DataManager

`DataManager` 管理策略订阅并连接：

- Data Feed 订阅状态。
- Universe Selection。
- Security 创建和移除。
- 注册的数据类型。
- 数据权限检查。
- 策略运行时的订阅变更。

### 9.3 数据同步

`SubscriptionSynchronizer` 合并所有订阅流并推进统一 frontier。`TimeSliceFactory` 将数据、证券变化、Universe 数据、Consolidator 更新和辅助事件打包成确定性的处理单元。

两种主要模式：

- `Synchronizer`：根据历史数据最早 frontier 推进。
- `LiveSynchronizer`：组合实时行情与真实时钟脉冲。

实盘模式即使没有行情，也会发送时间脉冲，使调度、Consolidator 和无数据逻辑继续运行。

### 9.4 Enumerator 管线

Data Feed 使用可组合 Enumerator 处理：

- ZIP 和文本读取。
- Symbol Mapping。
- Price Scaling 和 Factor File。
- 拆股、分红和退市。
- Fill Forward。
- 数据过滤。
- 归一化。
- 时间排序和聚合。
- 限流。
- Universe 引起的订阅增删。

每个转换步骤与主算法循环隔离，降低数据处理逻辑耦合度。

### 9.5 History

历史数据使用独立的 Provider 路径。`HistoryProviderManager` 可以组合本地和 Brokerage 历史数据提供器，为 Warmup 和用户调用的 `History` 返回同步后的数据。

History 与 Data Feed 共用部分解析、映射和归一化能力，但 History 是请求—响应模型，而不是主事件流。

## 10. Universe 和 Security 生命周期

Universe 随时间产生证券添加与移除事件，这些变化随 `TimeSlice` 传递。

处理流程为：

1. 评估 Universe 数据。
2. 计算需要添加或移除的 Symbol。
3. 更新数据订阅。
4. 创建或复用 `Security` 对象。
5. 更新 Active Securities。
6. 向策略发送过滤后的 `SecurityChanges`。
7. 通知 Framework 模型及其他观察者。

被移除的证券不一定立即销毁。当仍有持仓或其他引用时，LEAN 会保留对象，同时独立管理订阅与可交易状态。

## 11. 交易架构

```mermaid
flowchart LR
    Strategy[用户代码 / Execution Model] --> Request[订单请求]
    Request --> Tickets[Order Tickets]
    Tickets --> Handler[ITransactionHandler]
    Handler --> Brokerage[IBrokerage]
    Brokerage --> Event[Order Event]
    Event --> Handler
    Handler --> Portfolio[Portfolio 和 Security Holdings]
    Handler --> Callback[OnOrderEvent]
    Handler --> Result[订单结果]
```

`BrokerageTransactionHandler` 是公共订单处理实现，负责：

- 提交、修改和取消订单。
- 维护未完成与已完成订单。
- 维护 Order Ticket。
- 路由订单至 Brokerage。
- 接收异步成交事件。
- 将成交应用到投资组合。
- 触发 `OnOrderEvent`。
- 同步账户持仓与现金。
- 处理期权行权及券商侧订单。

### 回测

`BacktestingTransactionHandler` 使用 `BacktestingBrokerage`，并将相关订单操作与模拟时间同步处理。成交、手续费、滑点、购买力、结算和市价单行为由模型决定。

### 实盘

实盘订单发送到选定的 `IBrokerage`。券商回调可以来自后台线程，但最终会通过统一交易处理路径安全进入算法生命周期。

## 12. 投资组合与市场模型

LEAN 将市场交易机制与策略逻辑分离。主要扩展点包括：

- `FillModel`
- `FeeModel`
- `SlippageModel`
- `VolatilityModel`
- `BuyingPowerModel`
- `MarginCallModel`
- `SettlementModel`
- `MarginInterestRateModel`
- `OptionPriceModel`
- `ShortableProvider`
- `SecurityInitializer`

因此，策略可始终使用同一订单 API，而回测与实盘使用各自合适的市场行为模型。

## 13. Algorithm Framework

Algorithm Framework 将策略拆分为五个阶段：

```mermaid
flowchart LR
    U[Universe Selection] --> A[Alpha]
    A --> I[Insights]
    I --> P[Portfolio Construction]
    P --> T[Portfolio Targets]
    T --> R[Risk Management]
    R --> E[Execution]
    E --> O[Orders]
```

### Universe Selection

确定策略当前可以研究和交易的证券集合。

### Alpha

分析市场数据并产生 `Insight`，包含 Symbol、方向、幅度、置信度和有效期。

### Portfolio Construction

将 Insight 转换为目标仓位或组合权重。

### Risk Management

调整、限制或增加目标仓位。

### Execution

将最终 Portfolio Target 转换为订单。

引擎在每个相关切片调用 `OnFrameworkData`，执行：

```text
Alpha.Update
  -> PortfolioConstruction.CreateTargets
  -> RiskManagement.ManageRisk
  -> Execution.Execute
```

各阶段模型可以组合，便于独立复用。Framework 也可以与直接使用 `QCAlgorithm` 事件及下单 API 混合使用。

## 14. 回测与实盘切换

回测和实盘通过不同组件组合实现：

| 关注点 | 回测 | 实盘 |
|---|---|---|
| Setup | `BacktestingSetupHandler` | `BrokerageSetupHandler` |
| Data Feed | `FileSystemDataFeed` | `LiveTradingDataFeed` |
| 时间源 | 订阅 frontier | 真实时钟与实时数据 |
| 实时事件 | 模拟时间 | Wall Clock |
| Results | 回测统计与结果包 | 实盘状态和持仓结果 |
| Brokerage | `BacktestingBrokerage` | 外部券商 |
| Transactions | 本地模拟和成交模型 | 远程提交和异步回调 |

策略契约保持不变，环境差异集中在基础设施和市场模型中。

## 15. 结果处理

Result Handler 负责发布：

- 日志和调试消息。
- 运行时错误。
- 权益与基准采样。
- 图表和数据序列。
- 订单及成交事件。
- 投资组合状态。
- 算法状态。
- 最终统计与报告。
- 缺失数据诊断。

结果生成与算法循环通过队列和同步处理点解耦，避免外部序列化或网络传输侵入策略逻辑。

## 16. 调度与实时行为

Real-time Handler 维护策略注册的调度事件。回测中基于模拟算法时间执行；实盘中基于真实时间，并与实时数据脉冲协调。

调度可用于：

- 每日或盘中任务。
- 组合再平衡。
- 收盘处理。
- 结果采样。
- 超时和维护。

`AlgorithmManager` 会在正常用户回调前扫描过去的调度事件，保证即使精确调度时刻没有数据，事件仍能触发。

## 17. Warmup

Warmup 复用历史数据和同步基础设施：

- 从正式开始日期之前推进算法时间。
- 使用历史订阅进行正常管线处理。
- 在正式运行前初始化指标和市场状态。
- 根据 Warmup 配置限制交易。
- 结束后触发 `OnWarmupFinished`。

这样指标和投资组合初始化可以与正式运行共享同一事件语义。

## 18. 公司行为与 Symbol 身份

市场数据正确性依赖于：

- Symbol Mapping。
- Ticker 更名。
- 拆股与并股。
- 分红。
- 退市。
- 期权与期货合约身份。
- 连续合约映射。
- Raw 与 Adjusted 历史价格。

Map 和 Factor Provider 提供整个数据读取、Security Cache、History 和 Portfolio 流程所需的元数据。公司行为会在同一时间步后续用户回调之前处理。

## 19. 扩展点

| 扩展需求 | 接口或机制 |
|---|---|
| 数据文件来源 | `IDataProvider` |
| 实时行情流 | `IDataQueueHandler` |
| 历史数据 | `IHistoryProvider` |
| 券商 | `IBrokerage`、`IBrokerageFactory` |
| 任务来源 | `IJobQueueHandler` |
| 通知 | `IMessagingHandler` |
| 宿主生命周期 | `ILeanManager` |
| 结果输出 | `IResultHandler` |
| 策略初始化 | `ISetupHandler` |
| 数据流实现 | `IDataFeed` |
| 交易处理 | `ITransactionHandler` |
| 实时事件 | `IRealTimeHandler` |
| 策略持久化 | `IObjectStore` |
| Universe 选择 | `IUniverseSelectionModel` |
| Alpha 生成 | `IAlphaModel` |
| 组合目标 | `IPortfolioConstructionModel` |
| 风险调整 | `IRiskManagementModel` |
| 订单执行 | `IExecutionModel` |
| 外部信号输出 | `ISignalExportTarget` |
| 自定义策略数据 | `BaseData` 与 Subscription |

新增基础设施通常应实现这些边界并通过配置选择。只有当行为属于运行时固有逻辑时，才应让 `Engine` 直接依赖具体外部系统。

## 20. 并发模型

LEAN 包含多个并发子系统，但算法状态主要仍按序执行：

- 数据读取器和实时队列可能独立运行。
- Real-time 和 Transaction 组件可能使用后台线程。
- Brokerage 回调通常是异步的。
- Result 和 Messaging 可使用队列。
- Synchronizer 和 AlgorithmManager 向策略呈现有序市场状态。
- 回测 Transaction Handler 将成交与模拟时间步同步。

进入用户策略前必须保持事件顺序，未经既定机制不应并发修改 `Securities`、`Portfolio` 或其他策略状态。

## 21. 错误与生命周期

错误按发生阶段分类：

- 配置与组件组合错误。
- 策略加载和类型选择错误。
- 初始化错误。
- 用户回调运行时错误。
- 数据同步错误。
- 订单和 Brokerage 错误。
- 超时或内存限制错误。
- 关闭和资源释放错误。

引擎捕获用户回调异常，将其记录为 Runtime Error，停止数据流，并发送诊断信息。最后更新任务状态并释放资源。

关闭时会依次停止仍可能产生工作的组件，包括算法处理、交易、实时事件、Data Feed、Result Handler、Brokerage 和 Python 运行时。

## 22. 测试策略

LEAN 的测试分为多个层次：

- 订单、证券、指标和模型单元测试。
- 策略 API 行为测试。
- Data Reader 和 Synchronizer 测试。
- Transaction 和 Fill Model 测试。
- Brokerage 模拟与账户同步测试。
- Python Wrapper 测试。
- 具有确定结果的回归算法。
- 端到端回测和集成测试。

修改主事件循环、时序、成交行为或公司行为时，应增加聚焦单元测试；只有跨完整回测才能观察的行为还应增加回归算法。

## 23. 架构权衡

### 优点

- 同一策略可迁移至不同回测和实盘基础设施。
- 主要基础设施可替换。
- 市场机制与策略逻辑分离。
- Framework 支持可复用量化组件。
- C# 和 Python 使用统一运行模型。
- 数据顺序和组合更新集中管理。

### 成本

- 项目是大型模块化单体，不是独立部署的微服务。
- `Common` 承载较广的领域模型和接口。
- `Engine` 是重要的编排中心。
- 部分实际依赖只有结合运行配置才能理解。
- 正确修改需要同时理解事件顺序和金融领域语义。
- 插件模型的灵活性会增加需要兼容的配置组合。

## 24. 实际修改指南

### 增加数据提供器

1. 实现所需 Data Provider 或 Queue 接口。
2. 复用 Reader、缓存、权限和归一化组件。
3. 将实现注册到 `Composer`。
4. 添加配置项或运行环境。
5. 测试数据顺序、时区和实时重连。

### 增加 Brokerage

1. 实现 Brokerage 和 Factory 契约。
2. 定义 Symbol Mapping 和市场数据能力。
3. 实现订单转换与成交事件回调。
4. 实现现金和持仓同步。
5. 选择对应的 Data Queue、Setup 和 Transaction 行为。
6. 增加模型、异常、重连和执行测试。

### 增加 Framework 模型

1. 实现对应阶段接口。
2. 将状态限制在证券和 Insight 生命周期内。
3. 处理证券添加和移除回调。
4. 保证相同有序输入产生确定性结果。
5. 增加单元测试和代表性回归算法。

### 修改主事件循环

此类修改属于跨模块变更，至少需要验证：

- 事件顺序。
- Universe 变化。
- 无数据时的调度事件。
- 公司行为。
- Warmup 切换。
- 实盘时间脉冲。
- 订单事件时序。
- 投资组合采样时序。
- 错误和取消行为。

## 25. 推荐阅读顺序

1. `Launcher/Program.cs`
2. `Engine/Initializer.cs`
3. `Engine/LeanEngineSystemHandlers.cs`
4. `Engine/LeanEngineAlgorithmHandlers.cs`
5. `Engine/Engine.cs`
6. `Engine/AlgorithmManager.cs`
7. `AlgorithmFactory/Loader.cs`
8. `Engine/DataFeeds/Synchronizer.cs`
9. `Engine/DataFeeds/LiveSynchronizer.cs`
10. `Engine/TransactionHandlers/BrokerageTransactionHandler.cs`
11. `Algorithm/QCAlgorithm.Framework.cs`
12. `Common/Interfaces`

## 26. 总结

LEAN 是统一交易运行时，而不仅是回测库。其核心循环提供确定性时间推进、同步市场状态、组合更新、用户回调和订单处理。通过配置选择不同 Handler，同一套策略运行时可以适配本地回测、云端执行、纸交易和真实 Brokerage。

关键架构原则是：保持策略逻辑独立于基础设施。市场数据、执行场所、调度、结果和持久化通过稳定接口接入，而有序事件循环是整个系统的共同基础。
