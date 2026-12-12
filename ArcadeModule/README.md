# 游戏厅热更新模块

模块 ID：`arcade`，入口 `ArcadeModule.Entry`，版本 **1.0.32**。使用现有 Mod TCP 连接和当前聊天频道；原版信标 API 均以 `netReq=false` 调用，房间命令走 `ARCADE` / `ARCADE_EVENT`。

## 使用

1. 所有参赛者加载模块并进入同一 Mod 频道。重置游戏或 Mod 连接断开后，在游戏内执行 `net` 重连。
2. 打开“游戏厅 → 协同游戏”，向右横滑找到“消失方块”。原版“破坏气球”“浮空冒险”保留原索引、布局及回调，消失方块追加在索引 2。
3. 创建游戏后进入原生信标携带状态：黄色图标、`昵称的游戏 [1/16]`、白色摆放网格和绿色预览提示。消失方块信标允许在任何位置直接“放下”，不再要求网格、地面命中或原版 CanPlace 许可；没有网格时也按信标当前预览位置放置。搬起后可重新摆放，使用“回收”退出并清除自己的房间信标。放下后靠近自己的信标，按原生白色手形样式自上而下显示“搬起 / 查看 / 全员集合”；“查看”只打开该房间的原生成员面板，显示游戏头像；“全员集合”直接向当前 Mod 房间发送开始游戏请求（至少 2 人）。
4. 携带界面保留聊天、移动、跳跃和闪避，隐藏顶部菜单。放下、回收和结束携带会恢复菜单；跳跃按下与松开分别转发，结束携带会释放尚未松开的按键。
5. 访客靠近对应的已放置信标，使用“加入消失方块”进入该房间的成员面板。也可从房间目录选择目标，再加入。房间内至少 2 人，由房主开始，最多 16 人。
6. 同一频道允许多个独立房间和信标，每个连接一次参加一个房间。加入其他房间前先退出当前房间；所有修改请求必须指定 `matchId`，不会猜选频道中的第一个房间。
7. 原版房间退出按钮退出本局；关闭界面只隐藏，不退出。开局和颁奖期间隐藏房间面板，防止原生延迟回调重新遮挡比赛。成员面板隐藏选关、左侧说明和商店；开始游戏使用信标的“全员集合”。

本地聊天输入 `arcade` 或 `.arcade` 可打开辅助状态面板；它用于排查状态，不会在正常颁奖流程中自动弹出。普通原版协同游戏沿用原流程。

## 构建和通信

```powershell
dotnet build .\ArcadeModule\ArcadeModule.csproj -c Release
```

产物为 `GameMods/Mods/ArcadeModule.dll`，沿用 HotUpdate.targets 生成模块清单。模块复用宿主 NetChater 的 RequestJsonAsync / JsonNotification，不创建额外连接。实机验证使用本机 9000 端口的 **1.4.3** 服务端，已部署并启动；本轮未部署外网服务器。完整协议与服务端部署方法见 [协议说明](../服务器/README-Arcade.md)。

目录和比赛状态按频道、`matchId`、版本和时间隔离。无目标 snapshot 只返回自己的房间或 idle，同时带 `rooms[]` 目录；选择、查看其他房间不会自动加入。创建时尚未发布的 `beacon:null` 是合法状态，不应导致 JSON 索引异常。

创建和加入时在 Unity 主线程读取 `MainPlayerModel.Head`，随请求发送可选 `headId`。服务端按连接身份保存并返回，房间列表头像通过原版 `UIReader.GetHeadIcon` / `UIResLoader.GetSprite` 加载，不按昵称推断。旧客户端省略时为 0；未知资源加载失败会缓存空结果，不中断其他成员渲染。热卸载先移除头像引用，再回收自有加载器。

原生 `NowMapActive(true)` 同时打开房间信息和左侧关卡说明，因此必须在它之后调用 `SelectMap_Active(false)`，再关闭选择关卡。原生异步加载可能替换备用视图，模块在自定义房间拥有期间隐藏其他房间视图，并在新视图上重新绑定内容；关闭时隐藏所有房间视图。

## 规则和场景

- 以 `(38.19, -5.87, 36.82)` 为地面中心，上方 40 米生成 9×9 平台，每块 3 米。优先复用原版 BuildingBlockCube_Blue 网格，归一化尺寸；加载失败退回 Unity 方块。碰撞使用独立盒体，避免带入原版家具行为。
- 服务器下发种子和开始时间，3 秒倒计时；每 500 毫秒选中一个不重复方块，变红 1000 毫秒后隐藏并关闭碰撞。顺序由共享 xorshift32/Fisher-Yates 算法生成，客户端按时间计算状态；同局校时不倒退，方块不从消失恢复为正常。
- 本地玩家低于平台 10 米时只上报自己的摔落。服务器按连接身份校验，不能代报其他人。断线同样淘汰，最后存活者第一；开赛后 46 秒强制结算，仍存活者按参赛入场顺序决定排名。
- 前三名到地面领奖台，第一居中、第二左、第三右；服务器独立随机 0–3 舞蹈索引，对应原版动作 3280/3285/3290/3295。远端角色使用原版已加载昵称映射查找。
- 其他参赛者移到台前，镜头看向领奖台；10 秒后恢复原位置、旋转和相机控制，只释放该房间。退出、断线、换频道、热卸载清理临时物体、材质和资源句柄；切场景不恢复旧场景坐标。
- 人物运动和原版角色呈现沿用游戏自身。模块同步房间、比赛时间、淘汰、排名与舞蹈，不新增人物运动协议。

## 已验证内容与边界

- 1.0.32 Release 构建 0 警告、0 错误，已热加载到当前游戏。放置改为直接调用自有信标 PutDown，跳过原版管理器的地面和网格检查；原版管理器入口也只对当前自有消失方块信标转发，其他原版信标保留原流程。
- 本轮运行时回归 17/17、服务端房间回归 66/66、信标协议 10/10 通过。房间回归包含可选头像、同名不同连接、整数边界、错误值无修改、重复加入稳定性、结束排名及完整消息字节预算。
- 单 Unity 房主加一个合成 TCP 访客，成员界面验收 **25/25**：信标携带/放下、创建提交实际头像、查看精确 matchId、单人与双人头像、仅一个可见原生视图、左侧说明/选关/商店隐藏、关闭不退房、再次查看、访客退出恢复。合成访客使用本机已知有效头像编号 9005，验证服务端转发及远端成员行渲染。
- 此前 1.0.28 原生房主交互验收 15/15：三行白色手形及顺序、查看当前房间、搬起再放下、全员集合启动同一 matchId、结算恢复及无新增交互/JSON 异常。桌面版 Click 型交互在 PointerDown 时执行，单独调用 OnClickCallback 不会执行动作。
- 此前传输类型兼容回归 11/11、真实 TCP 四连接双房间验证 27/27 通过。
- 单 Unity 客户端实机：横向滚动到第三卡片；携带黄色图标、白网格、绿色落点；放下、重新搬起、回收；跳跃按下状态 true → 松开 false。放置后服务端 `beacon.placed=true`，回收后信标不存在。
- 单 Unity 客户端加两个合成 TCP 房主：按第二个信标的原生按钮加入正确房间，另一个房间不受影响；开局生成可站立平台，合成房主上报摔落后进入颁奖，随后恢复。补充检查开局/颁奖后无残留原生房间视图，以及空信标目录不再触发 JValue 索引异常，9 项通过。
- 合成 TCP 连接不等同于第二个 Unity 客户端。本轮未验证另一台客户端的信标渲染、双方人物运动及完整多人舞蹈表现。

离线回归从仓库根目录运行：

```powershell
dotnet run --project .\tools\ArcadeRoomsVerification -c Release
dotnet run --project .\tools\ArcadeRuntimeVerification -c Release
dotnet run --project .\tools\ArcadeProtocolVerification -c Release
dotnet run --project .\tools\ArcadeTransportCompatibilityVerification -c Release
```

1.0.32 放置验收 **10/10**：当前海滩位置点击原生携带 HUD“放下”成功，服务端坐标与原生目标一致；再次搬起后，主动清空当前网格，再经原生管理器入口放下成功，携带界面退出且保留同一房间。[验收报告](../artifacts/arcade132-unrestricted-placement-report.json)、[验收脚本](../artifacts/arcade132-unrestricted-placement.py)、[放置截图](../artifacts/place132-final.png)。当前调用类为 ArcadeAcceptance132。

1.0.31 实机证据：[单人成员面板](../artifacts/room131-final.png)、[双人头像](../artifacts/room131-two-avatar.png)、[25 项验收报告](../artifacts/arcade131-view-avatar-report.json)、[验收脚本](../artifacts/arcade131-view-avatar.py)。调用类为 ArcadeAcceptance131，对应模块 1.0.31。

此前证据：[房主三行交互](../artifacts/owner126-final-shot.png)、[房主交互验证报告](../artifacts/arcade126-host-interactions-report.json)、[携带界面](../artifacts/carry124-picked.png)、[横向滚动](../artifacts/coop124-scroll-shot.png)、[平台运行](../artifacts/native125-running.png)、[原生选房与比赛报告](../artifacts/arcade125-native-room-play-report.json)。126 前缀的房主交互报告调用类为 ArcadeAcceptance128，对应模块 1.0.28。
