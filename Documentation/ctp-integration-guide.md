# LEAN CTP 接口适配手册

## 1. 目标

本文说明如何将国内期货 CTP 接口接入 LEAN，使 CTP 同时提供：

- 实时行情。
- 实盘下单、撤单和订单更新。
- 资金、持仓与未完成订单同步。
- 断线重连后的账户恢复。
- LEAN `Future` 证券、订单事件与投资组合状态映射。

推荐通过一个独立 Brokerage 插件完成适配，使策略仍然只使用 LEAN 标准 API。

## 2. 总体架构

```mermaid
flowchart LR
    Algorithm[LEAN 策略] --> Transaction[BrokerageTransactionHandler]
    Transaction --> Brokerage[CtpBrokerage]
    Brokerage --> Trader[CTP Trader API]
    Trader --> Brokerage

    Feed[LiveTradingDataFeed] --> Queue[CtpDataQueueHandler]
    Queue --> MarketData[CTP MD API]
    MarketData --> Queue

    Brokerage --> Mapper[CtpSymbolMapper]
    Queue --> Mapper
    Brokerage --> OrderMapper[CtpOrderMapper]
    Brokerage --> Model[CtpBrokerageModel]
```

CTP 行情会话和交易会话应相互独立：

- `CtpDataQueueHandler` 连接 CTP MD API。
- `CtpBrokerage` 连接 CTP Trader API。
- `IDataQueueHandler` 向 LEAN 输出行情。
- `IBrokerage` 向 LEAN 输出订单、成交和账户事件。

如果 `CtpBrokerage` 同时实现行情接口，可以通过配置将它同时设置为 `live-mode-brokerage` 和 `data-queue-handler`。

## 3. 推荐目录结构

```text
Brokerages/Ctp/
├── CtpBrokerage.cs
├── CtpBrokerageFactory.cs
├── CtpBrokerageModel.cs
├── CtpDataQueueHandler.cs
├── CtpSymbolMapper.cs
├── CtpOrderMapper.cs
├── CtpPositionMapper.cs
├── CtpAccountSynchronizer.cs
├── CtpReconnectManager.cs
├── Native/
│   ├── ICtpMdApi.cs
│   ├── ICtpTraderApi.cs
│   ├── CtpMdApiAdapter.cs
│   └── CtpTraderApiAdapter.cs
└── Models/
    ├── CtpSettings.cs
    ├── CtpInstrument.cs
    ├── CtpOrderState.cs
    └── CtpPositionState.cs
```

Native CTP 调用必须隔离在 `Native` 层。业务代码只依赖抽象接口，便于使用模拟实现进行单元测试。

## 4. 前置准备

需要准备：

1. 券商或 SimNow 分配的 CTP 账户。
2. `BrokerID`。
3. `UserID`。
4. 密码或授权码。
5. MD 前置地址。
6. Trader 前置地址。
7. `AppID`、`AuthCode` 等认证信息。
8. 与交易机架构一致的 CTP Native SDK。
9. Windows Visual C++ Runtime。

不要将凭证提交到仓库。优先使用：

- 环境变量。
- 本地未跟踪配置。
- 密钥管理系统。
- 部署平台注入变量。

## 5. Market 和 Symbol

### 5.1 定义 CTP Market

为国内期货增加独立 Market，避免与其他市场的合约代码混淆：

```csharp
public static class Market
{
    public const string CTP = "ctp";
}
```

如果不同交易所需要独立模型，也可以采用 `SHFE`、`DCE`、`CZCE`、`CFFEX` 等 Market。但大多数场景使用统一 `ctp` Market，并通过 CTP `ExchangeID` 区分交易所更容易维护。

### 5.2 LEAN Symbol

用户代码应使用标准期货 Symbol：

```csharp
var contract = Symbol.CreateFuture(
    "RB",
    Market.CTP,
    expiryDate);
```

其中：

- LEAN Ticker 使用统一品种代码。
- Expiry 使用该合约到期日。
- `Market.CTP` 标识国内 CTP 市场。

### 5.3 CTP 映射

映射器必须支持双向转换：

```text
LEAN Symbol
  ↔ CTP ExchangeID
  ↔ CTP InstrumentID
```

例如：

```text
LEAN: Future/RB/2025-10/ctp
CTP:  ExchangeID=SHFE, InstrumentID=rb2510
```

建议接口：

```csharp
public interface ICtpSymbolMapper
{
    CtpInstrument ToCtpInstrument(Symbol symbol);
    Symbol ToLeanSymbol(string exchangeId, string instrumentId);
}
```

不要只依赖正则表达式解析 `InstrumentID`。首次登录后应调用 `QryInstrument`，缓存：

- `InstrumentID`
- `ExchangeID`
- `ProductID`
- `ExpireDate`
- `PriceTick`
- `VolumeMultiple`
- `LongMarginRatio`
- `ShortMarginRatio`
- `MinLimitOrderVolume`
- `MaxLimitOrderVolume`

### 5.4 交易所映射

| CTP ExchangeID | 交易所 |
|---|---|
| `SHFE` | 上海期货交易所 |
| `DCE` | 大连商品交易所 |
| `CZCE` | 郑州商品交易所 |
| `CFFEX` | 中国金融期货交易所 |
| `INE` | 上海国际能源交易中心 |
| `GFEX` | 广州期货交易所 |

### 5.5 郑商所合约代码

郑商所 CTP 合约代码在不同接口版本或交易所规则下可能存在位数格式差异。转换器必须在 `QryInstrument` 返回结果后，以真实 `InstrumentID` 为权威，而不是强制自行补全年份格式。

## 6. 市场元数据

需要修改以下数据文件：

- `Data/symbol-properties/symbol-properties-database.csv`
- `Data/market-hours/market-hours-database.json`

### 6.1 Symbol Properties

示例：

```csv
ctp,RB,future,螺纹钢期货,CNY,10,1,1
ctp,HC,future,热轧卷板期货,CNY,10,1,1
ctp,AU,future,黄金期货,CNY,1000,0.02,1
ctp,AG,future,白银期货,CNY,15,1,1
ctp,IF,future,沪深300股指期货,CNY,300,0.2,1
```

实际乘数、最小变动价位、最小手数以 `QryInstrument` 和交易所当前规则为准。

### 6.2 市场交易时间

国内交易所、品种和夜盘时间不同。建议按品种定义：

```text
Future-ctp-RB-[*]
Future-ctp-AU-[*]
Future-ctp-IF-[*]
```

至少需要覆盖：

- 上午日盘。
- 下午日盘。
- 商品夜盘。
- 金融期货日盘。
- 盘中休市。
- 周末。
- 交易所节假日或特殊停市。
- 中国标准时间。

凌晨连续交易存在日期跨越。应以行情的 `ActionDay + UpdateTime` 重建真实交易时刻，而不是只使用自然日历日期。

## 7. 行情接入

### 7.1 实现 IDataQueueHandler

实现 `Common/Interfaces/IDataQueueHandler.cs` 中的接口：

```csharp
IEnumerator<BaseData> Subscribe(
    SubscriptionDataConfig config,
    EventHandler newDataAvailableHandler);

void Unsubscribe(SubscriptionDataConfig config);
void SetJob(LiveNodePacket job);
bool IsConnected { get; }
```

### 7.2 订阅流程

```text
Subscribe
→ 将 LEAN Symbol 转为 CTP InstrumentID
→ CTP SubscribeMarketData
→ 创建线程安全行情队列
→ OnRtnDepthMarketData 推送数据
→ 通知 LEAN 有新数据
```

每个 `SubscriptionDataConfig` 应拥有独立 Enumerator 或共享队列上的过滤视图。

### 7.3 Tick 转换

将 `OnRtnDepthMarketData` 转换为 LEAN `Tick`：

```csharp
var tradeTick = new Tick(
    exchangeTime,
    symbol,
    lastPrice,
    bidPrice,
    askPrice)
{
    Quantity = volumeDelta,
    BidSize = bidVolume,
    AskSize = askVolume
};
```

建议：

- `TickType.Trade` 输出最新价和增量成交量。
- `TickType.Quote` 输出买一、卖一及盘口量。
- Quote 和 Trade 分别维护行情序列。
- 无效价格不得直接传入 LEAN。
- CTP 使用最大浮点数表示无效值时必须过滤。

### 7.4 时间处理

CTP 行情时间字段通常包括：

- `TradingDay`
- `ActionDay`
- `UpdateTime`
- `UpdateMillisec`

转换规则：

1. 数据时区为中国标准时间。
2. Action Day 可能晚于或早于 Trading Day。
3. 夜盘行情应归属到正确的自然交易时刻。
4. 转换为 LEAN 统一的 UTC 时间。
5. 拒绝明显倒退或重复的旧行情。

### 7.5 聚合 K 线

第一阶段不要在 CTP 插件中自行生成所有分辨率 K 线。适配层只提供 Tick，由 LEAN Consolidator 生成：

- 秒线。
- 分钟线。
- 小时线。
- 日线。

这样可保持与回测行为一致。

### 7.6 行情回调线程

Native 回调应尽快返回：

```text
Native 回调
→ 复制数据结构
→ 入并发队列
→ 触发新数据事件
→ 回调立即返回
```

禁止在 CTP 回调线程中：

- 调用用户策略。
- 执行复杂 LINQ。
- 等待 LEAN 结果。
- 发起同步账户查询。
- 抛出未处理异常。

## 8. 交易适配

### 8.1 实现 IBrokerage

`CtpBrokerage` 应继承 `Brokerage` 并实现：

```csharp
bool PlaceOrder(Order order);
bool UpdateOrder(Order order);
bool CancelOrder(Order order);

List<Order> GetOpenOrders();
List<Holding> GetAccountHoldings();
List<CashAmount> GetCashBalance();
IEnumerable<BaseData> GetHistory(HistoryRequest request);

void Connect();
void Disconnect();
bool IsConnected { get; }
```

这里的 `PlaceOrder` 和 `CancelOrder` 只表示请求是否成功提交，不表示订单已被交易所接受。交易所状态必须通过异步回报更新。

### 8.2 订单字段映射

| LEAN | CTP |
|---|---|
| `MarketOrder` | `OrderPriceType=AnyPrice` |
| `LimitOrder` | `OrderPriceType=LimitPrice` |
| Buy | Direction=Buy |
| Sell | Direction=Sell |
| 开仓 | `CombOffsetFlag=Open` |
| 平仓 | `CombOffsetFlag=Close/CloseToday/CloseYesterday` |
| GTC/Day | `TimeCondition` |
| Broker ID | `OrderSysID` |
| 本地关联 | `OrderRef` |

初始版本建议仅支持：

- 市价单。
- 限价单。
- 撤单。
- GFD。
- IOC。
- 自动开平。

不建议在第一阶段支持：

- 条件单。
- Stop 单。
- 算法单。
- 跨交易所组合单。

### 8.3 开平仓判断

国内期货必须计算正确的开平仓标志。示意逻辑：

```text
Buy + 当前空仓  -> 开多
Sell + 当前多仓 -> 平多
Sell + 无多仓  -> 开空
Buy + 当前空仓 -> 平空
```

还需要处理：

- 同时存在多仓和空仓。
- 部分平仓。
- 反手仓。
- 今仓和昨仓。
- 投机、套利和套保持仓标志。

### 8.4 平今仓规则

上期所和能源中心常需要区分：

- `Close`
- `CloseToday`
- `CloseYesterday`

适配器应维护：

```text
合约
 + 方向
 + 投机/套保标志
 + 今仓
 + 昨仓
```

拆单顺序由交易所规则、手续费策略和用户设置决定：

1. 平今优先。
2. 平昨优先。
3. 拆成多笔平今、平昨指令。

拆单时必须维护父 LEAN Order 与多个 CTP Child Order 的关系。

### 8.5 OrderRef

CTP `OrderRef` 必须唯一。生成时至少考虑：

- `FrontID`
- `SessionID`
- 本进程唯一前缀
- 单调递增序列

不建议每次仅使用随机数。重连后应查询当前序列状态，避免与已有订单冲突。

## 9. 订单回报与成交事件

### 9.1 OnRtnOrder

`OnRtnOrder` 主要用于更新订单状态：

- Submitted
- PartiallyFilled
- Filled
- Canceled
- Invalid

但是不要仅根据 `OnRtnOrder` 生成全部成交记录。

### 9.2 OnRtnTrade

`OnRtnTrade` 才是生成实际成交的权威来源。

```csharp
OnOrderEvent(new OrderEvent(
    leanOrderId,
    symbol,
    tradeTimeUtc,
    OrderStatus.Filled,
    direction,
    tradePrice,
    fillQuantity,
    fee,
    message));
```

### 9.3 成交幂等

重连或补查询可能造成重复 Trade 回报。成交去重键建议为：

```text
ExchangeID + TradeID
```

必要时加入 `TraderID` 或 `OrderSysID`。

### 9.4 OnRspOrderInsert

处理：

- 价格错误。
- 合约错误。
- 数量错误。
- 资金不足。
- 订单类型不支持。
- 请求字段缺失。

### 9.5 OnErrRtnOrderInsert

表示交易所未接受该订单请求，应生成 `Invalid` 或对应拒单事件，并保留 CTP ErrorID 和错误消息。

### 9.6 OnRspOrderAction

处理撤单响应。撤单请求成功不等于撤单已完成，仍需要等待对应 `OnRtnOrder`。

## 10. 查询与账户同步

启动、登录和重连后至少查询：

- `QryInvestor`
- `QryInstrument`
- `QryTradingAccount`
- `QryInvestorPosition`
- `QryOrder`
- `QryTrade`
- `QryInstrumentMarginRate`
- `QryInstrumentCommissionRate`

转换到 LEAN：

| CTP 数据 | LEAN 数据 |
|---|---|
| 资金账户 | `CashAmount` |
| 投资者持仓 | `Holding` |
| 未完成订单 | `Order` |
| 成交 | `OrderEvent` |
| 合约乘数、跳动 | Symbol Properties |

资金字段至少考虑：

- 总权益或动态权益。
- 可用资金。
- 保证金。
- 冻结保证金。
- 冻结手续费。
- 平仓盈亏。
- 持仓盈亏。
- 当日手续费。

持仓需要区分：

- 多头与空头。
- 今仓与昨仓。
- 投机、套利与套保。
- 持仓成本。
- 持仓盈亏。
- 交易日切换。

LEAN 默认组合是净持仓模型。如果业务需要在同一合约同时保留多头和空头，必须额外评估组合模型、Holding 映射和风险模型。

## 11. Brokerage Factory

实现 `CtpBrokerageFactory`：

```csharp
public sealed class CtpBrokerageFactory : BrokerageFactory
{
    public CtpBrokerageFactory()
        : base(typeof(CtpBrokerage))
    {
    }

    public override IBrokerage CreateBrokerage(
        LiveNodePacket job,
        IAlgorithm algorithm)
    {
        return new CtpBrokerage(job, algorithm);
    }

    public override IBrokerageModel GetBrokerageModel(
        IOrderProvider orderProvider)
    {
        return new CtpBrokerageModel();
    }
}
```

`BrokerageData` 应从配置读取所有运行参数。Factory 不应直接创建文件日志、外部线程或 Native Session；这些资源由 Brokerage 生命周期管理。

## 12. Brokerage Model

`CtpBrokerageModel` 建议继承 `DefaultBrokerageModel`：

```csharp
public sealed class CtpBrokerageModel : DefaultBrokerageModel
{
    public override IReadOnlyDictionary<SecurityType, string>
        DefaultMarkets => new Dictionary<SecurityType, string>
        {
            [SecurityType.Future] = Market.CTP
        };
}
```

还应覆盖：

- 只允许 `SecurityType.Future`。
- 只允许支持的订单类型。
- 验证整数手数。
- 验证最小订单数量。
- 验证最大订单数量。
- 返回 CTP 特有手续费模型。
- 返回期货 Buying Power 模型。
- 配置 CNY 账户。

手续费模型至少支持：

- 固定每手。
- 按成交额比例。
- 开仓与平仓不同费率。
- 平今与平昨不同费率。
- 品种级覆盖。

## 13. 运行配置

在 `Launcher/config.json` 增加环境：

```json
"live-ctp": {
  "live-mode": true,
  "live-mode-brokerage": "CtpBrokerage",
  "data-queue-handler": [ "CtpBrokerage" ],

  "setup-handler": "QuantConnect.Lean.Engine.Setup.BrokerageSetupHandler",
  "result-handler": "QuantConnect.Lean.Engine.Results.LiveTradingResultHandler",
  "data-feed-handler": "QuantConnect.Lean.Engine.DataFeeds.LiveTradingDataFeed",
  "real-time-handler": "QuantConnect.Lean.Engine.RealTime.LiveTradingRealTimeHandler",
  "transaction-handler": "QuantConnect.Lean.Engine.TransactionHandlers.BrokerageTransactionHandler",

  "history-provider": [
    "BrokerageHistoryProvider",
    "SubscriptionDataReaderHistoryProvider"
  ]
}
```

建议配置项：

```json
"ctp-broker-id": "",
"ctp-user-id": "",
"ctp-password": "",
"ctp-app-id": "",
"ctp-auth-code": "",
"ctp-user-product-info": "",
"ctp-md-front": "",
"ctp-trader-front": "",
"ctp-holdings-mode": "net",
"ctp-close-priority": "today-first",
"ctp-flow-path": "./ctp-flow"
```

敏感配置不得写入版本控制。

## 14. Native SDK 隔离

建议定义接口：

```csharp
public interface ICtpMdApi
{
    void Connect();
    void Login();
    int Subscribe(string[] instrumentIds);
    int Unsubscribe(string[] instrumentIds);
    void Dispose();
}

public interface ICtpTraderApi
{
    void Connect();
    void Login();
    int SubmitOrder(CtpOrderRequest request);
    int CancelOrder(CtpCancelRequest request);
    void Dispose();
}
```

实现层通过 P/Invoke、C++/CLI 或自建 Native 桥接库调用 CTP。

注意：

- Native DLL 位数必须与进程一致。
- 加载依赖的 Visual C++ Runtime。
- 保持托管回调委托引用，防止被垃圾回收。
- 字符串编码显式处理，常见编码为 GBK。
- Native 回调对象只在回调期间有效，必须立即复制。
- 严格释放 Native Session 和 Event Sink。
- CTP 查询接口需要限流和队列化。

## 15. 连接和登录流程

### 15.1 行情会话

```text
创建 MD API
→ 注册前置
→ 初始化连接
→ OnFrontConnected
→ 登录
→ OnRspUserLogin
→ 恢复所有订阅
```

### 15.2 交易会话

```text
创建 Trader API
→ 注册前置
→ 注册认证信息
→ 初始化连接
→ OnFrontConnected
→ 客户端认证
→ 用户登录
→ 查询结算单确认
→ 必要时确认结算单
→ 查询账户、持仓、订单和成交
→ 允许报单
```

未完成结算单确认前，不应允许发单。

## 16. 断线重连

重连流程：

```text
OnFrontDisconnected
→ 停止继续发单
→ 等待重连
→ OnFrontConnected
→ 认证和登录
→ 恢复 Session/FrontID
→ 查询账户和持仓
→ 查询所有订单
→ 查询所有成交
→ 恢复本地订单映射
→ 重新订阅行情
→ 恢复交易
```

必须防止：

- 同一成交重复计入。
- 同一订单重复报出。
- 已在交易所的订单被误标记为取消。
- `OrderRef` 冲突。
- 断线期间使用旧持仓计算开平仓。
- 行情重连后使用过期数据生成 K 线。

## 17. 历史数据

CTP 主要用于低延迟实时行情，不适合作为唯一长期历史数据源。推荐：

1. 通过本地或远程 Data Provider 保存历史数据。
2. Warmup 使用 LEAN 历史数据。
3. Warmup 完成后切换至 CTP 实时行情。
4. CTP 行情只作为 Live `IDataQueueHandler`。

如果需要 `HistoryProvider` 支持，应明确 CTP 或数据商允许的查询范围和限额，并实现为独立 Provider。

## 18. 日志和安全

日志应包含：

- 会话连接和断开。
- `RequestID`。
- `OrderRef`。
- `OrderSysID`。
- `ExchangeID`。
- `InstrumentID`。
- CTP `ErrorID`。
- 查询分页和重试。
- 订单状态转换。

日志不得包含：

- 密码。
- `AuthCode`。
- 完整身份证或个人信息。
- 未脱敏账户标识。

## 19. 限流和重试

CTP 查询接口容易触发限流。实现统一请求队列：

- 请求间隔可配置。
- 每个请求带 `RequestID`。
- 支持超时。
- 超时后可重试只读查询。
- 禁止自动重试报单。
- 使用指数退避处理重连。
- 查询失败不能静默转为成功。

报单请求超时属于未知状态，必须通过查询订单恢复，不允许盲目重报。

## 20. 测试计划

### 20.1 单元测试

至少覆盖：

- InstrumentID 与 LEAN Symbol 双向映射。
- 涨跌停、无效价格和零价格过滤。
- 日盘及夜盘时间转换。
- Market/Limit 订单映射。
- 开多、开空、平多、平空。
- 平今、平昨拆单。
- 订单回报状态转换。
- 成交去重。
- CTP 错误码转换。
- 账户持仓转换。
- 重连恢复。

### 20.2 Mock 测试

Mock Native API 应可以触发：

- 前置连接与断开。
- 认证失败。
- 登录失败。
- 行情回调。
- 订单回报。
- 部分成交与全部成交。
- 撤单成功与撤单失败。
- 错单。
- 查询分页。
- 重连后历史回报。

### 20.3 SimNow 测试

在 SimNow 验证：

1. MD 和 Trader 登录。
2. 查询合约元数据。
3. 订阅一个日盘合约。
4. 订阅一个夜盘合约。
5. Tick 被 LEAN 消费。
6. 生成 Tick 聚合 K 线。
7. 市价单下单。
8. 限价单下单及撤单。
9. 部分成交与全部成交。
10. 平今仓和平昨仓。
11. 错单和资金不足。
12. 主动断线重连。
13. 重连后订单恢复。
14. 重启后成交不重复。
15. 账户持仓与 LEAN 持仓一致。

## 21. 生产上线检查清单

- [ ] Native SDK 位数正确。
- [ ] 凭证使用安全注入。
- [ ] 数据盘与交易盘分别验证。
- [ ] 所有目标品种已配置 Symbol Properties。
- [ ] 所有目标品种已配置交易时间。
- [ ] 平今和平昨规则验证。
- [ ] Buy/Sell 与持仓方向验证。
- [ ] Trade 幂等去重验证。
- [ ] Unknown Order 状态可通过查询恢复。
- [ ] 网络断开时禁止继续发单。
- [ ] 登录后完成所有查询再恢复交易。
- [ ] 报单超时不会自动重发。
- [ ] 行情队列积压有监控。
- [ ] 日切行为验证。
- [ ] 模拟交易长时间运行。
- [ ] 账户权益和 LEAN Portfolio 对账。
- [ ] 小资金或小手数灰度上线。
- [ ] 紧急停止和人工干预机制可用。

## 22. 分阶段实施计划

### 第一阶段：行情

- CTP MD 登录。
- 查询 Instrument。
- Symbol Mapper。
- `IDataQueueHandler`。
- Tick 转换和 LEAN 聚合。
- 夜盘与日盘时间测试。

### 第二阶段：账户只读

- Trader 认证和登录。
- 结算单确认。
- 查询资金、持仓、订单和成交。
- 将 CTP 状态映射到 LEAN。

### 第三阶段：基础交易

- Market/Limit 下单。
- 撤单。
- 订单状态事件。
- 成交事件。
- 自动开平与平今平昨。

### 第四阶段：生产化

- 断线重连。
- 查询恢复。
- 幂等处理。
- 限流和超时。
- 资金持仓对账。
- 长时间稳定性测试。
- 灰度实盘。

## 23. 最小可用版本建议

首个可用版本建议限定为：

- CTP MD 行情。
- 单账户。
- `SecurityType.Future`。
- Market/Limit Order。
- GFD。
- 净持仓模式。
- 自动开平。
- 平今、平昨基础规则。
- SHFE/DCE 两个交易所优先。
- 一个日盘品种。
- 一个夜盘品种。

先完成 RB、AU 或豆粕等代表性品种的闭环验证，再逐步扩展其他交易所和金融期货。

## 24. 常见问题

### 为什么订单回报已经完成，但 LEAN 组合没有变化？

可能使用 `OnRtnOrder` 生成了订单完成状态，但没有从 `OnRtnTrade` 生成成交。LEAN 的 Portfolio 更新依赖实际 Fill 事件。

### 为什么平仓被交易所拒绝？

优先检查：

- 是否区分今仓和昨仓。
- 上期所或能源中心是否要求 `CloseToday`。
- 是否使用了正确的持仓方向和投机套保标志。
- 本地持仓缓存是否在重连后更新。

### 为什么夜盘时间错误？

检查：

- 是否使用 ActionDay。
- 是否将 TradingDay 错当作自然发生日。
- 时区是否转换了两次。
- Market Hours 是否包含夜盘区间。

### 为什么断线后重复成交？

检查 Trade 去重键，重连查询与实时回调同时到达时也必须共享同一去重集合。

### 为什么历史回测与实盘结果差异较大？

优先检查：

- 最小价格跳动。
- 合约乘数。
- 手续费。
- 平今平昨规则。
- 保证金。
- 夜盘时间。
- 行情是否缺失 Bid/Ask。
- 回测 Fill Model 与 CTP 实际成交语义。

## 25. 基于 FtdcNet.CTP 的具体实现计划

### 25.1 依赖策略

使用 `C:\Works\Github\FtdcNet.CTP` 作为 CTP Managed API 基础。

该项目当前提供：

- `FtdcMdAdapter`：行情 API。
- `FtdcTdAdapter`：交易 API。
- `Conv.P2S<T>`：Native 指针到 Managed 结构体转换。
- CTP 6.7.13 结构体、枚举和事件。
- `CzceInstrumentResolver`：郑商所 3 位和 4 位合约代码解析。
- `win-x64` 和 `win-x86` Native Runtime 打包。

LEAN 目标框架为 `net10.0`，可以直接使用 FtdcNet.CTP 的 `netstandard2.0` Target。

推荐开发方式：

1. 在 `C:\Works\Github\FtdcNet.CTP` 中运行 `tools/pack-local.ps1`。
2. 将生成的包投递到 `C:\Works\LocalNuGet`。
3. LEAN 通过 `PackageReference` 引用 `FtdcNet.CTP 1.5.0`。
4. 修改 FtdcNet.CTP 时先重新打包，再执行 LEAN Restore。

不建议直接让 LEAN 引用另一个仓库的 `.csproj`：

- FtdcNet.CTP 的生产包包含多个 Native DLL。
- 项目源码构建依赖 Visual Studio 2026/v145 Native 工具链。
- 源码项目包含独立的 C++ 子模块和打包脚本。
- 直接 Project Reference 容易丢失 Runtime Assets，降低 LEAN 的可重复构建能力。

开发阶段如需调试托管封装，可以临时切换为 Project Reference，但最终提交使用 NuGet PackageReference。

### 25.2 LEAN 侧新增项目边界

第一版放在 LEAN 现有 `Brokerages` 项目中，不新建独立解决方案项目：

```text
Brokerages/Ctp/
├── CtpBrokerage.cs
├── CtpBrokerageFactory.cs
├── CtpBrokerageModel.cs
├── CtpDataQueueHandler.cs
├── CtpSymbolMapper.cs
├── CtpOrderMapper.cs
├── CtpOrderTracker.cs
├── CtpPositionTracker.cs
├── CtpAccountSynchronizer.cs
├── CtpRequestQueue.cs
├── CtpReconnectManager.cs
├── Adapters/
│   ├── ICtpMdSession.cs
│   ├── ICtpTdSession.cs
│   ├── FtdcMdSession.cs
│   └── FtdcTdSession.cs
└── Models/
    ├── CtpSettings.cs
    ├── CtpInstrument.cs
    ├── CtpOrderKey.cs
    ├── CtpOrderState.cs
    └── CtpPositionState.cs
```

`CtpBrokerage` 同时承担：

- `IBrokerage`：账户、订单、持仓。
- `IDataQueueHandler`：实时行情。

Factory 实现 `IBrokerageFactory`，由 `Composer` 自动发现。

### 25.3 FtdcNet.CTP 适配层

不得在 LEAN 业务对象中直接持有所有 Ftdc 事件和 Native 指针。增加两个内部会话接口：

```csharp
public interface ICtpMdSession
{
    event EventHandler<CtpMarketData> MarketDataReceived;
    event EventHandler<CtpConnectionEvent> ConnectionChanged;

    Task ConnectAsync(CancellationToken cancellationToken);
    void Subscribe(string instrumentId);
    void Unsubscribe(string instrumentId);
}

public interface ICtpTdSession
{
    event EventHandler<CtpOrderUpdate> OrderUpdated;
    event EventHandler<CtpTradeUpdate> TradeUpdated;
    event EventHandler<CtpConnectionEvent> ConnectionChanged;

    Task ConnectAsync(CancellationToken cancellationToken);
    Task<CtpSubmitResult> SubmitAsync(CtpOrderRequest request);
    Task<CtpCancelResult> CancelAsync(CtpCancelRequest request);
}
```

`FtdcMdSession` 包装 `FtdcMdAdapter`：

- `OnFrontEvent`
  - Connected：发送登录请求。
  - Disconnected：停止当前有效行情并进入重连状态。
- `OnRspEvent`
  - `OnRspUserLogin`：标记行情连接就绪。
  - `OnRspSubMarketData`：记录订阅确认。
- `OnRtnEvent`
  - `OnRtnDepthMarketData`：立即复制结构体并进入行情队列。

`FtdcTdSession` 包装 `FtdcTdAdapter`：

- `OnFrontEvent`：连接状态。
- `OnRspEvent`：
  - 认证。
  - 登录。
  - 结算确认。
  - 报单和撤单响应。
  - 账户、持仓、订单、成交和合约查询。
- `OnRtnEvent`：
  - `OnRtnOrder`
  - `OnRtnTrade`
  - `OnRtnInstrumentStatus`
- `OnErrRtnEvent`：
  - `OnErrRtnOrderInsert`
  - `OnErrRtnOrderAction`

`OnRspEvent` 和 `OnRtnEvent` 回调中先调用 `Conv.P2S<T>` 复制数据，再投递到内部队列。LEAN 组件不保存 Ftdc 回调的 `IntPtr`。

### 25.4 实现里程碑

#### 里程碑 M0：依赖与冒烟验证

目标：证明 FtdcNet.CTP 1.5.0 可以在 LEAN 的 `net10.0` 运行时加载并复制 Native Assets。

修改：

- `Brokerages/QuantConnect.Brokerages.csproj`
  - 添加 `PackageReference Include="FtdcNet.CTP" Version="1.5.0"`。
- LEAN 根目录增加或更新 `nuget.config`
  - 将 `FtdcNet.CTP*` 映射到 `C:\Works\LocalNuGet`。

验证：

```powershell
powershell C:\Works\Github\FtdcNet.CTP\tools\pack-local.ps1
dotnet restore QuantConnect.Lean.sln
dotnet build Brokerages\QuantConnect.Brokerages.csproj
```

验收：

- Restore 从预期本地源获取 FtdcNet.CTP。
- Brokerages 项目编译通过。
- `FtdcMdAdapter.GetApiVersion()` 和 `FtdcTdAdapter.GetApiVersion()` 可运行。
- 输出目录包含 CTP x64 Native DLL。

#### 里程碑 M1：会话与连接状态机

新增：

- `CtpSettings`
- `ICtpMdSession`
- `ICtpTdSession`
- `FtdcMdSession`
- `FtdcTdSession`
- `CtpReconnectManager`
- `CtpRequestQueue`

TD 状态机：

```text
Disconnected
→ FrontConnected
→ Authenticated
→ LoggedIn
→ SettlementConfirmed
→ SnapshotLoaded
→ TradingReady
```

MD 状态机：

```text
Disconnected
→ FrontConnected
→ LoggedIn
→ SubscriptionsRestored
```

验收：

- SimNow 登录成功。
- `FrontID`、`SessionID`、`MaxOrderRef` 被缓存。
- 结算确认完成。
- MD 和 TD 可独立断线、连接和重连。
- 所有查询调用共享限流队列。

#### 里程碑 M2：合约目录与 CZCE 处理

新增：

- `CtpInstrument`
- `CtpSymbolMapper`

实现启动查询：

- `ReqQryInstrument`
- 收集所有当前可交易合约。
- 只缓存 `EnumProductClassType.Futures`。
- 为 CZCE 启用 `CzceInstrumentResolver`。

约束：

- 普通交易所直接使用查询返回的 `InstrumentID`。
- CZCE 允许输入标准化 4 位代码，但订阅和报单必须使用 Resolver 返回的前置原始代码。
- `CzceInstrumentResolver` 的阻塞方法只能在后台任务中调用，禁止在 CTP 回调线程调用。

验收：

- SHFE `rb*`、DCE `m*`、CZCE `SA*` 合约均可双向映射。
- CZCE `SA2705` 等输入能根据前置实际合约表解析。
- `ExpireDate` 可转换为 LEAN Future Symbol 日期。

#### 里程碑 M3：实时行情闭环

新增：

- `CtpDataQueueHandler`
- 行情订阅注册表
- CTP 时间转换器

实现 `IDataQueueHandler`：

- `Subscribe`
- `Unsubscribe`
- `SetJob`
- `IsConnected`

转换 `ThostFtdcDepthMarketDataField`：

- `ActionDay + UpdateTime + UpdateMillisec` → UTC。
- `LastPrice` → Trade Tick。
- `BidPrice1/BidVolume1` → Quote Tick。
- `AskPrice1/AskVolume1` → Quote Tick。
- 累计 `Volume` → 单 Tick 成交量增量。
- 过滤 CTP 最大值哨兵和非法价格。

验收：

- `TestCtpMarketData` 策略收到 Tick。
- `TradeBar` 可由 LEAN Consolidator 正常生成。
- 同一合约多个订阅只调用一次 CTP Subscribe。
- 所有订阅者移除后执行 Unsubscribe。
- 夜盘 Tick UTC 时间不越界。

#### 里程碑 M4：订单和成交

新增：

- `CtpOrderMapper`
- `CtpOrderTracker`
- `CtpPositionTracker`

实现 LEAN 到 CTP 字段：

- Market → `AnyPrice`
- Limit → `LimitPrice`
- Buy/Sell → `EnumDirectionType`
- Open/Close → `EnumOffsetFlagType`
- GFD/GTC → `TimeCondition`
- Quantity → 整手
- `PriceTick` 校验

实现 CTP 到 LEAN 回报：

| Ftdc 事件 | LEAN 行为 |
|---|---|
| `OnRtnOrder` | Submitted、Canceled、Invalid 或状态更新 |
| `OnRtnTrade` | 真正的 Fill/Partial Fill |
| `OnRspOrderInsert` | 请求级错误 |
| `OnErrRtnOrderInsert` | 拒单 |
| `OnRspOrderAction` | 撤单请求响应 |
| `OnErrRtnOrderAction` | 撤单错误 |

订单关联键：

```text
BrokerID + InvestorID + FrontID + SessionID + OrderRef
```

成交去重键：

```text
ExchangeID + OrderSysID + TradeID
```

验收：

- 模拟限价单成功进入队列。
- `CancelOrder` 只在收到 CTP 最终回报后标记取消。
- 部分成交可重复产生正确的 `OrderEvent`。
- `OnRtnTrade` 重复不产生重复 Fill。
- 请求超时进入 Unknown 状态并等待查询恢复。

#### 里程碑 M5：账户、持仓和开平仓

实现查询：

- `ReqQryTradingAccount`
- `ReqQryInvestorPosition`
- `ReqQryOrder`
- `ReqQryTrade`
- `ReqQryInstrumentMarginRate`
- `ReqQryInstrumentCommissionRate`

新增：

- `CtpAccountSynchronizer`
- `CtpPositionTracker`

`GetAccountHoldings` 和 `GetCashBalance` 只返回已完成的查询快照，不允许返回半页数据。

平仓决策输入：

```text
Instrument
+ InvestorPosition
+ PosiDirection
+ PositionDate
+ HedgeFlag
+ TodayPosition
+ YdPosition
```

输出：

- Close
- CloseToday
- CloseYesterday
- 可能拆分为多个 Child Orders

验收：

- 资金余额映射为 CNY。
- 多仓和空仓可分别查询。
- 开多、平多、开空、平空映射正确。
- SHFE 平今和平昨规则通过模拟测试。
- 重连后持仓缓存从查询结果重建。

#### 里程碑 M6：Brokerage Model 和 LEAN 配置

新增或修改：

- `Common/Market.cs`：增加 `Market.CTP`
- `Common/Brokerages/CtpBrokerageModel.cs` 或放入 Brokerages CTP 目录
- `Data/symbol-properties/symbol-properties-database.csv`
- `Data/market-hours/market-hours-database.json`
- `Launcher/config.json`

`CtpBrokerageModel` 约束：

- 只支持 Future。
- 第一阶段只支持 Market/Limit。
- 只支持 DAY/GTC 对应的 CTP TimeCondition。
- 只允许整数手。
- 使用 CTP 合约的乘数和 PriceTick。
- 提供 CTP Fee/Buying Power 模型。

运行配置：

```json
"live-ctp": {
  "live-mode": true,
  "live-mode-brokerage": "CtpBrokerage",
  "data-queue-handler": [ "CtpBrokerage" ],
  "setup-handler": "QuantConnect.Lean.Engine.Setup.BrokerageSetupHandler",
  "result-handler": "QuantConnect.Lean.Engine.Results.LiveTradingResultHandler",
  "data-feed-handler": "QuantConnect.Lean.Engine.DataFeeds.LiveTradingDataFeed",
  "real-time-handler": "QuantConnect.Lean.Engine.RealTime.LiveTradingRealTimeHandler",
  "transaction-handler": "QuantConnect.Lean.Engine.TransactionHandlers.BrokerageTransactionHandler"
}
```

验收：

- `Composer` 能找到 `CtpBrokerageFactory` 和 `CtpBrokerage`。
- `Market.CTP` 能创建 Future Security。
- `BrokerageSetupHandler` 能初始化资金、持仓和未完成订单。

#### 里程碑 M7：重连恢复与生产保护

新增或完善：

- `CtpReconnectManager`
- Trade 去重缓存
- OrderRef 持久化
- 行情订阅恢复
- 未知订单状态查询

重连顺序：

```text
停止发单
→ 认证/登录
→ 确认结算单
→ 查询账户和持仓
→ 查询订单
→ 查询成交
→ 对账本地映射
→ 恢复行情订阅
→ 允许发单
```

保护措施：

- 报单未知状态时禁止重复提交。
- 达到查询失败阈值时停止自动交易。
- 密钥不写入日志。
- Native 回调异常被捕获并记录。
- 进程退出时取消队列、注销事件、释放 Adapter。

### 25.5 测试项目计划

在 `Tests/Brokerages/Ctp` 增加：

```text
CtpSymbolMapperTests.cs
CtpTimeConverterTests.cs
CtpOrderMapperTests.cs
CtpOrderTrackerTests.cs
CtpPositionTrackerTests.cs
CtpDataQueueHandlerTests.cs
CtpBrokerageModelTests.cs
CtpReconnectTests.cs
FtdcMdSessionTests.cs
FtdcTdSessionTests.cs
```

测试时使用 Mock Session，不依赖 SimNow：

1. 订阅和退订。
2. Tick 分发。
3. 夜盘时间。
4. 郑商所代码解析。
5. OrderRef 生成。
6. 订单部分成交。
7. 成交重复回报。
8. 撤单响应与最终状态。
9. 平今平昨拆单。
10. 断线重连恢复。

集成测试单独放置，由环境变量控制，避免标准测试自动连接外部网络。

### 25.6 推荐提交顺序

1. 引入 FtdcNet.CTP PackageReference 和 Native 加载冒烟测试。
2. 增加 Ctp Market、基础配置和模型。
3. 增加 Ftdc Session 包装和连接状态机。
4. 增加合约查询、Symbol Mapper 和 CZCE Resolver。
5. 增加实时行情 Data Queue。
6. 增加账户、持仓、订单和成交查询。
7. 增加下单、撤单及订单状态机。
8. 增加平今平昨和费用模型。
9. 增加重连恢复。
10. 增加 SimNow 集成测试和上线检查。

每个步骤都必须保持 LEAN 可编译，不允许一次提交同时引入未验证的 Native、交易状态和主循环改动。

### 25.7 验收终态

最终必须证明以下完整链路：

```mermaid
flowchart LR
    Ctp[CtpDataQueueHandler] --> Slice[LEAN TimeSlice]
    Slice --> Algo[OnData]
    Algo --> Order[LEAN MarketOrder/LimitOrder]
    Order --> Broker[CtpBrokerage]
    Broker --> Ftdc[FtdcTdAdapter.ReqOrderInsert]
    Ftdc --> Rtn[OnRtnOrder / OnRtnTrade]
    Rtn --> Event[LEAN OrderEvent]
    Event --> Portfolio[Portfolio 更新]
```

SimNow 最终验收：

1. 日盘和夜盘行情正常。
2. Tick 和分钟线时间正确。
3. 限价单提交、排队和撤单。
4. 订单部分成交和全部成交。
5. 多空开平仓。
6. 平今与平昨。
7. 资金和持仓快照对账。
8. 网络断开后自动恢复。
9. 重启后订单和成交不重复。
10. 退出后 Native DLL 和会话干净释放。

## 26. 独立 CTP 行情采集与 K 线持久化模块

### 26.1 定位

独立行情模块不依赖 LEAN `Launcher`、`AlgorithmManager` 或交易 Brokerage，仅依赖：

- FtdcNet.CTP。
- 合约元数据。
- CTP 交易日和交易时段。
- 本地持久化层。

它可以作为独立 Windows Service、Console Worker 或 Generic Host 运行。输出供 LEAN、研究程序和其他系统共同读取。

推荐目标：

```text
CTP Tick
→ 时间与合约归一化
→ 线程安全队列
→ 1 分钟 K 线聚合
→ 1 分钟原始落盘
→ 3/5/15/30/60 分钟及日 K 派生
→ 持久化与归档
```

1 分钟 K 线是唯一派生基准。更高周期只能由已完成的 1 分钟 K 线生成，避免不同周期重复解释 Tick 逻辑。

### 26.2 可复用的现有原型

`C:\Works\Github\FtdcNet.CTP\tools\tick-collector` 已覆盖原型能力：

- 使用 `FtdcTdAdapter` 查询全部期货合约。
- 使用多个 `FtdcMdAdapter` 分片订阅。
- 使用 `Channel<TickSnapshot>` 解耦 Native 回调。
- 记录 `ticks`。
- 合成 `bars_1m`。
- 使用 DuckDB 批量写入。
- 支持 CZCE 3 位/4 位合约归一。
- 支持取消订阅、重连和基础进度统计。

它不应继续扩展为单个大 `Program.cs`。生产实现应保留其已经验证的 CTP 调用方式，拆分为独立职责组件。

### 26.3 项目结构

建议在 FtdcNet.CTP 仓库或独立仓库中创建：

```text
CtpMarketCollector/
├── CtpMarketCollector.csproj
├── Program.cs
├── appsettings.json
├── Hosting/
│   ├── CollectorHostedService.cs
│   └── ShutdownCoordinator.cs
├── Sessions/
│   ├── CtpMdSession.cs
│   ├── CtpTdSession.cs
│   ├── CtpConnectionState.cs
│   └── CtpReconnectPolicy.cs
├── Instruments/
│   ├── ContractDiscoveryService.cs
│   ├── ContractStore.cs
│   └── InstrumentCodeNormalizer.cs
├── Ingestion/
│   ├── TickNormalizer.cs
│   ├── TickValidator.cs
│   ├── TickDispatcher.cs
│   └── CtpTimeConverter.cs
├── Aggregation/
│   ├── MinuteBarAggregator.cs
│   ├── DerivedBarAggregator.cs
│   ├── BarClock.cs
│   ├── TradingSessionResolver.cs
│   └── VolumeDeltaTracker.cs
├── Persistence/
│   ├── IMarketDataStore.cs
│   ├── DuckDbMarketDataStore.cs
│   ├── ParquetArchiveWriter.cs
│   ├── BarRebuilder.cs
│   └── DataRepairService.cs
└── Models/
    ├── CtpTick.cs
    ├── InstrumentSnapshot.cs
    ├── BarKey.cs
    ├── MinuteBar.cs
    └── CollectorHealth.cs
```

模块只在 `Sessions` 包和 Ftdc Event Adapter 中引用 CTP 类型。其他层只使用内部模型。

### 26.4 进程架构

```mermaid
flowchart LR
    TD[FtdcTdAdapter] --> Discovery[合约发现]
    Discovery --> Subscription[订阅计划]
    Subscription --> MD[FtdcMdAdapter 分片]
    MD --> Normalize[Tick 归一化]
    Normalize --> Queue[有界内存队列]
    Queue --> Raw[Raw Tick 批量写入]
    Queue --> Minute[1 分钟聚合器]
    Minute --> Store1m[1 分钟写入]
    Store1m --> Derived[派生周期聚合]
    Derived --> StoreN[多周期写入]
    Store1m --> Archive[Parquet 归档]
```

各模块关系：

1. TD 会话只负责合约、交易日和账户认证。
2. MD 分片只负责行情连接、订阅和回调接收。
3. 回调线程只复制结构体并入队。
4. 归一化线程处理时间、合约和价格有效性。
5. 聚合线程合成 1 分钟 K 线。
6. Writer 单线程批量提交数据库。
7. 派生线程从已提交的 1 分钟记录生成其他周期。

### 26.5 核心数据模型

#### Tick

```text
exchange_id
instrument_ctp
instrument_normalized
trading_day
action_day
event_time
received_time
last_price
volume_cumulative
turnover_cumulative
open_interest
bid1 / bid_volume1
ask1 / ask_volume1
source_sequence
```

保留 `event_time` 和 `received_time`：

- `event_time`：ActionDay、UpdateTime、UpdateMillisec 转换后的行情时间。
- `received_time`：本机收到数据的 UTC 时间，用于延迟分析。

#### 1 分钟 K 线

```text
instrument
exchange
trading_day
session_id
bar_time
open
high
low
close
volume
turnover
open_interest
tick_count
cum_volume
cum_turnover
complete
source_revision
```

主键：

```text
(exchange, instrument_normalized, bar_time)
```

建议所有周期使用相同主键结构和同一合约标识，便于 Upsert 与重建。

### 26.6 CTP 连接与合约发现

启动顺序：

```text
读取本地合约缓存
→ 启动 TD
→ 认证并登录
→ 必要时确认结算单
→ 查询 QryInstrument
→ 更新合约缓存
→ 构建订阅列表
→ 启动 MD 分片
→ MD 登录
→ 分批订阅
→ 校验订阅确认
```

合约筛选规则：

- `ProductClass == Futures`。
- `InstrumentID` 非空。
- 排除组合合约，例如包含 `&`。
- 根据配置筛选交易所或产品。
- 默认只订阅配置中的合约，不盲目订阅全部市场。
- `IsTrading` 只作为当前状态，不永久删除合约。

合约缓存至少按交易日刷新。缓存可让行情模块在 TD 查询较慢时先完成 MD 订阅，但最终仍应以 `ReqQryInstrument` 回包为准。

### 26.7 MD 分片

单个 MD Session 可订阅大量合约，但订阅、重连和回调容错仍需要分片。

建议配置：

```json
"marketData": {
  "shardCount": 2,
  "subscribeBatchSize": 200,
  "subscribeIntervalMs": 200,
  "queueCapacity": 2000000
}
```

合约采用稳定 Hash 分片：

```text
shard = hash(ExchangeID + InstrumentID) % shardCount
```

同一合约始终进入同一 Session，避免重连时订阅在多个 Session 间漂移。

每个分片维护：

- 连接状态。
- 登录状态。
- 已请求订阅集合。
- 已确认订阅集合。
- 已退订集合。
- 最后 Tick 收包时间。
- 重连次数。
- 当前积压量。

### 26.8 Native 回调边界

`OnRtnDepthMarketData` 的正确处理方式：

```csharp
if (e.Param == IntPtr.Zero)
{
    return;
}

var nativeTick = Conv.P2S<ThostFtdcDepthMarketDataField>(e.Param);
var copy = CtpTickSnapshot.From(nativeTick);

if (!_tickChannel.Writer.TryWrite(copy))
{
    _health.MarkQueueOverflow(copy.InstrumentID);
}
```

回调内不得：

- 等待数据库。
- 等待文件系统。
- 聚合 K 线。
- 调用 `ReqQryInstrument`。
- 阻塞在日志锁。
- 保存 `IntPtr`。

队列满不能静默丢失。至少执行：

- 增加丢失计数。
- 记录合约和时间。
- 停止依赖该段数据的 K 线完整性标记。
- 发出告警。
- 根据策略切换到降级或终止进程。

对于行情存储场景，数据静默丢失比进程重启更危险。建议关键生产模式在持续积压时主动停止并切换备用节点，而不是继续产出不完整 K 线。

### 26.9 时间转换

时间转换必须集中在一个 `CtpTimeConverter` 中。

输入：

- `TradingDay`
- `ActionDay`
- `UpdateTime`
- `UpdateMillisec`
- 合约交易时段

输出：

- 中国本地行情时间。
- UTC 时间。
- `TradingDay`
- 交易会话 ID。
- 所属分钟。

不能只使用 `TradingDay` 构造自然日时间。夜盘属于新交易日，但 `ActionDay` 才更接近实际发生日期。

时间校验：

- 时间必须落入已配置交易时段，或明确标记为异常。
- 同合约事件时间不允许无解释地大幅倒退。
- 允许小范围网络乱序，例如数秒。
- 跨午夜使用交易时段而不是字符串排序。
- 时钟修正只影响 `received_time`，不改写 CTP `event_time`。

### 26.10 1 分钟聚合

每个合约维护独立状态：

```text
Instrument
TradingDay
CurrentMinute
Open/High/Low/Close
VolumeDelta
TurnoverDelta
OpenInterest
LastCumulativeVolume
LastCumulativeTurnover
TickCount
LastTickTime
```

每个 Tick 的逻辑：

```text
计算分钟桶
→ 若进入新分钟，结束旧分钟
→ 若同一分钟，更新 OHLC
→ 计算累积成交量差
→ 计算累积成交额差
→ 保存最新持仓量
→ 累加 TickCount
```

累计量差：

```text
deltaVolume = current.Volume - last.Volume
```

若结果为负：

- 视为交易日或交易时段重置。
- 记录 volume reset。
- 从当前累计值开始，不从前一个值扣减。
- 标记当前 Session 的边界。

第一条 Tick 不应简单把全天累计成交量作为本分钟成交量，否则首分钟会污染总量。

### 26.11 K 线完成策略

有三种完成方式：

1. 收到同合约下一分钟的第一条 Tick。
2. 交易时段结束。
3. 心跳检测分钟到期并超过延迟窗口。

推荐使用事件时间水位线：

```text
watermark = maxEventTime - lateness
```

例如 `lateness = 3 秒`。当 watermark 超过分钟结束时间时，将该分钟标记为完成。

但 CTP 行情可能停顿，不能仅以本机时钟完成。若合约在整分钟之后没有新 Tick，必须区分：

- 市场正常无成交。
- 行情断开。
- 配置时间段错误。
- 单合约不活跃。

只有在连接健康且交易时段有效时，才允许生成或关闭空行情区间。默认不自动创建无 Tick 的空 K 线。

### 26.12 迟到 Tick

如果 Tick 归属已经完成的分钟：

- 如果仍在允许的 Late Window 内，更新该 1 分钟记录并增加 Revision。
- 如果已超过窗口，写入 Raw Tick，但不直接修改正式 K 线。
- 标记修复任务，由重建服务从 Raw Tick 重算。

不建议直接将迟到 Tick 的累计成交量差加入已完成 K 线，因为可能与之后 Tick 包含的累计值重复。

### 26.13 派生周期

支持周期：

- 3m
- 5m
- 15m
- 30m
- 60m
- 日线

派生必须从完整的 1 分钟 K 线读取：

```text
Open   = 第一根 1 分钟 Open
High   = max(High)
Low    = min(Low)
Close  = 最后一根 1 分钟 Close
Volume = sum(Volume)
Turnover = sum(Turnover)
OI     = 最后一根 1 分钟 OpenInterest
```

60 分钟和日线不要简单使用自然小时或自然日向下取整。应使用交易日和交易时段边界。

示例：

```text
日盘 09:00
休市 10:15-10:30
15 分钟桶只在连续交易区间内推进
60 分钟桶不能跨休市拼接
```

对于夜盘跨自然日：

- 使用 `event_time` 决定实际顺序。
- 使用 `trading_day` 决定所属交易日。
- 生成日线时以交易日归并，而不是 UTC 或自然日归并。

### 26.14 持久化设计

推荐三层存储：

#### 热数据

DuckDB 或本地数据库保存：

- 最近数天 Tick。
- 当前交易日 1 分钟数据。
- 当前派生周期。
- 最新合约元数据。
- 运行状态和检查点。

#### 冷数据

按日期归档到 Parquet：

```text
data/
├── ticks/
│   └── 2026/11/30/
│       └── exchange=SHFE/instrument=rb2701.parquet
├── bars_1m/
│   └── 2026/11/30/
│       └── futures/*.parquet
└── bars_derived/
    ├── resolution=5m
    └── resolution=1d
```

#### 元数据

保存：

- 合约信息。
- 数据版本。
- 最后交易日。
- 每合约最后写入时间。
- 聚合水位线。
- 修复任务。

如果第一阶段只保留 DuckDB，可以使用现有 TickCollector 的实现。生产阶段应每日分区并归档，避免单文件无限增长。

### 26.15 数据库表

```sql
CREATE TABLE ticks (
    exchange VARCHAR NOT NULL,
    instrument VARCHAR NOT NULL,
    instrument_ctp VARCHAR NOT NULL,
    trading_day DATE NOT NULL,
    event_time TIMESTAMP NOT NULL,
    received_time TIMESTAMP NOT NULL,
    last_price DOUBLE NOT NULL,
    cumulative_volume BIGINT NOT NULL,
    cumulative_turnover DOUBLE NOT NULL,
    open_interest DOUBLE,
    bid_price DOUBLE,
    bid_volume BIGINT,
    ask_price DOUBLE,
    ask_volume BIGINT,
    source_sequence BIGINT
);

CREATE TABLE bars_1m (
    exchange VARCHAR NOT NULL,
    instrument VARCHAR NOT NULL,
    trading_day DATE NOT NULL,
    session_id VARCHAR,
    bar_time TIMESTAMP NOT NULL,
    open DOUBLE NOT NULL,
    high DOUBLE NOT NULL,
    low DOUBLE NOT NULL,
    close DOUBLE NOT NULL,
    volume BIGINT NOT NULL,
    turnover DOUBLE,
    open_interest DOUBLE,
    tick_count INTEGER NOT NULL,
    complete BOOLEAN NOT NULL,
    revision INTEGER NOT NULL,
    updated_at TIMESTAMP NOT NULL,
    PRIMARY KEY (exchange, instrument, bar_time)
);

CREATE TABLE collector_checkpoint (
    shard_id INTEGER NOT NULL,
    instrument VARCHAR NOT NULL,
    last_event_time TIMESTAMP,
    last_cumulative_volume BIGINT,
    last_cumulative_turnover DOUBLE,
    last_bar_revision INTEGER,
    PRIMARY KEY (shard_id, instrument)
);
```

派生周期可以使用统一表：

```sql
CREATE TABLE bars_derived (
    resolution VARCHAR NOT NULL,
    exchange VARCHAR NOT NULL,
    instrument VARCHAR NOT NULL,
    trading_day DATE NOT NULL,
    bar_time TIMESTAMP NOT NULL,
    open DOUBLE,
    high DOUBLE,
    low DOUBLE,
    close DOUBLE,
    volume BIGINT,
    turnover DOUBLE,
    open_interest DOUBLE,
    source_minute_count INTEGER,
    complete BOOLEAN,
    updated_at TIMESTAMP,
    PRIMARY KEY (resolution, exchange, instrument, bar_time)
);
```

### 26.16 写入策略

CTP 回调不直接写数据库。

Writer 策略：

- Tick 每 1,000～100,000 条批量写入。
- 1 分钟 K 线每次完成时批量 Upsert。
- 事务提交间隔默认 1 秒，可配置。
- 最小化单行 SQL。
- 使用 DuckDB Appender 写 Raw Tick。
- 使用参数化批量语句写 K 线。
- 禁止每个 Tick 打开数据库连接。
- 数据库写入由单 Writer 持有。

如果数据库写入失败：

1. 停止清空待写批次。
2. 重试有限次数。
3. 写本地紧急文件。
4. 标记本段聚合不完整。
5. 达到阈值后停止服务并告警。

### 26.17 断线与数据缺口

CTP API 无法保证断线期间的完整 Tick 补齐。因此：

- 记录每个 MD Session 的断开区间。
- 记录断开后首条 Tick 的事件时间。
- 对该区间关联的 1 分钟标记 `gap=true`。
- 不能使用累计成交量差误算整个断线期间的成交量。
- 可选从其他行情源补历史。

`Volume` 和 `Turnover` 在断线重连后应采用：

```text
首条 Tick 后重置累计量基准
```

否则累计量跨越断线的增量会被错误归入当前分钟。

### 26.18 启动恢复

进程重启时：

1. 读取合约缓存。
2. 恢复未完成分钟状态。
3. 从数据库读取每合约最后累计成交量。
4. 恢复或重新查询当前交易日。
5. 连接 MD。
6. 重新订阅。
7. 对首条 Tick 判断是否跨越了 Session/Volume Reset。
8. 如果无法可靠恢复，将该分钟标记为不完整并开始新分钟。

不要从派生 K 线恢复 1 分钟状态。派生数据必须可重建。

### 26.19 修复与重建

保存 Raw Tick 的目的不是实时交易，而是：

- 事后检查。
- 纠正迟到数据。
- 修复累计量差。
- 重新生成 1 分钟。
- 重新生成所有派生周期。
- 验证数据质量。

重建任务顺序：

```text
Raw Tick
→ 重新排序
→ 去重
→ 生成 1 分钟
→ 事务替换指定区间
→ 重新生成派生周期
```

重建必须指定：

- 交易所。
- 合约。
- 时间区间。
- 交易日。

禁止对正在实时写入的同一合约无锁重建。

### 26.20 LEAN 数据输出

采集模块可以同时维护两种输出：

1. 分析型 DuckDB/Parquet。
2. LEAN 回测数据格式。

LEAN 输出需新增独立 Exporter：

- 使用 LEAN Ticker 和 Market 命名。
- 按交易日分文件。
- Minute TradeBar 使用 LEAN 的时间和价格精度格式。
- 生成 ZIP 归档。
- 写入对应 `Data/future/ctp/minute` 或自定义 Data Provider 路径。

建议不要让采集器直接知道 LEAN 主程序实现，只输出标准化 CSV、Parquet 或通过共享 DTO。这样采集服务不会反向依赖 Engine。

### 26.21 监控指标

至少暴露：

```text
ctp_md_connected
ctp_md_login_ok
ctp_subscribed_count
ctp_subscription_errors
ctp_tick_received_total
ctp_tick_dropped_total
ctp_tick_out_of_order_total
ctp_tick_latency_ms
ctp_queue_depth
ctp_writer_batch_size
ctp_writer_latency_ms
ctp_bar_1m_completed_total
ctp_bar_1m_revisions_total
ctp_gap_total
ctp_reconnect_total
ctp_last_tick_time
ctp_last_bar_time
```

告警规则建议：

- 行情连接正常但 30 秒无 Tick。
- 订阅成功率低于 99%。
- Queue 达到 70%。
- 任何 Tick 丢弃。
- Writer 连续失败。
- 1 分钟完成数突然停止。
- 某合约持续乱序或累计量重置异常。

### 26.22 配置示例

```json
{
  "Ctp": {
    "BrokerId": "",
    "UserId": "",
    "Password": "",
    "AppId": "",
    "AuthCode": "",
    "MarketFront": "tcp://host:port",
    "TraderFront": "tcp://host:port",
    "FlowRoot": "./data/flow",
    "ProductionMode": true
  },
  "Collector": {
    "ShardCount": 2,
    "SubscribeBatchSize": 200,
    "SubscribeIntervalMs": 200,
    "QueueCapacity": 2000000,
    "FlushIntervalMs": 1000,
    "LateTickToleranceMs": 3000,
    "ClosePartialBars": true,
    "PersistRawTicks": true
  },
  "Storage": {
    "HotDatabase": "./data/market-live.duckdb",
    "ArchiveRoot": "./data/archive",
    "ArchiveAfterDays": 2
  },
  "Subscriptions": {
    "Exchanges": [ "SHFE", "DCE", "CZCE" ],
    "Products": [ "rb", "hc", "m", "SA" ],
    "FrontMonthsOnly": false
  }
}
```

敏感字段通过环境变量覆盖，不提交真实值。

### 26.23 从现有 TickCollector 开始的改造顺序

1. 提取 `TickSnapshot`、`BarRow` 和 `ContractInfo` 到 Models。
2. 将 MD 分片代码提取为 `CtpMdSession`。
3. 将 TD 合约查询提取为 `ContractDiscoveryService`。
4. 将 `ConsumeLoop` 拆为 Normalizer、Aggregator 和 Writer。
5. 引入 `IMarketDataStore`，隔离 DuckDB。
6. 增加交易时段解析，不依赖 `DateTime.Now`。
7. 为 1 分钟增加 `complete/revision/gap` 字段。
8. 将 Tick 丢弃改为明确降级或失败策略。
9. 增加 5m、15m、60m、日线派生 Worker。
10. 增加每日 Parquet 归档。
11. 增加启动恢复和数据重建。
12. 增加健康检查、结构化日志和运行摘要。

### 26.24 验收标准

独立模块上线前至少满足：

1. 对同一 Tick 输入集合产生确定性的 1 分钟 K 线。
2. 断线重连不会重复计算累计成交量。
3. 夜盘跨零点时间正确。
4. 午休和交易时段边界正确。
5. CZCE 三位、四位合约映射正确。
6. 高负载时 Tick 不静默丢失。
7. 进程重启后可恢复未完成分钟。
8. 1 分钟修订后派生周期自动重建。
9. Raw Tick、1m、5m、15m、60m 和日线可相互核对。
10. DuckDB 热数据可归档到 Parquet。
11. LEAN Exporter 产生的数据可被回测读取。
12. 24 小时持续运行无 Native 回调异常泄漏。
13. 退出时 Native Adapter、Channel、Writer 和数据库正常释放。

## 27. 高性能与低延迟实现要求

### 27.1 性能目标

性能目标必须采用可测量指标，不能只使用“高性能”作为定性描述。

推荐首版目标：

| 指标 | 目标 |
|---|---|
| Native 回调处理时间 P99 | 小于 20 微秒 |
| Tick 入采样队列 P99 | 小于 50 微秒 |
| Tick 到 1 分钟状态更新 P99 | 小于 1 毫秒 |
| 订阅期间持续吞吐 | 至少 200,000 Tick/s |
| Queue Drop | 正常运行期间必须为 0 |
| K 线完成到落盘 | P99 小于 1 秒 |
| Gen0 分配 | 热路径基本为零新增对象 |
| 断线恢复订阅完成 | 小于 5 秒，视前置而定 |

以上目标需要通过本机构建机和目标合约数实测。若设备或前置无法达到，应记录实际基线，不降低测试可信度。

### 27.2 热路径边界

实时热路径定义为：

```text
OnRtnDepthMarketData
→ 转换为内部 Tick
→ 无锁或单写入者队列
→ 时间/价格校验
→ 1 分钟聚合状态更新
```

持久化、日志、指标输出、Parquet、日线派生和告警不进入 Native 回调热路径。

不得在热路径中：

- 写文件或数据库。
- `Task.Run` 创建新任务。
- 使用 `async/await`。
- 使用 LINQ。
- 使用字符串拼接。
- 使用 JSON 序列化。
- 抛出正常业务异常。
- 查询 Dictionary 多次后重复创建对象。
- 等待锁、网络或磁盘。
- 调用用户代码。

### 27.3 FtdcNative 回调优化

`FtdcNet.CTP` 的回调对象包含 `IntPtr`，热路径只允许做三件事：

```csharp
var native = Conv.P2S<ThostFtdcDepthMarketDataField>(e.Param);
var tick = CtpTick.From(ref native);
_ringBuffer.TryEnqueue(tick);
```

其中：

- `Conv.P2S<T>` 立即复制 Native 数据。
- 回调结束后不保留任何 `IntPtr`。
- `CtpTick` 优先使用结构体。
- `event_time`、价格、盘口量和累计量在内部结构中保存为值类型。
- Native 回调不发送普通事件给多个订阅者。

`FtdcNet.CTP` 结构体为 Reference Class，第一次 Marshal 会产生对象。若实测对象分配成为瓶颈，可在 FtdcNet.CTP 增加经过验证的结构体快照转换层，但必须通过 ABI/Layout 测试，不得直接手写 CTP struct layout 替代现有封装。

### 27.4 数据结构

#### Tick 使用值类型

```csharp
public readonly struct CtpTick
{
    public int InstrumentId;
    public long EventTimeTicks;
    public long ReceivedTimeTicks;
    public double LastPrice;
    public long CumulativeVolume;
    public double CumulativeTurnover;
    public double OpenInterest;
    public double BidPrice;
    public int BidVolume;
    public double AskPrice;
    public int AskVolume;
}
```

使用整数 Instrument ID：

```text
CTP InstrumentID string
→ 合约元数据加载时分配 InstrumentKey
→ 热路径只传递 InstrumentKey
```

禁止每个 Tick 反复：

- 创建合约字符串。
- 解析年月。
- `Dictionary` 使用不稳定字符串 Key。
- 使用 UTC 时区库转换。

时区和交易时段预计算到每个合约或每个交易日。

### 27.5 队列选择

默认不要使用 `BlockingCollection<T>`。高吞吐路径推荐：

1. 单生产者单消费者固定环形缓冲区。
2. 多 MD 分片分别拥有自己的环形缓冲区。
3. 每个 Shard 对应一个 Consumer。
4. Consumer 固定线程，不为每批数据创建 Task。

流程：

```text
MD Shard 1 callback -> RingBuffer 1 -> Consumer 1
MD Shard 2 callback -> RingBuffer 2 -> Consumer 2
MD Shard N callback -> RingBuffer N -> Consumer N
                                      -> Aggregator/Writer
```

如果多个 MD Session 将数据送入同一队列，生产者可使用 `Channel<T>`，但应关闭隐式异步等待开销：

- `SingleReader = true`
- `SingleWriter = false`
- `TryWrite`
- 专用 Consumer Thread

选择环形缓冲时需要：

- 预分配固定容量。
- 幂等覆盖策略或明确 Drop。
- Sequence Number。
- `Volatile`/CAS 状态同步。
- 避免回调分配队列项。
- Record queue overflow 高水位。

### 27.6 分片与并发

MD 分片是性能和故障隔离边界：

```text
ShardKey = Hash(ExchangeID, InstrumentID)
```

同一合约始终进入同一个 Shard，这样：

- 不需要跨线程同步同一合约聚合状态。
- 每个合约的 Tick 顺序天然保留。
- Volume 累计量基准由单线程维护。
- K 线状态无需全局锁。

生产建议：

- 1～2 个 MD 前置时从 2 Shard 开始。
- 每个 Shard 单 Consumer。
- 不为每个合约启动线程。
- CPU 核心足够时最多一个 Shard 独占一个物理核心。
- Shard 数增加到吞吐不再上升时停止。

### 27.7 聚合器设计

每个 Shard 使用数组或开放寻址表保存 Instrument State：

```csharp
public sealed class MinuteBarState
{
    public long CurrentMinute;
    public double Open;
    public double High;
    public double Low;
    public double Close;
    public long Volume;
    public double Turnover;
    public double OpenInterest;
    public int TickCount;
    public long LastCumulativeVolume;
    public double LastCumulativeTurnover;
}
```

优化规则：

- 合约加载阶段建立 `InstrumentKey -> State` 数组索引。
- 热路径以整数索引访问。
- 不创建新的 Bar 对象。
- 只在 Bar 完成时生成 `MinuteBar` 值。
- 避免每 Tick 创建 `DateTime`。
- 使用整数 `UnixMilliseconds` 或 Tick Value。
- 分钟桶通过整数除法计算。
- 只在完成 K 线时格式化时间。

示例：

```csharp
var minute = eventTimeTicks / TimeSpan.TicksPerMinute * TimeSpan.TicksPerMinute;
```

对于中国时区，避免在热路径反复调用 NodaTime。交易时段、时间戳偏移应在合约初始化或交易日切换时预计算。

### 27.8 Writer 拓扑

数据库写入不应在每个 Shard 线程中直接执行。

推荐拓扑：

```text
Shard Consumers
→ Completed Bar Ring / Tick Batch
→ Single Database Writer
→ DuckDB Appender / Parquet
```

Single Writer 的优势：

- DuckDB 单连接。
- 避免数据库并发锁。
- 有序批处理。
- 可以控制内存和 I/O。
- 可记录每批提交延迟。

写入规则：

- Raw Tick 使用 DuckDB Appender。
- 1 分钟使用批量 Upsert。
- 每秒或达到 Batch Size 时提交。
- 默认 Batch Size 50,000～100,000 Tick。
- 不执行逐条 `INSERT`。
- 不在 Writer 中进行字符串拼接 SQL。
- 使用参数化语句或 Appender。
- 日志和数据库错误不要重新进入行情队列。

如果 Raw Tick 持久化使 Queue 无法跟上行情，应首先增加 Writer 批次和 I/O 设备性能；不要让聚合线程等待写盘。

### 27.9 Tick 与 K 线解耦

Raw Tick 写入失败时不应阻塞 1 分钟聚合。

建议分两个独立消费路径：

```text
Tick Normalizer
├── Raw Tick Writer Queue
└── Minute Aggregator Queue
```

若 Tick Writer 慢：

- 可以扩大 Raw Tick Queue。
- 可以切换为顺序日志文件。
- 监控 Raw Queue 高水位。

但不允许因 Raw 数据写盘导致实时 1 分钟状态落后。

### 27.10 低延迟日志

热路径只写：

- 原子计数器。
- 无阻塞状态标记。
- 可选每 N 秒采样。

日志采用后台队列：

```text
热路径 -> Lock-free Metrics -> 监控线程 -> 日志/Prometheus
```

不要：

- 每个 Tick 打日志。
- 每个 K 线序列化 JSON。
- 在 Native 回调中格式化字符串。
- 在多个线程同时写同一文本文件。

错误路径允许日志，但错误事件必须在热路径快速复制后交给后台日志器。

### 27.11 内存管理

低延迟要求稳定 GC：

- 预分配 Ring Buffer。
- 预分配 Tick Batch 数组。
- 复用 Bar State。
- 复用数据库 Appender 生命周期。
- 避免 Regex。
- 避免闭包和匿名委托。
- 避免在回调中使用 `string.Format`。
- 避免生成临时 List/LINQ Sequence。
- 合约元数据预加载。
- 交易日切换时才创建对象。

需要持续监控：

- Gen0/Gen1/Gen2 次数。
- 每秒分配字节。
- GC Pause。
- GC Pinned Object。
- P99 延迟。

若 P99 明显受 GC 影响，再考虑：

- Server GC。
- `GCHeapHardLimit`。
- 固定池大小。
- 减少大对象。
- 将对象拆为值类型数组。

不要仅设置 GC 参数而不先消除热路径分配。

### 27.12 CTP 字符串转换

合约查询阶段允许字符串操作：

```text
CTP InstrumentID
→ Intern in InstrumentCatalog
→ InstrumentKey
```

行情回调阶段只做：

```text
InstrumentID lookup
→ Key
→ State
```

可使用：

- `Dictionary<string, int>` 只用于转换。
- 字典启动时预热。
- 未知合约只在慢路径查询目录。
- 相同字符串实例使用时不再分配。
- CZCE 归一只在合约发现阶段执行。

### 27.13 延迟时钟

测量至少四段时间：

```text
Native Callback Received
→ Queue Enqueued
→ Tick Normalized
→ Minute State Updated
→ Database Committed
```

使用：

```csharp
Stopwatch.GetTimestamp()
```

并记录：

- P50
- P95
- P99
- P99.9
- Max
- Queue Depth
- Batch Wait

不要只记录平均值。平均值无法反映停顿和 GC 尾延迟。

### 27.14 有界队列与背压

行情模块必须定义明确的背压策略。

推荐：

- Queue 70%：告警。
- Queue 90%：停止日志、统计和非必要派生任务。
- Queue 100%：
  - 生产数据完整性优先：停止进程并切换备用节点。
  - 可接受部分缺失：原子记录 Drop，但标记受影响分钟。

不允许在 Queue 满时通过同步等待阻塞 CTP 回调。

若采用 `DropOldest`，必须记录被覆盖的数据区间，并将受影响 K 线标为不完整。首选 `Fail-Fast`，因为不能构造看似完整但实际不可信的历史数据。

### 27.15 派生周期异步化

3m、5m、15m、30m、60m、日线不属于低延迟实时采集热路径。

由 `bars_1m` 完成事件触发异步 Worker：

```text
MinuteBar Committed
→ Derived Queue
→ Derived Aggregator
→ Derived Store
```

优点：

- 复杂交易时段逻辑不影响 Tick。
- 派生 Worker 可故障重启。
- 数据修复后可以全量重新派生。
- 1 分钟采集性能不随派生周期数量下降。

只有当策略要求实时分钟以上信号时，才在内存中同时更新目标周期；仍然以落盘 1 分钟为权威记录。

### 27.16 多进程拓扑

高吞吐生产部署建议拆为两个进程：

```text
Collector Process
  CTP -> Tick Queue -> 1m Aggregation -> append-only Journal

Persistence Process
  Journal -> DuckDB/Parquet -> Derived Bars -> Repair
```

Journal 可使用本地顺序文件或共享内存。Collector 只依赖低延迟顺序写入，所有复杂查询和归档转移到第二进程。

单机初版可以先使用单进程多线程。只有压测显示 DuckDB、Parquet 或查询干扰实时路径时，再拆分进程。

### 27.17 CPU 与操作系统优化

可选优化，必须在实测后使用：

- Windows 高性能电源计划。
- 使用固定线程名方便诊断。
- 关键 Shard 和 Consumer 设置 Thread Priority。
- CPU 亲和仅在专用采集机上设置。
- 数据目录位于 NVMe。
- CTP Flow、热数据库和归档使用分开的磁盘。
- 禁止实时杀毒扫描数据目录。
- 防止数据库目录使用网络盘。
- 禁止运行周期性压缩或备份争抢写盘。

线程亲和通常最后启用。NUMA、虚拟机调度和防火墙可能抵消硬编码 CPU 亲和的收益。

### 27.18 压力测试

#### 离线 Replay 测试

将预录制 Tick 放入队列，验证：

- 顺序与实时路径相同。
- 1 分钟结果确定。
- 不同 Shard 数的吞吐。
- Queue 高水位。
- CPU 核心使用率。
- GC 次数。
- 写入延迟。

#### 合成 Tick 测试

使用可控生成器：

- 100, 500, 1,000, 5,000 合约。
- 每合约 2、10、100 Tick/s。
- 运行 30 分钟。
- 插入断线和乱序。
- 插入累计量重置。
- 插入极端 Queue 压力。

#### 实盘 Shadow 测试

与现有采集器并行运行一段交易日，对比：

- Tick 数。
- 最后一价。
- 1 分钟 OHLC。
- Volume。
- Turnover。
- OpenInterest。
- Tick 迟到和丢失。
- K 线 Close 时间。

### 27.19 性能回归门槛

每个版本至少记录：

```text
平均吞吐 Tick/s
P50/P99/P99.9 Tick Path Latency
最大 Queue Depth
Drop Count
Gen0/Gen1/Gen2
每秒分配 MB
Writer Commit P99
CPU
磁盘写入 MB/s
```

以下任意情况必须阻止发布：

- 正常负载存在 Queue Drop。
- P99 比上一稳定版回退超过 20%。
- 新增每 Tick 对象分配。
- 1 分钟结果与基线不一致。
- Writer 故障导致热路径阻塞。
- 断线恢复导致累计成交量重复。

### 27.20 推荐首版实现组合

在完成正确性前，使用较简单但仍高效的组合：

```text
FtdcNet.CTP
+ 2～4 个 MD Shard
+ Channel<TickSnapshot>
+ 每 Shard 单线程
+ 值类型 Tick 快照
+ 单 Writer DuckDB Appender
+ 1 分钟内存聚合
+ 后台派生 Worker
+ Parquet 按日归档
```

先验证正确性与稳定吞吐。只有性能压测证明 `Channel`、Marshalling 或 GC 为瓶颈时，再引入：

- 固定环形缓冲。
- Process 级多线程拆分。
- 更底层 Snapshot 转换。
- Journal 文件。
- CPU 亲和。

低延迟优化不能牺牲：

- 完整性标记。
- 成交量语义。
- 断线恢复。
- 可重建性。
- 配置和运维可见性。

## 28. C# 高性能内存技术使用规范

### 28.1 适用原则

高性能 C# 技术必须用于已经被剖析确认的瓶颈。优先级是：

```text
减少分配
→ 减少复制
→ 减少跨线程切换
→ 缩短锁和等待
→ 最后才使用 Unsafe/原生内存
```

不要为了“低延迟”同时引入所有底层技术。每增加一种技术，必须增加对应测试：

- 生命周期测试。
- ABI 或布局测试。
- 越界测试。
- 并发所有权测试。
- 性能回归测试。

`FtdcNet.CTP` 已经负责 CTP ABI Marshal，因此热路径优化应从封装边界之后开始，不要先重写 Native 结构体布局。

### 28.2 技术选择矩阵

| 技术 | 建议等级 | 适用位置 | 关键约束 |
|---|---|---|---|
| `readonly struct` | 强烈推荐 | Tick、Bar Snapshot、订单状态键 | 保持小对象、避免可变共享状态 |
| `Span<T>` | 强烈推荐 | 同步解析、缓冲区切片、批量编码 | 不能跨异步边界 |
| `ReadOnlySpan<T>` | 强烈推荐 | 只读协议解码、字符串查找 | 不能逃逸到堆和异步 |
| `Memory<T>` | 按需使用 | 异步网络读取、跨阶段缓冲区 | 比 Span 多一层抽象，仅跨异步时使用 |
| `ArrayPool<T>` | 推荐 | Tick 批次、导出缓冲、I/O 缓冲 | 必须无论成功或异常都归还 |
| `MemoryPool<T>` | 谨慎使用 | 固定大小数据块流水线 | 追踪 Owner 生命周期，避免忘记释放 |
| `stackalloc` | 谨慎使用 | 数十至数百字节临时缓冲 | 禁止用于较大或循环增长缓冲 |
| `ref struct` | 按需使用 | 扫描器、零分配解析器 | 不能装箱、不能跨异步或堆 |
| `Unsafe` | 仅验证后使用 | 已测量的关键拷贝或 Native 互操作 | 必须有边界与单元测试 |
| `NativeMemory` | 仅 Native 边界 | 需传给 Native 的长生命周期内存 | 必须精确 Free，避免泄漏 |
| `Channel<T>` | 第一阶段推荐 | CTP 回调和消费者解耦 | 热路径对象仍需尽量值类型化 |
| 固定 Ring Buffer | 高负载推荐 | 每 Shard 的实时 Tick 队列 | 必须定义背压、顺序和覆盖语义 |

### 28.3 Struct

Tick、Quote、成交快照、Bar Snapshot 优先使用值类型：

```csharp
public readonly struct CtpTickSnapshot
{
    public readonly int InstrumentKey;
    public readonly long EventTimeTicks;
    public readonly long ReceivedTimeTicks;
    public readonly double LastPrice;
    public readonly long CumulativeVolume;
    public readonly double CumulativeTurnover;
    public readonly double OpenInterest;
    public readonly double BidPrice;
    public readonly int BidVolume;
    public readonly double AskPrice;
    public readonly int AskVolume;
}
```

约束：

- 热路径结构应尽量小且字段紧凑。
- 不保存托管字符串。
- 不保存列表、字典、委托或可变引用。
- 使用 `InstrumentKey` 代替 `InstrumentID`。
- 需要字符串和复杂元数据时，通过 Catalog 查回。
- 仅在 Bar 完成或持久化边界生成 Rich Object。

若结构体过大，例如超过 128～256 字节，应先剖析复制成本。不要因 `struct` 而盲目增大 Tick。

### 28.4 Span 与 ReadOnlySpan

`Span<T>` 适用于同步、短生命周期处理：

- 解析 CTP 字符串。
- 批量编码 CSV/二进制。
- 分割订阅包。
- 从缓冲区读取定长字段。
- 对相邻 Tick 做切片处理。

示例：

```csharp
public static bool TryReadInt(ReadOnlySpan<char> source, out int value)
{
    return int.TryParse(source, CultureInfo.InvariantCulture, out value);
}
```

`ReadOnlySpan<char>` 可用于只读解析，但不应跨异步或存入普通字段。

错误示例：

```csharp
Task Process(ReadOnlySpan<byte> data);
```

正确替代是使用 `ReadOnlyMemory<byte>`，或将数据同步解析为值类型。

CTP `Conv.P2S<T>` 返回的是 Managed Class。不要为了使用 Span 直接重新解释 `IntPtr`，除非在 FtdcNet.CTP 内增加经过验证的 Native 快照 API。

### 28.5 Memory

`Memory<T>` 只用于确实跨异步边界的数据，例如：

- 顺序日志异步写入。
- 批次上传。
- Parquet 导出缓冲区。
- 网络扩展数据源。

核心行情热路径应尽量使用值类型队列，不使用 `Memory<CtpTick>` 包装每条 Tick。

正确模式：

```text
一批 Tick -> Memory<byte> 或 ArraySegment
→ 异步 Writer
```

错误模式：

```text
每 Tick 创建 Memory<byte>
→ 异步写入
```

### 28.6 ArrayPool

`ArrayPool<T>` 用于短生命周期、大批量临时缓冲：

- Tick 批次。
- CSV/JSON/二进制序列化缓冲。
- 数据库批量导入缓冲。
- Parquet 转换缓冲。

```csharp
var buffer = ArrayPool<CtpTickSnapshot>.Shared.Rent(capacity);
try
{
    writer.Write(buffer.AsSpan(0, count));
}
finally
{
    ArrayPool<CtpTickSnapshot>.Shared.Return(buffer, clearArray: false);
}
```

约束：

- 只归还确实从 Pool 租借的数组。
- 归还后不得继续访问。
- 保存引用类型时必须 `clearArray: true`。
- 对纯值类型缓冲可以 `clearArray: false`，但不能泄漏敏感数据。
- 不要将池化数组保存到长期聚合状态中。
- 测试所有异常分支都执行 Return。

当 Ring Buffer 是进程生命周期对象时，不使用 ArrayPool 租借后长期持有，直接一次性预分配。

### 28.7 MemoryPool

`MemoryPool<T>` 适合固定块大小的异步 I/O 流水线，例如 Writer 从固定数据块读取。

```text
MemoryPool<byte>.Rent
→ 填充顺序日志或二进制块
→ 异步写入
→ Dispose Owner
```

它不是 Tick 内存分配的首选。Collector 第一版可以使用：

- 固定 `CtpTickSnapshot[]` Ring Buffer。
- `ArrayPool<byte>` 序列化缓冲。

只有出现大量块所有权交接时才引入 `MemoryPool<T>`。

### 28.8 stackalloc

`stackalloc` 只用于很小且大小固定的临时缓冲：

- 数字转字符串。
- 单个订单或合约代码解析。
- 极短固定格式时间。
- 小型变长字段扫描。

```csharp
Span<char> numericBuffer = stackalloc char[32];
```

禁止：

- 在循环中分配数 KB 或更多数据。
- 让 `stackalloc` 大小来自外部输入。
- 对 10 万级 Tick 批次使用 `stackalloc`。
- 跨 `try`、异步或异常边界逃逸。

过度使用 `stackalloc` 可能导致栈溢出，并不比对象池更安全。

### 28.9 ref struct

`ref struct` 适合将多个 Span 组合为只读解析视图：

```csharp
public readonly ref struct CtpLineView
{
    public readonly ReadOnlySpan<char> Instrument;
    public readonly ReadOnlySpan<char> Exchange;

    public CtpLineView(ReadOnlySpan<char> line)
    {
        ...
    }
}
```

适用场景：

- 文本格式解析。
- Journal Replay。
- CSV 到字段的零分配扫描。

不适用于：

- Ring Buffer 元素。
- `Channel<T>`。
- Task 参数。
- 类字段。
- 需要在 Writer 阶段保留的对象。

因为 `ref struct` 不能跨异步和托管堆，所以不要让它侵入业务状态模型。

### 28.10 Unsafe

`Unsafe` 只用于已经通过 BenchmarkDotNet 等工具验证的关键点，例如：

- 固定布局值类型读取。
- 已验证的连续内存拷贝。
- 高性能 Ring Buffer 槽位访问。
- 与 Native API 交换明确生命周期的结构。

要求：

- 封装在单独小方法。
- 对输入长度进行显式检查。
- 使用 Debug Assert。
- 提供安全实现作为性能基线。
- 有随机边界测试。
- 不跨组件暴露裸指针。

如果收益低于 10% 或只能改善平均值，不建议引入 Unsafe。

### 28.11 NativeMemory

`NativeMemory` 只在 CTP/Native 层已确定需要长生命周期缓冲时使用。

可能场景：

- 专用 Native 回调副本缓冲。
- Ftdc 系统信息缓冲。
- Native 只能引用的连续内存。
- 与其他 Native 组件共享缓冲区。

不应将 `NativeMemory` 用于普通 Tick 聚合，因为普通托管数组更容易管理。每次 Native Allocation 必须对应确定的 Free。

推荐包装：

```csharp
public sealed class NativeBuffer : IDisposable
{
    private unsafe void* _ptr;
    private nuint _length;

    public void Dispose()
    {
        if (_ptr is not null)
        {
            unsafe
            {
                NativeMemory.Free(_ptr);
            }
            _ptr = null;
        }
    }
}
```

必须使用线程安全的 Dispose 语义，并在 Finalizer 中仅作为兜底。

### 28.12 Ring Buffer 的内存布局

固定队列优先按 Slot 存储 Tick，不保存分配对象：

```csharp
public sealed class TickRingBuffer
{
    private readonly CtpTickSnapshot[] _slots;
    private long _writeSequence;
    private long _readSequence;
}
```

单生产者单消费者模式：

- 生产者只修改写序号。
- 消费者只修改读序号。
- Slot 大小固定。
- 容量为 2 的幂时可使用位掩码。
- 使用 `Volatile.Read/Write` 公开 Sequence。
- 写入完成前不得公开新序号。
- Queue Full 时不覆盖有效数据。

对于多生产者，应优先每 MD Shard 独立 Ring，避免复杂 MPMC 原子逻辑。

### 28.13 固定缓冲区与对象池

以下对象应一次预分配：

- 每合约 Bar State。
- 每 Shard Ring Buffer。
- Instrument Catalog。
- CTP 订阅批次数组。
- Writer Batch 数组。

以下对象可使用 ArrayPool：

- DuckDB 导入缓冲。
- 序列化字节缓冲。
- Journal 编码缓冲。
- 导出临时数据。

以下对象不应池化：

- Ftdc Adapter 生命周期。
- 小型不可变配置。
- 低频警告对象。

### 28.14 具体实现层次

| 层 | 推荐技术 |
|---|---|
| Native CTP 回调 | `Conv.P2S<T>`，立即复制为 struct |
| MD Shard 队列 | 固定 Ring Buffer，首版可用 `Channel<T>` |
| Tick 归一化 | `readonly struct`、整数 Key、整数 Tick Time |
| 时间字段解析 | `ReadOnlySpan<char>` |
| 1 分钟状态 | 预分配数组中的 Bar State |
| 1 分钟完成快照 | 小型 struct |
| Raw Tick 写入 | `ArrayPool<T>` Batch + DuckDB Appender |
| 异步 I/O | `Memory<T>` 或 `MemoryPool<T>` |
| 文本/二进制导出 | `Span<byte>` + ArrayPool |
| Native 长缓冲 | `NativeMemory`，限制在 Native Adapter |
| 极端微优化 | `Unsafe`，必须通过 Benchmark |

### 28.15 性能剖析

优化顺序：

1. 先运行 `Release`，禁止使用 Debug 数据判断。
2. 使用 BenchmarkDotNet 验证局部函数和转换。
3. 使用 EventPipe/dotnet-trace 查看线程和 CPU。
4. 使用分配分析工具观察 Gen0 和每秒分配。
5. 使用 ETW 或 PerfView 观察 GC Pause。
6. 使用压测验证 Queue Depth。
7. 最后考虑 Unsafe 和 NativeMemory。

至少建立三组基准：

- `ManagedCopyBaseline`
- `SpanVersion`
- `UnsafeVersion`

只有在正确性完全一致且收益稳定时才替换基线。

### 28.16 禁止事项

以下做法禁止进入生产实现：

- 直接保存 Ftdc 回调 `IntPtr`。
- 手写未经 ABI 验证的 CTP 结构体布局。
- 在 CTP 回调中 Marshal 后再次分配大量对象。
- `Span<T>` 逃逸到异步方法。
- `ArrayPool` 租借后忘记归还。
- `stackalloc` 使用运行时输入长度。
- 使用 `NativeMemory` 但没有 `try/finally` Free。
- 为每个 Tick 使用 `Task`。
- 使用全局锁保护所有合约。
- 为了减少对象数量使用共享可变 struct。
- 在还未压测时引入 Unsafe。

### 28.17 推荐落地顺序

1. `readonly struct CtpTickSnapshot`。
2. 字典预热和整数 InstrumentKey。
3. `Channel<T>` 单 Shard 单消费者。
4. `ReadOnlySpan<char>` 替代合约和时间解析的子串。
5. ArrayPool Writer Batch。
6. 整数时间和预计算交易时段。
7. 性能基准。
8. 仅在基准证明瓶颈时替换为 Ring Buffer。
9. 仅在真正需要 Native 块生命周期时使用 NativeMemory。
10. 最后验证 Unsafe 优化。

该顺序可以保持首版代码可审计、易测试，同时为后续低延迟优化保留清晰边界。

## 29. 中立行情与数据平台设计

### 29.1 边界原则

行情接收、Tick、K 线和持久化不属于 LEAN 或 CTP。它们属于独立的通用市场数据平台。

必须满足：

- 核心领域模型不引用 `QuantConnect.*`。
- 核心领域模型不引用 `CTP.*`。
- 支持期货、股票、基金、ETF、指数、期权、外汇、债券和加密资产。
- Tick 和 K 线可被 LEAN、研究平台、回放服务、风控系统和其他交易系统消费。
- 供应商适配器只负责输入协议转换。
- 消费系统适配器只负责输出协议转换。
- 存储格式和交易系统存储路径解耦。

推荐系统边界：

```text
Market Data Adapters
  CTP / 股票柜台 / 交易所 API / 文件导入
        ↓
Neutral Market Data Core
  Instrument / Tick / Quote / Trade / Bar / Session
        ↓
Neutral Storage
  DuckDB / Parquet / Journal / Object Store
        ↓
Consumers
  LEAN / Backtest / Research / Risk / Monitoring / Replay
```

### 29.2 解决方案拆分

不要把行情核心放在 LEAN 的 `Brokerages` 中。建议独立仓库或解决方案：

```text
MarketData.sln
├── MarketData.Abstractions
├── MarketData.Core
├── MarketData.Aggregation
├── MarketData.Storage
├── MarketData.Persistence.DuckDB
├── MarketData.Persistence.Parquet
├── MarketData.Replay
├── MarketData.Adapters.Ctp
├── MarketData.Adapters.Sse
├── MarketData.Adapters.Szse
├── MarketData.Adapters.Crypto
├── MarketData.Export.Lean
├── MarketData.Worker
└── MarketData.Tests
```

如果第一阶段仍保留在 `FtdcNet.CTP` 仓库：

```text
FtdcNet.MarketData
FtdcNet.MarketData.Ctp
FtdcNet.MarketData.Storage
FtdcNet.MarketData.Worker
```

项目依赖方向：

```text
Abstractions
↑
Core -> Aggregation -> Storage
↑
Adapters.Ctp
↑
Worker
```

`MarketData.Export.Lean` 依赖 LEAN 格式或单独导出 DTO，但 `Core` 和 `Storage` 不依赖 LEAN。

### 29.3 中立 Instrument 模型

Instrument 使用稳定业务主键，不使用任何单一平台的 Symbol 对象：

```csharp
public readonly record struct InstrumentKey(
    string Market,
    string Exchange,
    string Product,
    string Symbol,
    string SecurityType,
    string Currency,
    DateOnly? Expiry);
```

如果热路径需要极致性能，Catalog 将 `InstrumentKey` 映射为整数内部 ID：

```csharp
public readonly record struct InstrumentId(int Value);
```

基础字段：

```text
instrument_key
exchange
market
vendor_symbol
normalized_symbol
security_type
product
currency
price_tick
contract_multiplier
lot_size
expiry
strike
right
trading_sessions
settlement_type
active_from
active_to
```

不要在核心模型中直接加入 CTP 专有字段。供应商字段放在 Mapping：

```text
supplier = CTP
supplier_exchange = SHFE
supplier_symbol = rb2510
instrument_key = cn.futures.shfe.rb.202510
```

### 29.4 Tick 模型

统一 Tick 不应只包含 LastPrice。它要能表达：

- 成交 Tick。
- 报价 Tick。
- 深度盘口更新。
- 交易状态。
- 统计量快照。

推荐事件化模型：

```csharp
public enum MarketEventKind
{
    Trade,
    Quote,
    Depth,
    OpenInterest,
    TradingStatus,
    Settlement
}

public readonly struct MarketEventHeader
{
    public readonly InstrumentId Instrument;
    public readonly long ExchangeTimeTicks;
    public readonly long ReceiveTimeTicks;
    public readonly long Sequence;
    public readonly MarketEventKind Kind;
}
```

具体事件：

```text
TradeEvent
  instrument
  exchange_time
  receive_time
  price
  quantity
  cumulative_volume
  cumulative_turnover
  direction

QuoteEvent
  bid_price
  bid_size
  ask_price
  ask_size

DepthEvent
  side
  level
  price
  size
  operation

InstrumentStateEvent
  open_interest
  pre_settlement
  upper_limit
  lower_limit
  trading_status
```

对于 CTP 的一次 `DepthMarketData` 同时包含成交、盘口和统计字段，可以在 Adapter 生成一个 `MarketDataSnapshot`，内部再拆为：

- `TradeEvent`
- `QuoteEvent`
- `InstrumentStateEvent`

不能要求所有系统都将这些字段塞入一个 Tick 类。

### 29.5 统一 K 线模型

K 线模型不包含交易所专有语义：

```text
instrument
resolution
resolution_anchor
trading_day
session_id
start_time
end_time
open
high
low
close
volume
quote_volume
trade_count
open_interest
settlement_price
is_complete
is_regular_session
has_gap
revision
source_quality
```

`resolution` 使用独立值：

```text
1s
1m
3m
5m
15m
30m
1h
4h
1d
1w
1mo
```

不要把所有周期都编码为自然时间 `TimeSpan`。周线、月线和交易日线还需要 Calendar/Session 语义。

### 29.6 Asset Type 扩展

核心模型通过 `SecurityType` 或独立枚举支持：

```text
Stock
Future
Option
Index
Fund
Etf
Fx
Crypto
Bond
Swap
CommoditySpot
```

各类型元数据通过扩展属性，而不是让基础 Instrument 字段无限膨胀：

```text
FutureMetadata
  expiry
  contract_month
  multiplier
  tick_size
  delivery_type

OptionMetadata
  underlying
  expiry
  strike
  right
  exercise_style

StockMetadata
  listing_date
  board
  lot_size
  price_limit
  currency

CryptoMetadata
  base_asset
  quote_asset
  venue_symbol
  inverse
```

热路径只使用内部 `InstrumentId` 获取已经预计算的 Metadata State。

### 29.7 Adapter 契约

每个供应商 Adapter 实现统一接口：

```csharp
public interface IMarketDataAdapter
{
    string AdapterId { get; }
    ValueTask ConnectAsync(CancellationToken cancellationToken);
    ValueTask SubscribeAsync(
        IReadOnlyList<InstrumentKey> instruments,
        CancellationToken cancellationToken);
    ValueTask UnsubscribeAsync(
        IReadOnlyList<InstrumentKey> instruments,
        CancellationToken cancellationToken);
    IAsyncEnumerable<MarketDataEnvelope> ReadAsync(
        CancellationToken cancellationToken);
}
```

但 CTP 这种极低延迟回调可能不适合 `IAsyncEnumerable` 直接承载每 Tick。允许 Adapter 提供：

```csharp
public interface IMarketDataSink
{
    bool TryWrite(in MarketDataEnvelope envelope);
}
```

CTP Adapter 将 `ThostFtdcDepthMarketDataField` 复制为中立快照：

```text
FtdcNet.CTP Type
→ CtpMarketDataAdapter
→ MarketDataSnapshot
→ 中立 Ring Buffer
```

CTP 类型不得进入 Aggregation、Storage 或 Consumer 项目。

### 29.8 交易时段模型

交易时间不能硬编码为 CTP。使用独立 Calendar：

```text
SessionCalendar
  instrument
  timezone
  regular_sessions
  premarket
  postmarket
  auction
  trading_day_rule
  holidays
  break_periods
```

交易所 Adapter 只提供 Source 时间；Core 使用 Session Calendar 计算：

- `trading_day`
- `session_id`
- `regular/extended`
- 分钟桶
- 日线归并边界。

股票 T+1、期货夜盘、加密资产 7x24 都通过同一模型表达：

| 类型 | Calendar 示例 |
|---|---|
| 股票 | 09:30-11:30、13:00-15:00，盘前盘后 |
| 期货 | 日盘、休市、夜盘，跨自然日交易日 |
| 加密资产 | 全天候交易，UTC 日界或交易所定义日界 |
| 外汇 | 区域市场或 24x5 Session |

### 29.9 Aggregation 中立化

聚合器只处理通用事件：

```csharp
public interface IBarAggregator
{
    bool TryProcess(
        in TradeEvent trade,
        in InstrumentStateEvent state,
        out BarTransition transition);
}
```

聚合器不关心：

- CTP。
- LEAN。
- 券商。
- Native 结构。
- 原始订单接口。

CTP 使用累计成交量计算 `VolumeDelta`，股票或加密货币可能直接提供单笔成交量。Adapter 必须将来源语义转换为统一字段：

```text
TradeQuantity
TradeSequence
CanBeDuplicated
CumulativeVolume
```

Core 根据 `QuantityMode` 决定：

- Incremental：直接累加。
- Cumulative：计算当前与前一个累计量之差。
- Snapshot：由序号和快照规则计算。

### 29.10 存储中立化

存储接口也不引用具体交易系统：

```csharp
public interface IMarketDataStore
{
    ValueTask WriteRawAsync(
        ReadOnlyMemory<MarketEventEnvelope> events,
        CancellationToken cancellationToken);

    ValueTask UpsertBarsAsync(
        ReadOnlyMemory<MarketBar> bars,
        CancellationToken cancellationToken);

    IAsyncEnumerable<MarketBar> ReadBarsAsync(
        InstrumentKey instrument,
        BarResolution resolution,
        DateTimeOffset start,
        DateTimeOffset end,
        CancellationToken cancellationToken);
}
```

DuckDB、Parquet、PostgreSQL、ClickHouse 和对象存储都作为不同实现。

统一表至少区分：

```text
instrument
market_event
quote
trade
bars_1m
bars_derived
market_session
instrument_mapping
data_gap
data_revision
```

Parquet 应以稳定公共 Schema 写入，不在字段名中嵌入 LEAN/Ctp 私有概念。

### 29.11 输入输出契约

市场数据平台可以提供三类公开访问方式：

1. 同进程 SDK：值类型订阅接口。
2. gRPC/WebSocket：Tick、Quote、Bar 流。
3. 文件/数据库：Replay、研究和离线消费。

公共 DTO 示例：

```text
Instrument
Trade
Quote
Depth
Bar
MarketStatus
DataGap
```

序列化协议可选：

- Protobuf：高性能 RPC。
- FlatBuffers：零拷贝读取。
- Arrow/Parquet：列式分析。
- CSV/JSON：调试和兼容。

不要让 LEAN Reader 成为平台唯一输出。它只是 `MarketData.Export.Lean`。

### 29.12 LEAN 集成位置

LEAN 只增加两个适配点：

1. `IDataQueueHandler` 从 MarketData Stream 接收实时数据。
2. `IDataProvider` / History Provider 从中立存储读取历史数据。

```text
MarketData Core
    ├── MarketData.Stream.LeanAdapter
    └── MarketData.Export.Lean
```

映射内容：

```text
InstrumentKey -> LEAN Symbol
TradeEvent -> Tick/TradeBar
QuoteEvent -> QuoteBar
MarketBar -> Lean TradeBar
Session -> SubscriptionDataConfig
```

LEAN CTP 符号、连续合约、Market 常量和 SymbolProperties 只存在于 Export/Adapter 项目。

### 29.13 多来源统一规则

未来可能同时存在：

- CTP 期货行情。
- 股票 Level-1/Level-2。
- 外汇行情。
- 加密交易所行情。
- 延迟数据补偿源。

统一规则：

```text
instrument
event source
event sequence
exchange time
receive time
source priority
quality state
```

切换主数据源时必须生成明确事件，禁止静默混合不同来源的 Tick。

对于同一时间段的多个来源：

- 选择一个权威主源。
- 或定义确定性的合并规则。
- 保留 `source` 字段。
- 不将两边成交量简单相加。

### 29.14 Schema 版本

公共数据格式必须版本化：

```text
schema_version
writer_version
source_adapter_version
quality_revision
```

Schema 升级规则：

- 兼容字段可追加。
- 字段语义变化必须升大版本。
- Reader 不允许猜测旧数据含义。
- 迁移工具显式转换。
- Rebuild 后提升 `revision`。

### 29.15 项目依赖检查

以下引用方向允许：

```text
MarketData.Core -> MarketData.Abstractions
MarketData.Adapter.Ctp -> FtdcNet.CTP + Core
MarketData.Export.Lean -> Core + LEAN Contracts
MarketData.Worker -> Adapter + Core + Storage
```

以下依赖禁止：

```text
MarketData.Core -> FtdcNet.CTP
MarketData.Core -> QuantConnect
MarketData.Storage -> QuantConnect
MarketData.Aggregation -> FtdcNet.CTP
MarketData.Adapter.Ctp -> MarketData.Export.Lean
```

可通过架构测试或项目引用检查防止未来反向依赖。

### 29.16 兼容性验收

中立平台必须通过：

1. CTP 期货 Tick 生成统一 Trade/Quote。
2. 股票成交和盘口生成同样事件。
3. 两类数据共享同一 1 分钟 Aggregator。
4. 不改变 Core 即可增加新 Adapter。
5. 不改变 Storage Schema 即可增加新证券类型。
6. LEAN Adapter 可消费 Stream。
7. 非 LEAN 消费者可直接读取 Parquet 和 API。
8. Core 项目不包含 CTP 或 LEAN PackageReference。
9. Ftdc 字段名不出现在公共 Bar Schema。
10. LEAN Symbol 字段不出现在公共 Tick Schema。

### 29.17 最终边界

推荐最终关系：

```mermaid
flowchart LR
    CTP[CTP Adapter] --> Core[Neutral Market Data Core]
    Stock[Stock Adapter] --> Core
    Crypto[Crypto Adapter] --> Core

    Core --> Store[(DuckDB / Parquet / Journal)]
    Core --> Stream[Unified Market Stream]

    Stream --> Lean[LEAN Stream Adapter]
    Stream --> Risk[Risk System]
    Stream --> Monitor[Monitoring]
    Store --> Research[Research / Backtest / Replay]
    Store --> LeanData[LEAN Data Export]
```

CTP 只是 Core 的一个输入 Adapter。LEAN 只是 Core 的一个消费者和一个可选导出目标。Tick、K 线、交易日、数据质量和存储格式保持中立，才能让系统长期兼容股票、期货及其他资产类型。
