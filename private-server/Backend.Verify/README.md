# Backend.Verify

独立验证生产登录后端选择逻辑，不加载游戏、MelonLoader、Harmony 或网络实现。

从仓库根目录运行：

```powershell
dotnet run --project private-server/Backend.Verify/Backend.Verify.csproj -c Release
```

项目直接链接 `ClientRedirect/PrivateServerMod.cs` 和 `ClientRedirect/LoginBackendPolicy.cs`，提供计数型 Harmony、MelonLoader、TunnelClient、AutoLogin、教程及其它插件 stubs。无需 NuGet 包；Mono.Cecil 使用仓库已有的 `libs/Mono.Cecil.dll`。

为实测 SDK 反射是否执行，启动程序通过 Cecil 在**内存测试程序集**中，将生产初始化方法的两处 `AppDomain.GetAssemblies()` 调用替换为计数代理，然后在独立 AssemblyLoadContext 内执行该测试程序集。代理计数后调用原始 API，不改变扫描结果。没有改写生产源码或磁盘上的程序集。初始化内反射调用点数量变化时测试会失败，提示重新审核计数逻辑。Lolo 正向对照应测得 9 次扫描（HTTP 循环 8 次、NetworkSystem 1 次），证明探针生效。

覆盖 13 组断言：

- 策略公开 API：Lolo/OFSFLauncher 大小写不敏感，未知字符串抛 ArgumentException。
- OFSFLauncher 三种大小写：Enabled、TunnelEnabled、DisableGuides 及其它插件开关全部开启，甚至目标 URL/端口无效，也必须提前返回；patch、教程安装、其它插件安装、tunnel 构造/启动、登录安装、SDK 扫描、目标校验均为零。
- OFSFLauncher 更新和卸载回调：AutoLogin.Tick/Stop、tunnel Dispose 均为零。
- 外部模式日志必须包含 `OF_SF launcher owns login/dispatch/game gateway`。
- 未知值、空字符串、JSON null：初始化禁用，patch/tunnel/login/SDK 扫描均为零，执行原有失败清理。
- 缺失 LoginBackend、显式 Lolo 和混合大小写 Lolo 的禁用配置保留原行为。
- 旧配置禁用重定向时仍能独立安装所请求的教程抑制。
- Lolo 开启正向对照：9 次 SDK 扫描、5 个 patch、1 次登录安装。
- 无配置时生成的 LoginBackend 默认为 Lolo，且不安装插件。

测试仅临时使用本测试输出目录下的 `UserData/private-server.json`；如原文件已存在，会在 finally 中恢复其原始字节。不会使用游戏目录下的用户配置。

这是独立入口与策略验证；真实 Harmony hook 和游戏 SDK/native 运行仍需游戏内验证。
