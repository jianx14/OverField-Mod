# Arcade 多房间回归与最终协议

运行 `dotnet run --project tools/ArcadeRoomsVerification/Verify.csproj -c Release`。直接编译真实 ArcadeRelay/ArcadeMatch/协议源码；Stubs 仅提供离线会话、频道广播记录、选项、字节计数与频道校验适配器，不连接或重启服务。真实服务端还应另行编译确认适配器签名无偏差。

当前结果：38/38。覆盖同频道多房并存、跨频道目录隔离、matchId 路由、单连接一房（跨频道）、房主权限、缺失/过期目标、显式查看不加入、重复加入、房间16人上限、离开转移房主并清信标、最后成员删除、断线按频道清理、运行期阻止新成员、超时结算、podium释放、旧房过期不清新房成员、目录预算拒绝与状态回滚、多字节昵称16人排名预算。

## 请求与响应

- `create`：创建独立房间；同频道已有其他房间不影响。成员连接已在任意房时返回 `already_in_arcade`。
- `snapshot`：省略 matchId 返回本连接在当前频道所属房，否则 idle。提供 matchId 可查看当前频道指定房，不改变成员关系。过期/跨频道目标返回 `stale_arcade`。
- `join/leave/start/fall/beacon`：必须携带 matchId，否则 `match_id_required`。目标必须存在于请求频道。跨房 mutation 返回 `not_arcade_player`；join 已有其他房时返回 `already_in_arcade`。只有房主可以 start/beacon。
- 无成员只能加入 lobby，运行中 join 返回 `arcade_not_lobby`。已在同房的 join 幂等。
- 每个成功响应含 `arcade`, `rooms`, `serverNowMs`。arcade 保持完整原快照结构；leave 成功时是 idle，无 matchId，以清除选中状态。

## ARCADE_EVENT

顶层含 `type`, `arcade`, `rooms`, `serverNowMs`。arcade 是发生变化的房间，包含 matchId；客户端不可把其他房间事件直接覆盖当前房状态。rooms 是该频道**完整**目录，缺少的房间即已移除，不是增量，不含其他频道房间。

目录元素：`exists:true`, `channel`, `matchId`, `phase`, `hostId`, `hostName`, `playerCount`, `version`, `serverNowMs`, `beacon`。目录不包含 players/ranking；当前房完整信息仍由 arcade 提供。

最后成员离开产生 `exists:false, phase:idle` 的原房快照，保留 matchId，目录已去除。podium 到期事件 `type:released`，arcade 同样 `exists:false` 且保留 matchId。客户端按 matchId 删除信标；只把当前选中或自身所属房完整快照用于当前游戏状态，遍历 rooms 绘制频道全部信标。

一连接在任一时刻只有一个成员索引。运行期离开先淘汰自己并释放索引；podium 保留历史排名但可显式离开释放索引。过期只删除仍指向旧房的索引，不影响已加入的新房。

目录大小没有固定房间数限制；创建、加入、信标变更预检频道**所有**房间的完整事件字节，预留排名增长和响应信封空间，过大返回 `arcade_too_large` 且不提交变更。全部目录必须能放入一行，避免截断导致客户端误删信标。

隔离构建：`dotnet build 服务器/Chat.Server/Chat.Server.csproj -c Release --artifacts-path tools/ArcadeRoomsVerification/artifacts/server -p:SyncServerOutput=false --nologo`，0 warnings / 0 errors。未同步 server handoff、部署或重启服务，未构建 mod/Logic。
