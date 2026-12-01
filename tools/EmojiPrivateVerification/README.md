# 自定义表情点对点私聊服务端

实现仅涉及服务器 `ChatHub.cs`、`ChatTcpServer.cs` 与 `EmojiPrivateRelay.cs`；不需要公共频道，不向公共频道降级，不修改 EmojiModule。

## 协议

请求仅允许 `id`（可选的 int64 请求关联值）、`to`、`hash`：

```text
EMOJIPRIVATE {"id":1,"to":"Bob","hash":"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"}
```

发送者必须已完成 HELLO 注册。`to` 必须是完整合法昵称（1..32 UTF-16 字符，无空白/控制字符，也不接受首尾空白）；通过既有 ChatHub 昵称表按 `OrdinalIgnoreCase` 精确查找，不是模糊匹配。目标也必须是在线注册连接。双方可以在不同公共频道，或未加入任何频道。

仅目标连接接收：

```text
EMOJIPRIVATEMSG {"from":"Alice","to":"Bob","hash":"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"}
```

`from` 来自认证发送连接的 `session.Nick`；`to` 使用目标连接注册昵称的实际拼写。通知严格只含这三个字段，不广播、不通知发送者。成功向目标有界发送队列入队后，发送者收到 `OK {"id":1,"hash":"..."}`，供客户端 ACK 成功后本地回显。ACK 表示发送队列接受，并非目标客户端已处理的送达回执。实际发送 API 是现有 `ClientSession.Send(string)`，其 bool 结果就是队列是否接收；失败返回 `target_offline`，绝不改走公开 MSG/EMOJI。

## 校验与预算

- 未注册：`not_registered`。
- 额外字段（包括伪造 `from`、`channel`、`name`、`action`）或非 int64 的 `id`：`bad_emoji`。
- 非法/缺失目标：`bad_target`；离线或目标发送队列拒绝：`target_offline`。
- hash 必须为恰好 64 个小写十六进制字符，否则 `bad_hash`。
- 自发（不区分大小写）：`self_target`。
- 每个发送连接最多 240 次合法结构请求/分钟，含离线与自发请求，超出 `rate_limited`。计数在 `ConditionalWeakTable<ClientSession, RateWindow>` 中，绝不按用户输入昵称建表，因此不断更换离线目标既不能绕过限流，也不能创建无限昵称计数项。私聊预算独立于公共频道。
- 先序列化包含认证双方昵称的通知，再检查 `TransferBudget.LineBytes`；超出 `MaxLineBytes` 返回 `emoji_too_large`，在入目标队列之前拒绝。

## 构建与真实网络回归

在仓库根目录执行：

```powershell
dotnet build 服务器/Chat.Server/Chat.Server.csproj -c Release --nologo -v quiet -p:SyncServerOutput=false
dotnet run --project tools/EmojiPrivateVerification/EmojiPrivateVerification.csproj -c Release
```

`SyncServerOutput=false` 关闭现有构建脚本对 `server/` 交付目录的自动拷贝，只在项目的 `bin/Release/net9.0/` 生成构建产物，不替换运行中服务。主要产物为 `服务器/Chat.Server/bin/Release/net9.0/Chat.Server.dll`（并生成配套 exe、runtimeconfig/deps 文件）。不进行远程发布。

验证工程沿用仓库已有 ChannelRelayVerification 的共享源码方式，直接编入生产服务器/协议代码，并在 127.0.0.1 临时端口启动服务器。测试创建真实 TCP 发送者、目标、旁观者三个客户端，以 PING/PONG 发送队列屏障验证消息缺席，不依赖固定等待时间猜测无泄漏。测试结束取消服务并等待退出，不留下常驻服务。

已通过 44 项检查：未注册拒绝、跨公共频道及零频道直送、昵称大小写与精确匹配、认证 from/to、通知字段集合、无发送者回显/旁观者泄漏/公开降级、from 等额外字段拒绝、非法 hash/to、离线昵称和实际断开目标、自发拒绝、不同离线目标共享发送连接限流、其他连接独立预算、256 字节行预算与多字节双方昵称造成的转发超限。
