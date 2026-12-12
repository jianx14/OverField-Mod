# Arcade 频道游戏协议

当前服务端版本：`1.4.3`（`1.4.3-arcade-avatars`），支持同频道多个独立房间、信标和成员头像。已同步交付目录并重启本机 9000 端口；离线房间回归 66/66、信标协议回归 10/10 通过。1.0.31 模块在单 Unity 客户端加一个合成 TCP 访客下完成成员面板与头像检查 25/25；合成访客使用已知有效头像编号，验证元数据转发及成员行加载。此前真实 TCP 四连接双房间烟测 27/27，单 Unity 客户端加两个合成 TCP 房主的原生选房、开局、结算恢复及面板检查 9/9 通过；尚未完成双 Unity 客户端验证。

注意：`-p:SyncServerOutput=false` 仅验证构建，不更新 `server/`。正常构建遇到 DLL 被运行进程占用时，新包保存在 `server/latest/`，必须停服同步并重新启动才会生效。以启动日志中的构建号和 DLL SHA256 核对实际部署，不能仅看源码已更新。

真实 TCP 信标测试：`python tools/arcade_beacon_tcp_smoke.py --host 127.0.0.1 --port 9000 --report artifacts/beacon-tcp-after.json`（从仓库根目录运行）。测试使用随机隔离频道，不向现有游戏频道发命令。

现有 Chat.Protocol 是共享源码（并没有独立 Chat.Shared 项目），由 Chat.Server、Chat.Client 直接编译。Arcade 继续使用现有 TCP UTF-8 一行一消息、JSON 和请求 id/OK/ERR 配对，不通过 GAME_SEND，也不接受客户端上报其他玩家结果。原有聊天、GAME、SCREEN 不需要改变调用方式。

## 请求和事件

先 HELLO，再 JOIN 聊天频道。频道名大小写不敏感，同一频道允许多个独立 matchId 房间；一个连接一次只参加一个房间。频道成员可查看房间目录、查询指定房间并接收频道内事件；查看不等于参赛。

```text
ARCADE {"id":1,"channel":"general","action":"create"}
ARCADE {"id":2,"channel":"general","action":"join","matchId":"选中的局ID"}
ARCADE {"id":3,"channel":"general","action":"start","matchId":"服务器生成的局ID"}
ARCADE {"id":4,"channel":"general","action":"fall","matchId":"服务器生成的局ID"}
ARCADE {"id":5,"channel":"general","action":"snapshot"}
ARCADE {"id":6,"channel":"general","action":"leave","matchId":"服务器生成的局ID"}
```

成功返回 `OK {"id":1,"arcade":{...},"rooms":[...],"serverNowMs":...}`；失败返回现有 `ERR {"id":1,"code":"...","msg":"..."}`。create 外的修改动作均必须携带 matchId；snapshot 不带 matchId 时只返回自己的房间或 idle，带 matchId 时查询目标房间，不改变成员关系。

频道广播 `ARCADE_EVENT {"type":"create|join|leave|start|fall|finished|released","arcade":{...}}`，包括请求人自己。每次事件包含变更房间的完整快照，以及频道 rooms[] 目录和 serverNowMs；其他房间的广播不能覆盖自己已加入房间的比赛状态。断线/离开导致的结算也发送 finished。正常十秒颁奖结束发送 released；大厅最后一人离开发送 leave/idle 并立即释放。

快照字段：

| 字段 | 类型与含义 |
| --- | --- |
| exists | bool；没有局为 false |
| channel | 聊天频道 |
| matchId | 每局不同的随机字符串；join/start/fall/leave/beacon 必须显式指定 |
| phase | lobby / running（包含倒计时） / podium / idle |
| hostId | 创建人的服务器 SessionId，大厅房主离开时顺序移交 |
| hostName | 当前房主昵称，用于房间目录和信标题名 |
| beacon | null，或场景、ownerId、placed、坐标与朝向；创建后未发布时允许为 null |
| seed | 服务器 start 时生成的正整数 |
| startAtMs | UTC Unix 毫秒；服务器接到 start 时加 3000 |
| serverNowMs | 服务器生成快照的 UTC Unix 毫秒 |
| podiumUntilMs | 结果展示截止 UTC Unix 毫秒 |
| version | 本局状态变更的单调版本，重试 fall 不递增 |
| boardWidth/blockCount | 9 / 81 |
| stepMs/warningMs | 500 / 1000 |
| players | 按参赛入场顺序排列的玩家数组 |
| ranking | 已产生名次的玩家，rank 升序（podium 时完整） |

玩家字段 `id,nick,headId,alive,rank,danceIndex,reason`，players 与 ranking 均包含 headId。create/join 可发送可选 `headId`，要求 JSON 整数且范围为 0..2147483647；省略时为 0，null、字符串、小数、负数和越界值返回 `bad_arcade_head`，不修改房间。头像随连接身份保存，重复 join 不覆盖已加入成员的头像或递增版本；客户端用原版头像资源表解析，未知编号可显示空头像。头像编号为展示元数据，服务端不验证客户端实际装备。id 为连接身份，重连不会复用；rank 为 0 表示未排名；落下时名次是淘汰前存活人数，最后存活者 rank=1。前三的 danceIndex 在结算瞬间由服务器独立随机取 0..3 并固化到所有后续快照，客户端不能指定。其他人的 danceIndex 是占位 0。reason 是 fall / left / channel_left / disconnected / timeout，赢家为空。

空闲快照包含 exists=false、channel、phase=idle、serverNowMs 和 beacon=null；信封仍带 rooms[] 目录。目录每项包含房间身份、阶段、房主、人数和信标；客户端应按 matchId 隔离实例。定时 released 额外附旧 matchId 和 version，避免客户端错误清除新一局状态。客户端应按 matchId 隔离局，并忽略同局较旧版本。

## 状态与权限

- create 自动让房主参赛；大厅 join 参加，最多 16 人，重复 join 不重复加入。
- start 只限房主，至少两人。所有参赛名单随 start 冻结。未参赛连接不能加入 running/podium 房间，可使用带 matchId 的 snapshot 查看状态；其他房间成员必须先 leave 才能切换参赛房间。
- fall 只接受本人连接上报；playerId/targetId 显式拒绝。只在 startAtMs 后有效。重复已淘汰者报告不改变结果。
- 大厅 leave 移除成员，房主转移给最早剩余成员；空大厅释放。running leave、离开聊天频道、断线均淘汰本人（即使仍在倒计时）。房主开赛后断线不会关闭其他人的比赛。
- 只剩一人即进入 podium；结果十秒展示，仅该房间等待释放，同频道其他连接仍可创建独立房间。服务器每 250ms 检查并释放，不依赖观众发命令。
- 最后方块消失后再五秒（开赛后 46000ms）强制结算，仍存活的人按参赛入场顺序决定前后；这只是防止无 fall 消息导致频道永久占用的兜底。本地物理结果以本人 fall 报告为准，没有反作弊声明。

常见错误码：not_handshaken、bad_channel、not_in_channel、bad_arcade_action、match_id_required、already_in_arcade、arcade_full、arcade_need_players、not_arcade_host、arcade_not_lobby、arcade_not_running、arcade_not_started、not_arcade_player、stale_arcade、bad_arcade_target、arcade_too_large。小 max-line 下会把整个频道目录计入预算，在创建、加入和更新信标前检查并回滚超限修改，预留完整结束排名的空间，避免已接受的比赛最终无法发送。

## 原版信标桥接

`ARCADE {"id":7,"channel":"general","action":"beacon","matchId":"当前局ID","beacon":{"scene":"Home_Day_001_Modify","ownerId":123,"placed":true,"x":26.5,"y":-5.7,"z":35.2,"yaw":90}}`

仅当前连接房主可在 lobby 发布，所有字段必填。坐标支持有限小数，ownerId 为正 Int64。搬起设 placed=false，放下发布目标位置。成功回复完整快照，并广播 type=beacon 的 ARCADE_EVENT；晚加入从 snapshot 获得同一 beacon。开始、房主迁移、空房间及结算清除信标。非法数据返回 bad_arcade_beacon，不修改原状态；旧运行服务端可能返回 bad_arcade_action，需更新服务端。

客户端仅借用原版外观、搬运和交互控件，以 netReq=false 阻止原版组队网络操作；访客按钮发送带 matchId 的 Mod join。双方须在同一 Mod 频道及匹配场景。离线回归：`dotnet run --project ../tools/ArcadeProtocolVerification -c Release`（10 项）。

## 确定性方块

共享 `Chat.Protocol.ArcadeProtocol` 和 `ArcadeRules` 由服务端和客户端编译。九行九列，index=z*9+x；相对场地中心位置：X=(x-4)*3，Z=(z-4)*3，Y=地面高度+40。每块边长3。

seed 转 uint（0 使用 0x6D2B79F5）。初始化 0..80 数组，i 从80降至1，每步 xorshift32：state ^= state<<13；state ^= state>>17；state ^= state<<5；j=state%(i+1)，交换 i,j。所有运算采用32位无符号截断。结果第 step 个 index 即 `ArcadeRules.BlockAtStep(seed,step)`。

elapsed=估计服务器当前时间-startAtMs。第 step 块在 elapsed=step*500ms 开始红色预警，在 elapsed=step*500+1000ms 隐藏并关闭碰撞。elapsed<0 时所有方块正常。`ArcadeRules.GetBlockState(seed,index,elapsed)` 返回0正常、1预警、2消失。服务端不模拟运动和碰撞。建议用 snapshot 的 serverNowMs 结合请求中点估计时差，并用客户端单调时间推进，避免本机 UTC 跳变。

## 客户端与验证

`ChatClient.ArcadeAsync(string channel, string action, string? matchId = null, CancellationToken cancellationToken = default)` 返回 `ArcadeSnapshot`。`ArcadeChanged` 为 `Action<ArcadeSnapshot>`，后台接收线程触发，Type 是事件类型；Unity 必须先入主线程队列。公共模型属性对应线上字段 PascalCase。兼容代理也可用现有 RequestJsonAsync/RawNotification 直接按上述协议处理。

```powershell
dotnet build Chat.Server/Chat.Server.csproj -p:SyncServerOutput=false
dotnet build Chat.Demo/Chat.Demo.csproj -p:ChatTfms=net9.0
# 终端1，临时本机验证，不部署
Chat.Server/bin/Debug/net9.0/Chat.Server.exe --host 127.0.0.1 --port 19341
# 终端2；约65秒，含真实等待强制结算与颁奖释放
Chat.Demo/bin/Debug/net9.0/Chat.Demo.exe --port 19341 --smoke-arcade
```

测试沿用 Chat.Demo Checker/AsyncInbox 结构；覆盖大厅创建、频道权限、广播、房主权限、16人容量、晚加入观战、旧局拒绝、服务器seed与倒计时、完整消失排列与边界、重复fall、断线淘汰、完整排名、舞蹈索引、颁奖释放、大厅房主迁移、空大厅释放、最终期限强制结算。tools/smoke-test.ps1 默认场景也包含 --smoke-arcade。
