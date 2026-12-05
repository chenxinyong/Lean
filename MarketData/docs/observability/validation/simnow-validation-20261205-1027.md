# SimNow 验证报告（2026-12-05）

- 时间：2026-12-05 10:27-10:28（周六，非交易时段）
- 合约：`rb2701`
- 行情前置：`tcp://182.254.243.31:30011`
- 交易前置：`tcp://182.254.243.31:30001`
- 结果：**FAIL（环境服务窗口外，未完成登录）**

## 现象

1. 行情前置 `30011` 在 TCP 层可连接，但 CTP 回调报：
   `CTP 行情前置已断开：原因=4097`，随后原生
   `OnSessionDisconnected` 持续输出。
2. 交易前置 `30001` 在 TCP 层可连接，但 60 秒内没有收到
   `OnFrontConnected`；Worker 在 10:28:16 抛出
   `TaskCanceledException`，Host 停止。
3. `/health` 在整个过程中返回 503，`health.json` 为空。

## 根因

SimNow 2025-06-19 调整后，`30001/30011` 属于**第一套仿真环境**，只在
日盘/夜盘交易时段开放。2026-12-05 是周六，第一套环境关闭，因此：

- MD 前置主动断开，客户端收到 `4097`（0x1001，网络读失败）；
- TD 前置没有完成 CTP 协议握手，客户端等到 60 秒超时。

7×24 开发环境是 `40001/40011`，服务窗口为：

- 交易日 16:00-次日 09:00；
- 非交易日 16:00-次日 12:00。

2026-12-05 10:27 处于周五交易日窗口结束（周六 09:00）与周六非交易日
窗口开始（周六 16:00）之间，7×24 环境同样不在服务窗口内。因此本次失败
不能用 7×24 地址在当下复测。

## 已做的诊断改进

- `CtpFrontEnvironment`：启动日志标注前置所属环境和服务时段。
- TD 会话处理 `OnFrontDisconnected`：立即带原因失败，不再静默等到超时。
- TD 登录超时改为明确的 `TimeoutException`，新增 EventId `3207`：
  `TD 登录/合约发现失败：前置 ...`。
- Worker 致命失败后进程退出码为 `1`，便于 Windows SCM/容器恢复。
- 新增 `tools/validate/simnow-validate.ps1`：自动启动 Worker、轮询
  `/health`、`/metrics`、生成报告；凭据只从环境变量读取。

## 诊断代码复测（本地不可达前置）

用 `tcp://127.0.0.1:1` 模拟不可达前置，运行 75 秒：

- 60 秒后日志出现 `event=3207`，消息包含：
  `TD 登录超时（60 秒）：前置 tcp://127.0.0.1:1 未响应。请检查前置地址与服务时段……`
- 随后 `event=3905`，Worker 优雅停止，进程退出码为 `1`。
- 验证脚本报告 `Worker 退出：1`、`结果：FAIL`，证明超时诊断和退出码生效。

## 下次验证

1. 2026-12-05 16:00 之后，使用 7×24 环境：
   - `SIMNOW_MD_FRONT=tcp://182.254.243.31:40011`
   - `SIMNOW_TD_FRONT=tcp://182.254.243.31:40001`
2. 或在下一个交易时段，使用第一套环境：
   - `SIMNOW_MD_FRONT=tcp://182.254.243.31:30011`
   - `SIMNOW_TD_FRONT=tcp://182.254.243.31:30001`
3. 运行：

```powershell
.\MarketData\tools\validate\simnow-validate.ps1 `
  -Contract rb2701 `
  -DurationSeconds 120
```

验收标准：`/health` 返回 200，`marketdata_ticks_received_total` 增长，
`/api/stream` 出现 `Trade`/`Quote`，`raw_dropped` 与 `bars_dropped` 不增长。

## 参考

- SimNow 官网：<https://www.simnow.com.cn/product.action>
- openctp 模拟环境监控：<http://www.openctp.cn/simenv.html>
- 4097 说明：0x1001，`OnFrontDisconnected` 网络读失败；非交易时段使用
  第一套前置是常见原因。
