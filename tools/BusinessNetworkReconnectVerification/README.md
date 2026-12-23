# BusinessNetworkRuntime reconnect verification

独立 `net6.0` 控制台 harness，编译链接真实 `Logic/Network/BusinessNetworkRuntime.cs` 和 `mod/Network/IBusinessNetworkBackend.cs`，其余游戏/网络依赖由本目录的可控 stub 提供。没有 `ProjectReference`，没有包依赖，不构建 mod/Logic 项目，不访问公网，不执行部署或复制游戏 DLL；所有构建产物留在本目录 `out/`。

从仓库根目录运行（需要 .NET 6 runtime 与可构建 net6.0 的 SDK）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File ./tools/BusinessNetworkReconnectVerification/run.ps1
```

已构建后，只运行测试：

```powershell
dotnet ./tools/BusinessNetworkReconnectVerification/out/bin/Release/net6.0/Verify.dll
```

失败时进程返回非零；每个场景独立打印 PASS/FAIL，最终汇总全部失败原因。脚本只构建此目录的 `Verify.csproj`。

## 验证方式

- 使用真实 `Task.Run`、异步等待与 `CancellationToken`；stub 通过 `TaskCompletionSource` 控制握手的成功、失败、等待及故意忽略取消后的晚到成功。
- 所有 `Tick()` 都由启动测试的同一主线程同步调用并断言线程身份；连接握手断言在工作线程执行。
- 仅将私有 `_reconnectAt` 反射设置为过去来加速两秒等待；读取 `_connectTask` 等待真实任务完成，读取 `_reconnectRemaining` 检查预算。没有直接调用私有连接方法，也不手动修改预算或连接状态。
- 每次验证停止重试时连续执行 20 次到期 Tick，并等待真实连接任务完成，避免因后台任务尚未调度而漏报意外重试。
- 每个任务等待最多三秒，防止失败场景挂死测试。

## 覆盖场景

1. 启动握手失败仅一次；即使 transport 同时触发 `Disconnected`，也不发送 `ConnectionClosed`、不授予重连预算，后续 Tick 不重试。
2. 已连接后断线恰好五次自动尝试，连续失败后停止，并逐次检查剩余预算。
3. 重连成功清空预算并停止重试；再次断线重新得到完整五次预算。
4. `Disconnect` 与 `Dispose` 分别取消等待中的计划、在途握手及等待共享 `ChannelGate` 的尝试；取消 gate waiter 不破坏 semaphore 计数。
5. `Disconnect` 与 `Dispose` 后，故意不服从取消的旧握手晚到成功、旧连接继续通知断线，也不能恢复当前连接或安排重连。
6. 同地址手动 Connect 替换等待计划，失败后不继续自动重试。
7. 不同地址手动 Connect 取消在途旧连接并使用新的地址、端口、昵称。
8. 同地址手动 Connect 接管在途尝试时复用连接，清空自动预算；该尝试失败后不再自动重试。（此语义由主代理确认。）
9. 旧代次连接在替换前排队的断线/通知，以及替换后晚到的断线/通知均被丢弃，不影响新连接。

## 已验证结果

2026-12-12：完整脚本通过，随后仅执行 DLL 连续复测十次，全部结果相同：

```text
RECONNECT VERIFICATION: 15 passed, 0 failed, 533 assertions
```

SDK 输出 net6.0 生命周期提示以及两个 stub 未使用事件的编译警告；编译零错误。

本 harness 验证重连编排、取消、代次隔离和 Tick 调度；不验证真实 TCP、服务器或游戏 UI 行为。审查发现的同地址在途手动接管未清空自动预算问题已反馈主代理，当前测试覆盖修正后的行为；测试作者未修改生产源文件。
