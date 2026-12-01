# 聊天表情标识协议

协议使用既有 TCP UTF-8 单行命令及 JSON id/OK/ERR 配对。频道只传表情标识，不上传、下载、缓存或解码图片，也不访问热更新服务。资源由统一热更新服务器提供；接收端使用 hash/name 在资源层解析。服务器不检查标识是否对应已发布资源，合法未知 hash 也可以发送。

宿主兼容 ChatClient 与 Logic transport 复用 `Chat.Client/EmojiClient.cs`；EMOJIMSG 保持既有 RawNotification → BusinessNetworkRuntime → CompatibilityChatClient.Notify 分派。事件在接收/通知线程触发，UI 需调度主线程。保留 `EmojiMessage` 的 Channel/From/Hash/Name 属性供现有 native 显示。

## 客户端 API

```csharp
Task SendEmojiAsync(string channel, string hash, string name, CancellationToken token = default);
event Action<EmojiMessage> EmojiReceived;
// EmojiMessage: string Channel, From, Hash, Name
```

`UploadEmojiAsync`、`DownloadEmojiAsync` 已删除。SendEmojiAsync 本地预检 hash/name，并只发 action/channel/hash/name 字段（请求层添加 id）；服务端独立校验，不能依赖客户端检查。共享 `Chat.Protocol.EmojiValidation` 保持不变，供资源层图片校验使用，频道协议不调用它。

## 请求和通知

```text
EMOJI {"id":1,"action":"send","channel":"general","hash":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","name":"微笑"}
EMOJIMSG {"channel":"general","from":"发送者昵称","hash":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","name":"微笑"}
OK {"id":1,"hash":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}
```

通知广播给频道所有成员，包括发送者。from 来自服务器连接身份；channel 使用服务器频道名称，hash/name 使用本次请求值。同 hash 可以使用不同 name，服务器没有历史资源记录或图片缓存。

请求必须已 HELLO 且当前属于目标频道。仅接受 `send` 动作和 `id/action/channel/hash/name` 字段；`upload`、`get` 及其他动作均返回 `bad_emoji`。任何额外字段（包括 `data`、`bytes`、`url`、`from`）即使为空也拒绝。频道协议没有资源地址、二进制或 base64 传输路径。

## 固定限制与错误

- hash 必须是字符串，精确64位小写 SHA256 十六进制，字符范围 `0-9a-f`。
- name 必须是字符串、非空白、1..64 UTF-16 字符且没有控制字符；不自动裁剪或规范化。
- 每频道固定60秒窗口最多240次成功发送，所有成员共享预算。无效成员/动作/字段/hash/name 请求在预算前拒绝；超出预算返回 `rate_limited`，不广播。限流仅保存计数和窗口时间，弱引用状态随频道生命周期回收，不保留图片或资源元数据。
- 通知仍受配置的单行长度上限约束，超出返回 `emoji_too_large`。没有分块或图片传输配额。

错误包括 `bad_emoji`、`bad_hash`、`not_registered`、`not_in_channel`、`bad_channel`、`rate_limited`、`emoji_too_large`。不再有图片相关 `hash_mismatch`、`emoji_missing`、`emoji_quota` 分支。

## TCP 冒烟测试与聊天回归

```powershell
dotnet run --project 服务器/Chat.Server -- --host 127.0.0.1 --port 18974 --heartbeat 1 --timeout 3
dotnet run --project 服务器/Chat.Demo -- --smoke-emoji --host 127.0.0.1 --port 18974
dotnet run --project 服务器/Chat.Demo -- --smoke --host 127.0.0.1 --port 18974
```

`--smoke-emoji` 使用真实 TCP 连接，覆盖双客户端双向广播、本人收到、通知四字段、非成员和退出成员限制、客户端预检和绕过预检的服务端坏 hash/name 校验、未知合法标识、名称长度边界、拒绝上传/下载动作及图片/额外字段、精确240次频道共享限流以及被拒请求不广播。`--smoke` 保留现有聊天回归。
