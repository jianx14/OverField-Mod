# OF_SF 插件直连（不使用 OF_SF 登陆器）

## 0.9.14：连接保活与并发重连票据保护

用户反馈仍容易掉线，本轮没有新的实机断线日志，不能断言每次掉线的根因。远端 TCP 增加系统级 keepalive：空闲 30 秒开始探测，探测间隔 10 秒，最多 6 次无应答；不支持的选项安全降级，不能把它视为游戏协议心跳或服务端容量修复。既有 GAME relay 继续没有按方向的空闲读超时。

修复并发重连的票据竞态：旧版在 GAME 建连前释放取票锁，第二个连接的 launch 可能删除第一个尚未消费的游戏票据。现在锁覆盖取票、建连、首验证响应读取和原样转发，收到完整 VerifyLoginTokenRsp 后才允许下一个连接取票；响应有大小/格式限制和建连阶段时限，拒绝仍原样交给游戏，不伪造成功。后续游戏数据继续透明转发。不重放账号 POST、一次性票据或游戏操作，不在会话中途自动切服。

断线增加每方向传输量、持续时间、最后成功转发间隔及有界异常链诊断，不输出账号、票据、原始消息或正文。清理保证一个流 Dispose 失败时仍尝试关闭另一端并观察两个转发任务。

参考服务端 player_gateway.py 的 GAME 上下行分别使用 transfer(...,150)，read/drain 均有应用层时限。TCP 保活不能重置这个 150 秒应用层计时；是否部署该版本需服主确认。若掉线集中在约两分半或服务端主动关闭，须检查公网网关日志、转发配置、capacity.get 的 limit/used，不能仅靠客户端保证不断线。本版需实机验证进入游戏、空闲、切图和断线后由游戏发起的重连；不以离线验证冒充真实长时间在线。

## 0.9.13：相机增加游戏 UserData 照片目录

`Latest (6).log` 匹配 0.9.12 交付哈希：挂钩安装成功，00:39:01–08 连续出现 capture-cancelled UnauthorizedAccessException，没有进入原生拍照迭代。说明 Pictures 和该版唯一 AppData 备用候选都未通过预检；不能仅凭该异常判断具体失败操作。对应 Unity `Player (1).log` 未出现原先 ES3/DelaySave 保存异常。

新增第二候选 gameRoot/UserData/OFSF/Photos，AppData 改为第三候选；同次日志明确已有游戏 UserData 内视频缓存输出，是选择这个新位置的实机依据，但仍须实测新目录。成功的原 Pictures 位置不变。沿用精确协程和照片路径双重限制。候选索引跨 MoveNext 保持，Origin 正常跟随；新一次 Ready 重置。添加安全目录标签、directory/temporary-create-write-delete/existing-photo-write 阶段、类型和 HRESULT，连续预检日志每两秒最多一组，不输出完整路径和异常消息。取消拍照仍发生在隐藏 UI 之前。

本机独立 .NET6 审计发现 CreateDirectory 对已存在且可识别目录会直接返回；不把无条件调用它或受控文件夹当作已经证实的根因。DeleteOnClose 比仅写入要求更多权限，但 ES3 临时提交本身也涉及删除/移动；不盲目放宽预检或修改 ACL。本版未变更用户已反馈成功的登录逻辑。

## 0.9.12：截图保存拒绝写入兼容与选服错误诊断

朋友提交同一次 `Latest (5).log` 和 Unity `Player.log`，匹配 0.9.11 交付哈希。Unity 794–798 行明确显示 Pictures/Over Field 内 PNG 临时文件 UnauthorizedAccessException，经 ES3Stream.CreateStream → ES3.SaveRaw → DelaySave.MoveNext 中断截图保存；正常 UI 恢复尚未执行。这是本次拍照卡住的直接证据，不再仅是静态假设。具体是 ACL 或受控文件夹等何种拒绝机制尚未确认，不修改系统防护或提权。

修复限定相机截图：准备阶段实测原目录写入；正常时保留原位置，拒绝写入时改为当前用户 LocalAppData/OFSF/Photos，继续真实 PNG 保存及原生收尾。两处都不可写时在隐藏 UI 前拒绝本次拍照。仅本地相机协程及严格匹配照片路径可触发备用保存，不重定向全局 ES3 存档，不伪造保存成功，不强关仍在运行的相机。预检后的权限竞态仍可能失败，需实机验证 UI 恢复、可退出和 PNG 实际可打开。

0.9.11 的相机诊断在该机器因 InvalidOperationException 未安装；生成字段 getter 是字段访问包装，不能作为具有独立 NativeMethodInfo 的普通方法验证。新版仍验证真正 detour 目标的原生入口，分步安装失败原因只记安全标记。

另一朋友 `Latest (4).log` 连续四节点失败并明确 stage=node-selection，尚未读账号或发送登录 POST；追加 NodeProbe 的 regionProbe/tlsProbe 阶段和最多 8 层类型/HRESULT/socket 枚举，不记录原始异常文本，不改变探测预算或请求次数。NodeSelector 16 组验证通过。北京 23:45 本机四节点两轮严格 TLS+公开region 全过，仅证明本机当前链路；与朋友上份已选服后 IO 错误不能混作同一次故障。

## 0.9.11：认证与拍照诊断（当时尚未确认根因）

第二位朋友 `Latest (3).log` 的 0.9.10 已验证三个节点并选中 103.45.137.51，认证约 2.1 秒后 IOException，未到 GAME。该日志不足以区分账户文件 IO、登录 HTTP 和票据 HTTP；JSON/大小限制/身份字段校验是 InvalidOperationException，不能将此 IOException 指认为 4096 限制或密码错误。本版记录 Account stage、异常链类型、HRESULT 和 socket 枚举，不输出消息、账户路径或凭据，不增加 POST 重放/会话切服。Recovery 原 15 项加新增 20 项通过；既有 OFSF 日志隐私断言同步适配。

第一位朋友拍照时 UI 消失：只读原生审计确认 OnReadyCapture 先隐藏 CanvasGroup、DelaySave 在恢复 UI 前完成本地 PNG 保存。协程按帧推进，并无已证实的无上限截图等待；r30 没有拍照专用 Harmony 补丁，上传是原生 Proto，HTTP 只读取分享图片。现有 MelonLoader 日志没有原生拍照异常，不能认定 SDK/OSS 或缺少上传接口是根因。本版仅补相机入口/协程阶段/停留诊断；完整关闭清理链未确认，不强关相机、不篡改时间/画质或伪造保存成功。需要同一次复现的 Latest.log 与 Unity Player.log 继续定位。

2026-12-05 北京 22:42 再测四节点两轮，严格 pin/主机名/日期、TLS1.3 与公开 region 全部通过。该结果仅证明本机当时公开链路正常，不证明朋友先前的账户接口正常；无登录、凭据或 GAME 操作。历史探测保留独立结果。

## 0.9.10：连接恢复与游戏长连接

朋友日志在 19:55:22 显示四节点全部 connection/protocol 失败，随后点击开始即刻 IOException；原版永久缓存失败选服 Task，失败发生在账号读取之前。现在显式登录可重新启动完整证书和公开 region 校验；进行中的探测共用一次，成功后本进程固定该节点，不因 POST 或游戏断开自动切服、不重放账号请求或已使用票据。

原 GAME 转发对上下行各设 150 秒无数据超时，任一方向静默就关闭双向，即使反向仍有数据。移除此期限以对齐 r30 relay；TLS 建连、HTTP 与原生登录帧仍有各自限时。已建立转发以 EOF、实际 IO 故障或会话取消结束，并记录 Bridge 阶段、方向和异常类型，不记录 token、账号或原始异常消息。现有日志无法回溯证明每次实机断线都是这个期限导致。

2026-12-05 20:15 北京时间只读探测两轮：四节点的 TCP、TLS1.3、邀请 SHA256 指纹和公开 region 请求均成功，单次约 329–600 ms。校验继续保留主机名、有效期和固定 DER SHA256；无需导入系统 CA，不绕过证书。当前节点没有发布可独立验证的镜像组身份，仍使用用户明确配置的节点组；本机成功不代表朋友先前网络状态。

## 0.9.9：补齐 r30 资源下载自动确认

0.9.8 实机在 9 个文件 / 19 MB 下载确认框后记录 `Application is quitting`，没有 native crash 证据。原生代码证明取消会执行 `AppUtils.ExitGame(true)`，确定应设置下载响应；尚未证明用户点击确定时为何走到退出。r30 固定源码 `ChannelLoginMod.cs:253-309` 本身补丁化 `UIHotUpdateBoxSystem.ShowMessageBox`，直接调用 `_OnHotUpdateFoundUpdateFiles_b__18_0(true)`；0.9.8 遗漏了这一步。

0.9.9 对齐该流程，仅在 OFSFDirect 且隐藏角色覆盖匹配时安装。下载数量大于零、原生响应为 None 时自动同意一次，继续原生下载/校验/缓存/完成，不写预填缓存、不屏蔽退出；失败和重试弹窗保留。安装时仅解析合约，单例只在弹框回调阶段读取。签名、计数、响应枚举与 NativeHookGuard 校验失败则保留原生弹窗并记录错误。

新增 ResourceConfirm.Verify 的 24 项检查覆盖状态门、一次确认、异常回退、启动时不读单例、真实包装程序集签名及 None=0 / Download=1 合约。生产构建零警告零错误；入口 23、同屏 18、资源 HTTP 147 项检查通过。未启动游戏或使用真实账号，IL2CPP detour 与实际下载仍需实机确认。

## 0.9.8：r30 隐藏角色资源兼容

定位到固定服务端提交 `3dc48e5997c44bbef63ba3518821185dd3bbca75` 的 `hidden_characters` / `hidden_character_assets`：7 个未完成角色需要 Character/UI 配置、8 个头像 bundle，以及受支持的私有资源版本。`PlayerMainData` 对原始资源版本会过滤这些角色，因此仅修改角色显示开关不足以修复。

本版本内嵌经过 SHA256 校验的资源覆盖，恢复 7 个角色（102003、102004、103001、202003、302001、402001、403003）并补齐 202004、403004 的基础模型。技能与缺失模型沿用上游同武器角色替代规则，属于上游的未完成角色恢复方案。只修改 Character/UI 表和新增头像；不包含其他活动日历更改。

当前覆盖限定 TapTap CN 1.1.12、原始补丁 `2026-11-25-19-54-41`（构建 `2026-10-21-14-05-50`），发布资源版本 `5018-08-04-01-01-06`。B 站和其他原始补丁继续原有直连行为，日志明确提示本资源版本未启用隐藏角色覆盖。未知私有版本仍拒绝加载。

所有覆盖由本地 loopback 镜像提供，保持原有 HEAD/Range 校验，不需要额外安装 Python。DLL 自带基线配置和原始清单，可处理游戏缓存更新到自家私有版本后的再次启动。直连模式强制保留游戏正常资源更新流程，避免旧 `SkipHotUpdate` 配置跳过覆盖加载；不重写配置或账号。升级时退出游戏并替换同名 DLL；首次启动由游戏加载新增资源。

生成脚本、固定来源与独立校验详见 [隐藏角色资源说明](ClientRedirect/HiddenCharacters/README.md)。验证覆盖配置/头像/清单、资源 HTTP 和再次启动模拟；未使用真实账号登录，也未验证游戏内渲染、切换角色与战斗。

## 0.9.7：对齐 r30 IP 邀请链接与四节点自动选服

对照 v1.1.12-r30 / c6aadb39bc79481c1967f826a7a1961348e3f78e。`#ofsf=` 是叶证书 DER 的 SHA-256；有指纹时精确匹配证书，同时检查主机名及有效期，无指纹继续严格系统 PKI。ACCOUNT/GAME 前言及原生游戏帧未变；Python game_stream 只是本地并发读写适配，不需要新增线上封装。

OFSFDirect 默认 `OFSFAutoSelect=true`，候选 `OFSFEndpoints` 为用户提供的湖北、江苏镇江、浙江宁波、山东枣庄四个 IP 邀请链接。后台并行校验 TLS、只读公开区服信息，并对每节点取三次连接延迟的中位数，选择最低者；每节点预算三秒，固定输入顺序打破平局。登录、票据、GAME 及照片始终使用本进程选定的同一节点；失败不会在账号请求或游戏中途重试其他节点。全部不可用时明确失败。日志显示成功节点延迟与最终选择，不输出密码、票据或指纹。

公开 region 若发布 realm_id/镜像组，会核对信息是否一致。目前真实四节点未发布这些可选字段；本插件按照用户明确指定的同指纹四镜像配置选服，不将同证书或固定协议 realm 声称为共享身份数据库的证明。凭据绑定允许在明确配置的镜像组内使用；仅此预置指纹组兼容迁移原先 home-www.u3980474.nyat.app:18443 的账号绑定，不接受任意旧域名，已有账号文件不改写。新建账号保存含指纹的节点链接。

升级 0.9.6 直连用户只需退出游戏、替换 Mods 内同名 DLL，保留账号和现有配置；缺失的新选项自动采用上述默认值。若需手选，设 `OFSFAutoSelect=false`，并把 `OFSFEndpoint` 设为完整 HTTPS IP:端口#ofsf=指纹链接。默认首区、CN SDK、照片兼容、自动识别启动器和 0.9.6 同屏修复保留。

验证包括生产构建、离线指纹/选服/账号/照片/UI/后端/服装回归及四个公开节点的无认证探测；没有用真实账号登录或启动游戏。新版进入地图与同屏仍需用户实机确认。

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
