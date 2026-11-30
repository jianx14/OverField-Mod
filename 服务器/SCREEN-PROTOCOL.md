# Screen 控制同步协议

服务器只存储和广播屏幕控制元数据，绝不请求、下载、代理或转发视频、音频、播放 URL、Cookie、凭据。视频解析和播放由客户端完成。Screen 独立于 BOARD/MSG，不能将其当作普通聊天消息。

## Chat.Client API

全部位于 `namespace Chat.Client`；由现有 `ChatClient` partial 提供。所有操作返回 `Task<ScreenSnapshot>`，最后可选参数均为 `CancellationToken token = default`。

```csharp
client.ScreenChanged += snapshot => { /* 接收线程：转游戏主线程再应用 */ };
await client.CreateScreenAsync(channel, new ScreenPlacement(x, y, z, yaw, width));
await client.SetScreenVideoAsync(channel, "BV1xx411c7mD", page: 1);
await client.PlayScreenAsync(channel);
await client.PauseScreenAsync(channel);
await client.SeekScreenAsync(channel, positionMs: 12345); // 视频可跳转
await client.SetScreenLiveAsync(channel, roomId: 123); // 切到直播并立即开播
await client.ResizeScreenAsync(channel, width: 6.25); // 仅房主，保留坐标、朝向、视频/直播与播放进度
await client.RemoveScreenAsync(channel);
ScreenSnapshot state = await client.RequestScreenSnapshotAsync(channel);
```

`ScreenPlacement(double x, double y, double z, double yaw, double width)` 有只读 `X/Y/Z/Yaw/Width`（double）。

`ScreenSnapshot` 有只读字段：`Channel`, `Exists`, `OwnerId`, `OwnerName`, `Version`, `ServerTimeMs`, `PositionMs`, `IsPlaying`, `Bvid`, `Page`, `LiveRoomId`（long，缺省 0）, `Placement`。不存在时 `Placement == null`，`Bvid == ""`，`OwnerId == ""`，`IsPlaying == false`，`LiveRoomId == 0`。旧服务器快照缺少 liveRoomId 时新版客户端读取为 0；新增字段向后兼容。OwnerId 与 `ChatClient.SessionId` 比较；这是服务器颁发的连接身份，不是账号认证。

## 线上格式

沿用 UTF-8 TCP 单行 JSON，请求命令 `SCREEN`，变化事件 `SCREENMSG`。每个请求带 `id`、`channel`、`action`；下表之外字段一律拒绝，包括 url、ownerId、version、媒体内容及 placement 内的扩展字段。

| action | 额外字段 | 含义 |
| --- | --- | --- |
| create | placement: {x,y,z,yaw,width} | 创建者成为屏幕控制房主；频道已有屏幕则拒绝 |
| resize | width: finite double (0.1..100 世界单位) | 仅改变 Placement.width；保留 XYZ/yaw、owner、视频/直播、播放状态和位置（允许自然时间推进），不 remove/create |
| remove | 无 | 删除屏幕，发布递增版本墓碑 |
| setVideo | bvid: string, page: integer | 选择视频，清空 LiveRoomId，位置归零并暂停 |
| setLive | roomId: integer (1..999999999999) | 选择直播房间，清空 Bvid、Page=1、位置=0，立即播放 |
| play | 无 | 视频继续播放；直播回到直播观看（位置始终 0） |
| pause | 无 | 视频冻结当前位置；直播共享停看（保留房间，位置 0） |
| seek | positionMs: integer | 更新位置，保留播放/暂停状态 |
| snapshot | 无 | 返回当前完整快照，不增加版本、不向别人广播 |

每次变化都先验证字段、权限和出站行长度，成功后原子提交，再向频道所有成员（含发送者）发布完整 `SCREENMSG`；发送者另收 `OK {id, screen: snapshot}`。错误沿用 `ERR {id, code, msg}`，失败不改变状态或版本。

```text
SCREEN {"id":12,"channel":"room","action":"setVideo","bvid":"BV1xx411c7mD","page":1}
SCREENMSG {"channel":"room","exists":true,"ownerId":"<sessionId>","ownerName":"host","version":2,"serverTimeMs":1700000000000,"positionMs":0,"isPlaying":false,"bvid":"BV1xx411c7mD","page":1,"liveRoomId":0,"placement":{"x":1.25,"y":0,"z":0,"yaw":45,"width":4}}
OK {"id":12,"screen":{...}}
```

## 权限、时间与资源限制

- 必须已 HELLO、已加入目标频道。只有创建屏幕的连接能 resize/remove/setVideo/setLive/play/pause/seek；其他频道成员仅能请求快照。一个频道最多一个屏幕，其他频道互不干扰。
- 房主离开频道或断线时删除屏幕并广播墓碑，不自动移交权限。频道仍有人时，重新创建继续递增版本；空频道被回收后新频道生命周期从零开始。客户端离开频道或断线后应清理版本缓存。
- `Version` 由服务器维护；快照请求不增加版本。客户端忽略低于已应用版本的快照；相同版本可用较新的 `ServerTimeMs` 刷新播放位置。事件与请求返回可能表示同一次变化。
- `ServerTimeMs` 为快照创建时的 UTC Unix 毫秒；`PositionMs` 为该时刻播放位置。服务器内部用单调时钟推进，避免系统时间调整改变播放位置。播放中客户端可按估计服务器时间推算当前位置，并通过快照修正；暂停时保持 PositionMs。
- XYZ 有限数值且绝对值 ≤100000，Yaw 有限且绝对值 ≤360，Width 为 0.1..100。BVID 严格为 `BV` 加 10 个 ASCII 字母数字；Page 整数 1..1000。位置整数毫秒 0..86400000，播放推进也上限 24 小时；play 必须已选视频或 LiveRoomId>0；直播拒绝 seek（`screen_live_seek`，明确提示直播不能跳转）。直播 PositionMs 始终为 0，客户端不得按时间推算。roomId 必须为 JSON 整数 1..999999999999，禁止字符串、URL、媒体及任何额外字段。
- 每连接独立限流：每秒最多 16 条、16384 字节控制请求（包括 snapshot），超限 `rate_limited`。不占用 GameRelay 的预算。频道状态附着频道对象，频道回收后不保留永久索引。沿用服务器入站行和有界发送队列限制；超出配置出站行长度的操作拒绝且不提交状态。

常见错误：`bad_channel`, `not_registered`, `not_in_channel`, `bad_screen`, `screen_exists`, `screen_missing`, `not_screen_owner`, `screen_no_video`, `screen_live_seek`, `rate_limited`, `screen_too_large`。

## 验证

```powershell
# 独立输出，不与宿主或模块构建共享 bin/obj
dotnet build 服务器/Chat.Demo/Chat.Demo.csproj -c Release --artifacts-path artifacts/ScreenSizeProtocol/build -m:1 -p:UseSharedCompilation=false
powershell -NoProfile -ExecutionPolicy Bypass -File 服务器/tools/publish-screen-server.ps1 -OutputDirectory artifacts/ScreenSizeProtocol/release -ArtifactsDirectory artifacts/ScreenSizeProtocol/build
# 确认端口空闲后，单独终端运行仅用于测试的实例：
dotnet artifacts/ScreenSizeProtocol/release/Chat.Server.dll --host 127.0.0.1 --port 19187 --heartbeat 1 --timeout 3
# 客户端验证：
dotnet artifacts/ScreenSizeProtocol/build/bin/Chat.Demo/release/Chat.Demo.dll --host 127.0.0.1 --port 19187 --smoke-screen
dotnet artifacts/ScreenSizeProtocol/build/bin/Chat.Demo/release/Chat.Demo.dll --host 127.0.0.1 --port 19187 --smoke
dotnet artifacts/ScreenSizeProtocol/build/bin/Chat.Demo/release/Chat.Demo.dll --host 127.0.0.1 --port 19187 --smoke-game
```

已执行结果（1.3.0-screen-size）：Screen 90/90，普通聊天 19/19，游戏协议 26/26，最终退出码均为 0。日志位于 `artifacts/ScreenSizeProtocol/{screen,chat,game}-smoke.log`。新增 resize 覆盖 owner 成功、频道广播、访客拒绝且版本不变、0.1/100 边界、暂停/播放中的 VOD 与直播状态保留、真正晚加入的宽度和完整快照一致；原始 TCP 验证缺失/null/字符串/bool/对象/超界/正负非有限 width 和额外字段全部拒绝且 width、媒体状态和 version 不变。保留原有视频、直播、权限、频道隔离、限流、房主离开/断线清理覆盖。客户端 netstandard2.0、Demo/服务器 net9.0 隔离构建通过。发布位于 `artifacts/ScreenSizeProtocol/release`，清单 SHA256 全部核验通过。测试自动分配本机端口 46383，仅启动自己的测试进程并在 finally 按自身 PID 清理（记录见 `artifacts/ScreenSizeProtocol/test-process.log`），未部署、启动或重启现有服务器。