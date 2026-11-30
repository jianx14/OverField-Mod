# Logic 1.0.8：业务网络热更新

频道 TCP、真实 ChatClient、接收循环、频道跟随和成员同步现在由 Logic/Network/BusinessNetworkRuntime.cs 持有；AI HttpClient、配置读取和对话请求由 Logic/Network/AI/DeepSeekRuntime.cs 持有。宿主 mod.dll 的真实网络实现仅保留 ModLoader/LogicUpdater.cs 中的更新下载连接。宿主仍保留 UI、网络玩家呈现、稳定接口、连接意图和兼容协议数据类型。

## 升级

首次迁移必须退出游戏、备份并替换客户端 Mods/mod.dll；同时将 Logic 更新至 1.0.8。旧宿主不支持此 Logic。以后连接实现、收发、重试或协议变化可以更新 Logic 和有关业务模块；若稳定宿主契约本身改变，仍需升级宿主。

交付包 client/Mods/mod.dll 用于客户端；update-server/Mods 是包含所有清单条目 DLL 的更新源快照（含 version.json），用于原有 TCP 热更新文件服务。保持已有目录及服务配置，先完成客户端宿主升级，再发布更新源并启动客户端。更新器仍通过原通道下载并在主线程提交更新。本次没有自动部署至游戏或公网服务。

如需保留更新服务器上的其他模块版本，请只替换 Logic.dll，并把配套 version.json 中 id=logic_main 的完整条目合入原清单；不要用不完整清单覆盖其他模块。包内其他模块是当前工作区构建快照，除 Logic 外版本号未提升，已有相同版本缓存不保证自动重下；本次迁移不要求重新下载这些消费者模块。

离线使用时，需按现有缓存方式把 Logic.dll 放到 Mods/cache/logic_main.dll，并把 logic_main 的 1.0.8 版本、SHA256 和 enabled 信息合入 Mods/cache/manifest.json；保留其他条目。仅把 Logic.dll 放在 Mods 根目录并不会按热更新模块方式加载。不要将 Logic.dll 作为 MelonLoader 插件直接加载。

## 生命周期

- 宿主 NetChater 保留服务器地址、昵称和用户是否希望连接。Logic 卸载时解绑确切后端实例、取消请求、关闭 TCP、清空事件和主线程队列；新 Logic 仅在原先希望连接时恢复连接。
- 用户主动断开后不会因重载而自动连回。未加载 Logic 或未连接时 Client/Connection 为 null。
- 每个兼容客户端绑定提供者代次和连接 epoch。旧客户端不会借用新连接，旧响应被拒绝，卸载会取消等待。已经发送到服务器的操作可能已生效，取消不能回滚服务器副作用。
- 所有模块继续共用宿主 ChannelGate；不要再给房间请求套第二层同一把锁。
- AI 已开始的请求在卸载时取消且不会重放；尚未有提供者时调用可以取消等待。历史以宿主纯数据快照跨代保存；回调在 Logic Tick 主线程分发，旧代回调丢弃。
- 重载会短暂断开频道。服务端房间成员和屏幕控制权可能按掉线规则变化，不保证维持原 TCP 会话或房主身份。

## 新模块接口

旧屏幕、绘画、象棋、家园模块继续借用 NetChater.Client 及宿主 Chat.Client 类型。旧 typed DTO/方法是固定兼容层，不自动理解未来新字段。

新功能建议依赖 mod.Network.IBusinessConnection：

```csharp
var connection = mod.st.NetChater.Instance.Connection;
if (connection?.IsConnected == true)
{
    string responseJson = await connection.RequestJsonAsync(
        "YOUR_COMMAND", "{\"action\":\"your_action\"}", cancellationToken);
}
```

JSON 参数是对象；传输层添加请求 ID，字段不可覆盖请求 ID。业务模块自行实现强类型适配、schema 校验和版本兼容。JsonNotification 提供命令和原始 JSON；Disconnected 表示该连接引用已失效。模块仍应在连接引用变化时解绑旧引用并绑定新引用。

不要 new ChatClient().ConnectAsync；兼容类不再拥有连接，该调用明确失败。连接通过 NetChater.ConnectAsync。兼容 RequestTimeout 控制等待超时；ConnectTimeout 仅保留旧签名，建连超时策略属于 Logic。

## 验证命令

```powershell
dotnet build Logic/Logic.csproj -c Release
powershell -ExecutionPolicy Bypass -File tools/BusinessNetworkVerification/run.ps1
dotnet run --project tools/BusinessAiVerification/Verify.csproj
powershell -ExecutionPolicy Bypass -File tools/DrawGuessIntegrationVerification/run.ps1
dotnet run --project tools/HotUpdateVerification/HotUpdateVerification.csproj -c Release
```

最终验证结果：门面与 collectible ALC 19 项、真实 TCP 回归 69 项、AI 回环 12 项、热更新器 14 项，共 114 项通过。宿主、Logic 及 B 站/绘画/象棋/家园消费者模块 Release 构建均成功；最后一次增量构建 0 警告、0 错误，完整构建仍存在可空性等警告。

覆盖稳定接口、旧代隔离、主动断开、取消、保留旧代理时 collectible ALC/provider 回收、真实 TCP 房间和屏幕请求、HTTP 回环及 AI 历史恢复、更新器失败回退。实际游戏画面、真实 B 站媒体播放、Unity 场景切换仍需进游戏验收；自动测试不等同于游戏实测。B 站媒体仍由各客户端直接获取，不经过 mod 服务器。
