# 热更新 transport 与旧基础 mod 的信标兼容回归

运行：`dotnet run --project tools/ArcadeTransportCompatibilityVerification/Verify.csproj -c Release`

此工程不引用或构建 mod/Logic 项目，不写发布目录。LegacyHost 子工程把现有协议编译成独立程序集，刻意排除 ArcadeBeacon；验证工程启用 LOGIC_NETWORK_TRANSPORT，使用与 Logic 相同的客户端源码和信标文件。因此 ArcadeClient 无法依靠基础宿主中的新信标类型，若条件命名空间或链接丢失，编译/类型检查即失败。

覆盖 11 项：宿主不含信标；信标随 transport 定义；快照属性绑定本地信标；重复 ARCADE_EVENT 可解析；Int64 owner 保真；facade 原始 JSON 事件保留；旧服务器无信标、清空信标、无效信标可处理；无效后正常事件仍可解析；JsonValue 仍为共享宿主类型。

2026-12-10 结果：11/11 通过；net6.0 SDK EOL 提示与本改动无关。
标准协议分支：`dotnet run --project tools/ArcadeProtocolVerification/ArcadeProtocolVerification.csproj -c Release`，10/10 通过。

生产 facade 仍只传 JSON 字符串，未在 IBusinessNetworkBackend 添加 transport 类型。Logic 编译分支使用 Logic.Network.Transport.ArcadeBeacon；普通协议和基础 mod 编译分支继续使用 Chat.Protocol.ArcadeBeacon，命名空间不同，不形成同名冲突。此验证不等同于游戏实机已热加载；由主代理统一构建 Logic 并在原游戏进程验证聊天连接稳定。
