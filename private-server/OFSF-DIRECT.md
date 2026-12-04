# OF_SF 插件直连（不使用 OF_SF 登陆器）

## 0.9.6 其他玩家服装嵌套消息兼容

0.9.5实机已加载并进入Home_Day_001_Modify，SceneWire仍收到8名玩家。Unity Player.log补充了MelonLoader日志未显示的异常：CharacterModel.UpdateOtherFashion → PlayerModel.InitModel → PlayerSystem.AddPlayerEntity → OnSceneDataUpdate → EnterCurrentSceneOver，空引用中断入场人物处理。另有CarryItem.OnEnable家具重复ID异常，本次尚未修复。

只读Cecil/原生反汇编确认，UpdateOtherFashion原始实现会放过空OutfitPreset，却在读取OutfitPreset.HideInfo时直接判空抛异常；HideInfo仅含HideOrn/HideBraid两个bool，默认false。0.9.6仅在OFSFDirect挂钩该具体消费者，为已有OutfitPreset但缺失HideInfo的消息补真实无参构造的空消息，保留既有隐藏标志、ID、染色和原生人物创建流程。不开启启动期单例采样，启动器模式继续完全让出控制权。

启动日志应出现`Other-player fashion compatibility installed`；真正遇到缺失消息并补全时，最多三次出现`SceneFashion: supplied absent HideInfo defaults`。此修复依据原始native实现；实际IFix动态补丁路径和输入是否缺HideInfo仍待实机确认，参考服务端当前源码已CopyFrom该子消息，不能断言所有区服都有此缺陷。2026-12-05已实机验证同屏：安装DLL哈希AD73E19FD88FCA68EEB0F72E1583C7A1FD2FAC35487DA75D4ADBE27E2677B941，02:17:08补丁安装成功，02:18:08下发players=4，02:18:59进入Home_Day_001_Modify。用户确认“看到了加上我一共4个人”。本轮未发现旧空引用或补全HideInfo事件，所以确认的是0.9.6同屏恢复，不将缺失HideInfo认定为已证实的唯一根因。

## 0.9.5 启动期单例探测回退

0.9.4 实机报告黑屏。日志显示服务器已下发 scene=9999/channel=1/players=8，而客户端后续只有1～2实体、otherModels=0；但其启动快照在Logo阶段就调用了三个系统的原生Instance getter，可能触发过早创建系统，不能将该构建的客户端快照视为无副作用证据。

0.9.5 从启动、更新和退出入口彻底移除客户端SceneDiagnostics，并从生产DLL排除该类。保留SceneWire被动网络观察器、自动识别启动器、默认首区和既有照片修复。独立Cecil核验：Instance走原生get_Instance；即使用_Instance，wrapper静态构造仍可能初始化原生类，因此不简单替换getter。仅替换DLL，不动账号、配置或游戏资源。此回退尚需实机确认黑屏消失，同屏问题仍未确认修复。

## 0.9.4 r20 同屏诊断版（已撤回，请用0.9.5）

对照启动器标签 `v1.1.12-r20`，提交 `eeced054f3bc9d6108ffd12924a85e8e7dbad0a2`。确认 region_info 字段和 PlayerSystem 初始化已对齐；游戏桥登录后逐字节转发，没有按人物消息类型过滤。启动器会按区服生成活动/广场资源并使用 OFPriv 配置命名空间，插件仍镜像已校验的本地原版资源；此差异可能影响场景选择或本地设置，但尚未证明是本次故障根因。

本版新增只读诊断，没有宣称修复“看不到其他人”：`[SceneWire]` 输出网关实际下发的 SceneData 场景/频道/人物数量、换频道响应和同步条目数；`SceneDiagnostics` 每10秒输出实际渲染场景、玩家实体数、其他玩家模型数及客户端最后保留的场景通知。只输出数字和计数，不输出玩家ID、昵称、聊天、账号或票据，不修改消息、字典、同屏设置或账号。客户端采样最多60行，桥每连接最多120行；压缩/过大场景包标记 not-inspected，无法解析则停用该连接观察器，不影响原字节转发。lastNotice表示最后保留通知，并非实时接收计数；数字未知显示 `?`。

测试步骤：退出游戏后替换同名DLL，以原来方式直接启动并进入出现问题的地图；进入后等待20秒，与在线玩家确认同一地点并切一次相同频道。提供本次 MelonLoader/Latest.log 中 SceneWire 与 SceneDiagnostics 行。SceneWire 的 players 已包含其他人而实体数持续只有1，说明重点在客户端实体生成；players为0或1时，需先核对双方scene/channel及区服资源方案。不要仅凭能聊天判断应当同屏。本版未进行真实账号登录或双客户端同屏验证。

## 0.9.3 当前兼容策略

默认自动识别 OFSF 启动器启动：在安装任何补丁前，检查游戏进程继承的 `OF_LOCAL_GAME_PORT`（1–65535的ASCII十进制端口）和 `OF_SF_REALM_URL`（无凭据、路径、查询及片段的HTTPS origin）。依据为 launcher r18 的 `player_patch.py:321–322` 以及 `native_launch.py:393–411`，这些环境标记在关闭渠道直登时仍传入游戏。识别到后临时让启动器接管登录、派发和网关，不安装本插件的登录、资源、照片、选区或Lolo扩展补丁；不读取启动票据，不输出区服地址，不改写保存的配置。

保留 `LoginBackend: OFSFDirect`、`Enabled: true` 即可在两种启动方式间使用同一配置：从当前OFSF启动器启动自动让出控制权；普通启动没有这些标记则继续插件直连。若之前手工改成 `OFSFLauncher`，请改回 `OFSFDirect` 才能自动恢复普通直连；显式 `OFSFLauncher` 仍作为强制交由启动器的设置。无启动器标记时不凭目录、DLL或后台运行进程猜测；未来不再传递相同标记的启动器须重新核对。新配置仍默认禁用Lolo，不自动开启私服连接。

新增识别有效/缺失/畸形标记、入口无补丁与生命周期、配置不改写和普通启动恢复回归，后端23项通过；生产构建0警告0错误。尚未启动真实游戏验证两种启动流程。

## 0.9.2 照片兼容修复

2026-12-04 对照上游 r18 `757372b2d33bb9c7a995000ecff9137931f617f6`（较上一参考新增 r17/r18）。补齐此前照片 CDN 返回404的兼容缺口：本地 `/private-game/photos/(thumb/)?code` 通过已验证TLS的ACCOUNT通道读取远端 `/private/photos/(thumb/)?code`，仅允许GET/HEAD、正数Int64编号，限制15秒/2MiB，拒绝凭据、任意URL和重定向；404保持404，网络/格式错误返回脱敏503。图片上传和搜索仍由游戏TCP协议处理。照片传输28项、派发与真实资源150项验证通过。这是明确的照片读取修复，尚未实机复现相机卡死，不能保证覆盖打开相机/拍摄/保存等所有卡死原因。

角色数量由服务端存档和授予规则决定：参考服务端新普通账号29可操作角色，旧角色及继承备份保留原队伍，不会在每次登录自动补全；客户端不伪造角色，不改远端数据库。r17同步服务端r13.25的卡池和加载优化；r18新增本地开服/更新/Mod部署，不等于所有现有区服已更新。原版资源镜像仍不等价于启动器生成的活动广场/日历资源。

以下保留0.9.1登录修复与既有兼容说明：

修复 0.9.0 将 IL2CPP 的 `MainSDK` 基类包装误判为不支持渠道的问题。真实 `_mainSDK` getter 使用 `Il2CppObjectPool.Get<MainSDK>`；直连模式以已校验的程序 build 确定渠道，允许该基类包装，仍拒绝已识别的 Steam 和未知子类。新增真实 getter 元数据、基类包装、初始化超时回退及错误渠道拒绝测试，登录回归 49 项通过。直连模式跳过启动选区窗口，自动使用服务器列表第一项，通过游戏自身的确认选择回调继续；空列表保留原流程。

对齐 2026-12-03 获取的 OF_SF_Launcher main `f5a6c8879c4019e441efa433fcd93bea0503eed4`。仅支持国服 TapTap / B站 1.1.12；Steam 国际版 1.0.9 已按上游策略停止支持。下方旧版本说明仅供历史参考。

登录补丁不再直接改写渠道 SDK 子类、初始化协程或 MainSDK 抽象声明，避免原生共享桩导致挂钩互相影响。保留原生入口检查，改由唯一的 SDKHandler、登录 UI 与网络登录流程接入私服账号；支持 B站直连，以及 TapTap SDK 初始化超时后的安全回退。账号认证、区服信息、玩家系统就绪和网关重试显示本地固定状态提示，取消或关闭登录页后丢弃迟到结果。

资源检查按渠道匹配上游清单摘要与条目数，B站与 TapTap 不混用。TapTap 允许补丁 `2026-11-07-22-39-35`、`2026-11-25-10-44-03`、`2026-11-25-19-54-41`；B站允许 `2026-11-25-19-54-31`。只读取已经安装的完整资源，不下载、不替换广场或日历 bundle，不修改原客户端。启动器私有副本中的资源改写和区服专属扩展仍由启动器处理。本机 TapTap 原版补丁 `2026-11-25-19-54-41` 已只读核对：8936 个 bundle、缺失 0，资源请求和 range 响应通过。

升级时关闭游戏，仅替换 Mods 中同名 DLL，保留账号和配置。初始化出现 `OFSFDirect active` 只表示插件准备完成；实际登录与进图还需检查运行结果。首次加载可能较慢，请留意进度提示。状态提示在已发起网关进入后收起，并不代表场景已经加载完成。当前版本自动化回归不等于已完成 B站实机进图验证。账号直连需要登录 UI 提供有效 RegionInfo；新版 LoginYield 精确类型补丁已做托管调用验证，尚未在真实 IL2CPP 游戏中启动确认。

客户端插件 0.8.1 修复 0.8.0 的原生空地址挂钩风险：不再选取 MainSDK 抽象声明，发现渠道方法时排除继承自该抽象基类的包装；安装 HTTP、网关与 SDK 补丁前验证生成方法的原生 MethodInfo 和实际代码入口均非零，并拒绝标为 Abstract 的原生声明。必要入口不可用时安全停用，可选入口跳过；日志记录安装目标。此修复经过真实 TapTap 包装元数据核对与合成空入口测试，尚需游戏重启确认截图中的崩溃消失。Visual Studio 实时调试弹窗是游戏原生异常的后续提示，不需要为此启用调试器。保留原账号与配置即可替换升级。

客户端插件 0.8.0 对齐 OF_SF_Launcher 在 r9 之后合并三渠道适配的 main（`6cabfe586e30a4af1cffcf518c7aeacab3089189`，不是 r9 标签本身）。增加按程序版本选择 TapTap / B站 / Steam 派发与 SDK 登录分支、更新 LastLoginSDKUID、隔离渠道角色上报与用户中心，并为 Steam 在内存设置本机 HostPlayMode 资源地址。登录验证码请求被拒绝不再误报为“注册关闭”。保留首次登录保存与以后自动登录。

当前支持的程序 build：TapTap `2026-10-21-14-05-50`、B站 `2026-10-21-14-06-13`；Steam 与其他 build 拒绝挂载。B站目前仅通过本项目合成 SDK / 派发 / 资源回归，尚未由本项目实机验证登录和进图。

客户端插件 0.7.0 增加游戏内首次账号设置：缺少 `UserData/ofsf-account.json` 时显示“登录已有账号 / 注册新账号”，成功后保存配置并继续进服；以后自动登录。已有账号配置时保持原自动登录行为，不弹出首次设置。无需安装器：退出游戏后替换 `Mods/OverField.PrivateServer.dll`，保留现有双服主配置即可。

客户端插件 0.6.1 修复 MelonLoader 原生宿主的 BaseDirectory 为空时，派发初始化报 `The path is empty` 的问题：统一将配置与资源根目录解析为绝对路径。双服配置及账号文件无需更改。新增空 BaseDirectory 宿主回归，后端测试共 17 项通过。

客户端插件 0.6.0 增加 `OFSFDirect`。由游戏进程内的插件完成私服密码登录、票据预约及证书校验的 TLS ACCOUNT/GAME 转发，同时提供仅监听本机的派发和已安装资源服务。无需启动 OF_SF 登陆器或本地 Lolo 服务。

## 安装

本项目实机基础仍为 TapTap PC 1.1.12（build 2026-10-21-14-05-50）。B站对应 build 使用自己的完整发行文件与匹配的 MelonLoader 互操作程序集；不能混用 TapTap 的程序集或资源。客户端须有完整资源、MelonLoader 和本项目依赖。Steam 国际版不支持。缓存清单及其资源须符合该渠道的已知版本；损坏缓存不回退。缺少文件直接失败，不下载补齐。无需先用 OF_SF 制作隔离 Client；不要修改原始 launcher.exe、GameAssembly.dll 或资源 bundle。

退出游戏，在解压目录运行：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\private-server\Install-Client.ps1 `
  -GameDirectory 'D:\TapTap\PC Games\176228' `
  -LoginBackend OFSFDirect `
  -BaseUrl 'https://home-www.u3980474.nyat.app:18443'
```

安装器会备份原插件及配置。目标客户端的 `UserData/private-server.json` 使用 `Enabled=true`、`LoginBackend=OFSFDirect`、`OFSFEndpoint=<区服 HTTPS 地址>`。本机端口动态分配；旧的 BaseUrl、GatewayHost、GatewayPort 不需要手填。此模式关闭旧 Lolo 隧道、教程抑制、抽卡沙盒及错误遮罩，自动登录由直连后端接管。

首次启动无需创建账号配置。游戏登录窗口就绪后：

1. 默认“登录已有账号”：输入区服用户名、密码，点击“登录并保存账号”。服务器要求验证码时，点击获取验证码、填写图片数字后重试。
2. “注册新账号”：输入新用户名、密码及确认密码，获取并填写服务器验证码，点击“注册并保存账号”。仅在显式点击后注册；区服关闭注册、重名、验证码错误或限流会提示失败，不自动重试注册。
3. 成功后生成独立账号 JSON，继续游戏登录。取消不创建配置，可点游戏开始按钮重试。

想让已有配置重新进入首次设置：退出游戏，将原 `UserData/ofsf-account.json` 改名备份后重启；不会主动覆盖已有文件。若注册已被服务器确认但保存失败，请保留界面里输入的账号密码，手动保存账号文件再重试，避免重复注册。

也可手动建立 `UserData/ofsf-account.json`（UTF-8）：

```json
{
  "endpoint": "https://home-www.u3980474.nyat.app:18443",
  "username": "填写私服账号",
  "password": "填写私服密码"
}
```

这是本机明文账号文件，请勿上传或分享。独立于 Lolo 的 `private-server-account.json`；账号配置存在时只读取，不改写，不保存短期票据。首次登录或显式注册成功后才创建文件，原子保存且不覆盖已有账号。

然后从原有 MelonLoader 游戏入口启动。插件日志出现 `OFSFDirect active` 后，游戏登录窗口就绪时自动认证；认证成功后等待区服信息再连接。失败时检查账号和区服后点击开始重试。再次连接使用新的单次游戏票据，不重复使用已消费票据。

## 验证与范围

C# 自动登录入口继续在游戏主线程写入 SDK 身份并调用回调，TLS/账号请求在后台执行。使用系统证书信任与主机名校验，不关闭证书验证。本机 HTTP 不接受账号操作；游戏 TCP 桥校验当前登录票据后才允许申请和转发远端连接。

派发版本来自当前 HostPlayMode 活动 manifest；资源只从游戏已安装缓存和 StreamingAssets 提供，缺失文件返回失败，不自动连接官服补齐。未实现 OF_SF 登陆器的更新、账号找回、服务器公告、分享图片和私服广场资源同步功能。遇到不同区服要求的资源版本，应使用匹配的完整客户端；不要把缺资源的失败当作登录成功。

本次已使用授权测试服和账号完成新 C# 生产代码的真实验证：ACCOUNT login/launch 成功，经本机 TCP→TLS GAME 桥收到 `VerifyLoginTokenRsp`（1002），`status=1` 且返回有效 user_id。未发送 PlayerLogin，未启动 Unity 进入角色场景；实机画面及进入世界仍待验证。

早期版本历史回归结果（非 0.9.0 计数）：自动登录 38 项、后端模式 16 项、派发及真实资源 41 项、安装 10 个场景、重定向策略 185 项通过。传输默认验证覆盖无认证拒绝、首帧边界、关闭连接及不信任证书拒绝。重连刷新已实现，但尚未在实际游戏断线流程中验证。

生产传输、派发和登录回调可分别验证：

```powershell
dotnet run --project private-server/OFSF.Verify/OFSF.Verify.csproj -c Release
dotnet run --project private-server/OFSFDispatch.Verify/OFSFDispatch.Verify.csproj -c Release
dotnet run --project private-server/AutoLogin.Verify/AutoLogin.Verify.csproj -c Release
dotnet run --project private-server/Backend.Verify/Backend.Verify.csproj -c Release
```

## 与新版外部启动器配合

如果由 OF_SF 新启动器准备并启动私服副本，使用 `LoginBackend: "OFSFLauncher"`，让外部启动器及其 OFChannelLogin 接管；本插件不装登录、派发或网关补丁。若希望继续不经外部启动器直连，使用 `Enabled: true`、`LoginBackend: "OFSFDirect"`，不要在同一副本同时加载 OFChannelLogin.dll，以免两个插件争用 SDK。配置修改后须完全退出并重启游戏。

`OFSFDirect` 的 `Enabled: false` 不安装私服补丁；这不等于解决官方登录故障。Lolo 为保留既有行为，`DisableGuides` 仍为独立开关。回官服优先使用未改动的官方安装目录。

0.8.0 回归另含：三渠道 SDK 初始化与登录拦截、本机派发不同响应形状、Steam 配置变更与失败恢复、登录验证码 403 提示隔离。没有用真实账号注册，也没有启动 B站 / Steam 实机进服。

## 切回 Lolo

退出游戏后，恢复安装时备份的 `UserData/private-server.json`，或者运行 `Install-Client.ps1 -GameDirectory '<游戏目录>' -LoginBackend Lolo -BaseUrl '<原 Lolo 地址>'`。原 Lolo 账号文件仍保留；额外插件开关按自己的需要恢复。
