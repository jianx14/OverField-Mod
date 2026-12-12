# 独立热更新模块命令与公开动作审计

只读审计当前工作区源码；唯一新增文件为本文。范围为 11 个独立模块，排除 mod 宿主、Logic 和所有服务端。模块 ID 按 [分发清单](../GameMods/Mods/version.json#L2) 对照，结论按实际注册、聊天入口及 parser 分支，不以帮助文字或网络协议字段推断命令。未运行游戏，前提为源码条件；不保证正在运行的游戏已加载这些版本。

表中“聊天”均指本角色发出的游戏聊天。`bili`、`xq`、`dg`/`paint` 会先 Trim 并删除所有开头英文句点，因此 `.bili`、`.xq`、`.dg`、`.paint` 也可进入相同分发；`lh`、HomeEditor 的 `~home` 等没有这项归一化。所有服务动作只有模块已加载才可解析；“服务动作”是 `GetService(typeof(IReadOnlyDictionary<string, Action>))` 返回字典中的精确键，统一可通过控制台 `ofcatalog module <模块ID> <动作>` 调用，需 ofsf_catalog 同时已加载。省略动作默认 `open`，但 map_hot_update 没有 open；chat_guard、emoji、memorial_placement、ofsf_catalog 不提供这类服务。

## 控制台入口：ofsf_catalog（OfContractsModule）

ID 证据：[分发清单](../GameMods/Mods/version.json#L102)。注册证据：[Entry.cs:16–21](../OfContractsModule/Entry.cs#L16)。

| 模块ID | 输入位置 | 语法 | 功能 | 前提与实际分发证据 |
|---|---|---|---|---|
| ofsf_catalog | 用户控制台 | `coord` | 切换坐标显示 | 代理调用 logic_main 的 coordinates-toggle；logic_main 必须已加载且公开该键。本次不扫描 Logic。[Entry.cs:50–61](../OfContractsModule/Entry.cs#L50) |
| ofsf_catalog | 用户控制台 | `coord on` / `coord off` | 开启/关闭坐标显示 | 参数忽略大小写，必须恰好一个参数；分别调用 coordinates-on/off。[Entry.cs:53–61](../OfContractsModule/Entry.cs#L53) |
| ofsf_catalog | 用户控制台 | `ofcatalog` | 有缓存时列目录，否则读取目录 | 读取本地设置的区服 Origin/CA；模块存活，读取未在进行中。[Entry.cs:78–90](../OfContractsModule/Entry.cs#L78) |
| ofsf_catalog | 用户控制台 | `ofcatalog refresh` | 清空缓存并重新请求目录 | refresh 必须恰好一个参数；读取进行中只提示。[Entry.cs:78–90](../OfContractsModule/Entry.cs#L78) |
| ofsf_catalog | 用户控制台 | `ofcatalog open <内容ID>` | 显示文本内容，或调用目录指定模块动作 | 必须恰好两个参数，内容已存在于缓存；兼容 jianx14.chess/draw；目标模块和动作存在。[Entry.cs:92–111](../OfContractsModule/Entry.cs#L92) |
| ofsf_catalog | 用户控制台 | `ofcatalog modules` | 列全部已加载模块及其动作键 | 首参数严格小写 modules；此分支忽略后续参数。[Entry.cs:67–70](../OfContractsModule/Entry.cs#L67)、[130–142](../OfContractsModule/Entry.cs#L130) |
| ofsf_catalog | 用户控制台 | `ofcatalog module <模块ID> [动作]` | 调用当前热加载实例的公开动作；默认 open | module 严格小写，合计2或3个参数；按字典精确查键；模块/键不存在则提示。[Entry.cs:72–76](../OfContractsModule/Entry.cs#L72)、[114–127](../OfContractsModule/Entry.cs#L114) |

## local_home（LocalHomeModule）

ID：[分发清单](../GameMods/Mods/version.json#L39)。聊天入口只接受精确 `lh` 或以 `lh ` 开头，按英文空格拆分、删除空项，大小写敏感：[Entry.cs:52–61](../LocalHomeModule/Entry.cs#L52)。除 help、ui、off 外，运行命令均先要求家园场景和角色已就绪；除 on 外再要求已 `lh on`：[HomeRuntime.cs:286–300](../LocalHomeModule/HomeRuntime.cs#L286)。以下简称“本地家园开启”。

| 模块ID | 输入位置 | 语法 | 功能 | 前提与实际分发证据 |
|---|---|---|---|---|
| local_home | 聊天 | `lh` / `lh help` | 输出帮助 | 不要求进入家园。[HomeRuntime.cs:288–289](../LocalHomeModule/HomeRuntime.cs#L288) |
| local_home | 聊天 | `lh ui on` / `lh ui off` | 设置面板显示/隐藏 | 恰好3项；on 后进入家园才显示。[Entry.cs:19–27](../LocalHomeModule/Entry.cs#L19) |
| local_home | 聊天 | `lh on` | 加载本地布局并开启、安排同步 | 已进入家园场景且角色就绪。[HomeRuntime.cs:296–297](../LocalHomeModule/HomeRuntime.cs#L296) |
| local_home | 聊天 | `lh off` | 关闭、清机关和视觉、安排撤回远端布局 | 可在未进家园时调用。[HomeRuntime.cs:291–295](../LocalHomeModule/HomeRuntime.cs#L291) |
| local_home | 聊天 | `lh add <配置ID>`；`lh add <配置ID> <x> <y> <z> <yaw>`；`lh add <配置ID> <x> <y> <z> <rx> <ry> <rz>` | 新增家具实例；省略坐标用原点位置和旋转 | 本地家园开启；合计3/7/9项；配置ID为 uint，坐标按 InvariantCulture 解析。[HomeRuntime.cs:299–306](../LocalHomeModule/HomeRuntime.cs#L299) |
| local_home | 聊天 | `lh move <实例ID> <x> <y> <z> <yaw>`；`lh move <实例ID> <x> <y> <z> <rx> <ry> <rz> [scale]` | 更新位置旋转，完整欧拉格式可追加缩放 | 本地家园开启且实例存在；合计7/9/10项。只 yaw 格式保留原 pitch/roll；不能在 yaw 格式直接追加 scale。[HomeRuntime.cs:307–308](../LocalHomeModule/HomeRuntime.cs#L307) |
| local_home | 聊天 | `lh scale <实例ID> <倍率>` | 设置缩放 | 本地家园开启且实例存在；恰好4项；倍率须有限且0.01–100。[HomeRuntime.cs:309–310](../LocalHomeModule/HomeRuntime.cs#L309)、[Layout.cs:8](../LocalHomeModule/Layout.cs#L8) |
| local_home | 聊天 | `lh del <实例ID>` | 删除实例 | 本地家园开启；恰好3项且实例存在。[HomeRuntime.cs:311](../LocalHomeModule/HomeRuntime.cs#L311) |
| local_home | 聊天 | `lh clear yes` | 清空布局 | 本地家园开启；必须恰好3项且 yes 精确匹配。[HomeRuntime.cs:312](../LocalHomeModule/HomeRuntime.cs#L312) |
| local_home | 聊天 | `lh list` | 输出家具 JSON、件数及远端人数 | 本地家园开启。[HomeRuntime.cs:313](../LocalHomeModule/HomeRuntime.cs#L313) |
| local_home | 聊天 | `lh mechanism start [ID]` | 启动全部或指定机关 | 本地家园开启；有第4项则取其为 ID，额外参数忽略。[HomeRuntime.cs:314–317](../LocalHomeModule/HomeRuntime.cs#L314) |
| local_home | 聊天 | `lh mechanism end` / `lh mechanism reset` | 结束/重置机关 | 本地家园开启；额外参数不校验。[HomeRuntime.cs:318–319](../LocalHomeModule/HomeRuntime.cs#L318) |
| local_home | 聊天 | `lh mechanism debug <值>` | 设置机关调试显示 | 本地家园开启；恰好4项，仅值等于 on 时开启，off 或任意其他值均关闭。[HomeRuntime.cs:320](../LocalHomeModule/HomeRuntime.cs#L320) |
| local_home | 聊天 | `lh mechanism trigger <ID>` | 发出机关触发事件 | 本地家园开启；恰好4项。[HomeRuntime.cs:321](../LocalHomeModule/HomeRuntime.cs#L321) |
| local_home | 聊天 | `lh undo` / `lh redo` | 撤销/重做 | 本地家园开启。[HomeRuntime.cs:325–326](../LocalHomeModule/HomeRuntime.cs#L325) |
| local_home | 聊天 | `lh save` / `lh reload` | 保存/从磁盘重载布局和机关；重载后安排全量同步 | 本地家园开启；reload 先执行机关编辑保护。[HomeRuntime.cs:327–331](../LocalHomeModule/HomeRuntime.cs#L327) |
| local_home | 聊天 | `lh sync` | 安排快照同步 | 本地家园开启；频道未就绪仍允许本地编辑，发送至少间隔3秒。[HomeRuntime.cs:332](../LocalHomeModule/HomeRuntime.cs#L332) |
| local_home | 服务动作 | `open` / `close` | 设置面板显示/隐藏 | 模块面板实例存在；显示还受家园场景限制。[Entry.cs:10–15](../LocalHomeModule/Entry.cs#L10) |

`lh help/on/off/list/undo/redo/save/reload/sync` 的 switch 分支没有精确项数限制，因此末尾多余参数通常会被忽略；不能把帮助中的 `add` 等当成脱离 `lh` 的独立聊天命令。

## home_editor（HomeEditorModule）

ID：[分发清单](../GameMods/Mods/version.json#L30)。聊天入口大小写敏感且不做 Trim。普通编辑子命令必须 Active 且 Ready；未 Ready 会 Recover 并交回原分发；以 `-` 开头或首词为 use/setstep/setrostep/setbp/sq 时交给状态 parser：[Entry.cs:71–94](../HomeEditorModule/Entry.cs#L71)。下表“编辑就绪”指当前家园场景、HomeSystem 和本角色仍与进入时一致：[EditorRuntime.cs:36–44](../HomeEditorModule/EditorRuntime.cs#L36)。

| 模块ID | 输入位置 | 语法 | 功能 | 前提与实际分发证据 |
|---|---|---|---|---|
| home_editor | 聊天 | `~home` | 启动家园编辑 | 必须完整匹配；处于 Home_Day_001_Modify、HomeSystem 存在，宿主工具状态 None；已 Active 时无操作。[Entry.cs:78–83](../HomeEditorModule/Entry.cs#L78)、[EditorRuntime.cs:37–44](../HomeEditorModule/EditorRuntime.cs#L37) |
| home_editor | 聊天 | `~stop` | 恢复编辑前状态、退出 | 必须完整匹配；仅 Active 或宿主工具状态 None 时由本模块截获。[Entry.cs:84](../HomeEditorModule/Entry.cs#L84) |
| home_editor | 聊天 | `-end` | Recover 后重新 Enter，重启编辑状态 | 必须完整匹配且编辑就绪；不是仅退出子模式。该入口早于 AutoHomeItem 自身的 -end。[Entry.cs:85–87](../HomeEditorModule/Entry.cs#L85) |
| home_editor | 聊天 | `-cc` / `-cc part` | 复制全部家具/进入区域复制 | 编辑就绪且子状态 None；只接受1项或精确 part 的2项。[AutoHomeItem.cs:335–344](../HomeEditorModule/AutoHomeItem.cs#L335)、[34–54](../HomeEditorModule/AutoHomeItem.cs#L34) |
| home_editor | 聊天 | `-set` | 将当前玩家位置设为区域复制固定角 | 编辑就绪且子状态 None；后续参数未校验。[AutoHomeItem.cs:345–347](../HomeEditorModule/AutoHomeItem.cs#L345) |
| home_editor | 聊天 | `-cp` / `-cp t` | 粘贴复制的家具；t 使用强制粘贴路径，跳过库存不足的部分家具 | 编辑就绪且子状态 None；实际粘贴还要求自己的家园、复制列表非空；恰好2项且 t 才启用强制标志，其余形式也走普通粘贴；进入 Pasting。[AutoHomeItem.cs:348–352](../HomeEditorModule/AutoHomeItem.cs#L348)、[238–270](../HomeEditorModule/AutoHomeItem.cs#L238)、[287–295](../HomeEditorModule/AutoHomeItem.cs#L287) |
| home_editor | 聊天 | `-sv <文件名>` / `-sv Y <文件名>` | 保存复制的家具/保存高度值 | 编辑就绪且子状态 None；恰好2/3项，Y 大写；自动加 .json，Y 格式文件名前再加 Y。[AutoHomeItem.cs:353–368](../HomeEditorModule/AutoHomeItem.cs#L353) |
| home_editor | 聊天 | `-rd <文件名>` / `-rd Y <文件名>` | 读取家具列表/高度值 | 同上，需文件可读。[AutoHomeItem.cs:369–386](../HomeEditorModule/AutoHomeItem.cs#L369) |
| home_editor | 聊天 | `-ck` | 记录存储目录及其中的文件名 | 编辑就绪且子状态 None；后续参数未校验。[AutoHomeItem.cs:387–394](../HomeEditorModule/AutoHomeItem.cs#L387) |
| home_editor | 聊天 | `-fl <玩家名>` | 设置跟随对象，进入跟随状态 | 编辑就绪且子状态 None，恰好2项，场景 players 字典中存在该名字。[AutoHomeItem.cs:395–400](../HomeEditorModule/AutoHomeItem.cs#L395) |
| home_editor | 聊天 | `-fk` | 启动 FK 模式 | 编辑就绪且子状态 None；后续参数未校验。[AutoHomeItem.cs:401–404](../HomeEditorModule/AutoHomeItem.cs#L401) |
| home_editor | 聊天 | `-cam` / `-cam on` / `-cam off` | 切换/开启/关闭分离相机 | 编辑就绪且 Fking；精确项数/小写参数。[Fksys.cs:85–90](../HomeEditorModule/Fksys.cs#L85) |
| home_editor | 聊天 | `use` | 当前为空操作（已注册分支，执行体注释） | 编辑就绪且 Fking；不能描述为放置全部家具。[Fksys.cs:91–93](../HomeEditorModule/Fksys.cs#L91) |
| home_editor | 聊天 | `setstep <数值>` / `setrostep <数值>` | 设置移动步长/旋转步长 | 编辑就绪且 Fking；恰好2项且 float.TryParse 成功。[Fksys.cs:94–101](../HomeEditorModule/Fksys.cs#L94) |
| home_editor | 聊天 | `setbp <x> <y> <z>` | 设置 FK 基准位置 | 编辑就绪且 Fking；恰好4项且三个 float 可解析。[Fksys.cs:103–107](../HomeEditorModule/Fksys.cs#L103) |
| home_editor | 聊天 | `sq <R> <A>` / `sq` | 启用绕基准的旋转运动/退出该运动并恢复基准 | 编辑就绪且 Fking；恰好3项时分别尝试更新 R/A 并启用，即便解析失败；其他项数均退出。[Fksys.cs:108–121](../HomeEditorModule/Fksys.cs#L108) |
| home_editor | 服务动作 | `open` / `close` | Enter / Recover | open 同 ~home 前提；close 恢复已记录状态。[Entry.cs:13–17](../HomeEditorModule/Entry.cs#L13) |
| home_editor | 服务动作 | `camera-on` / `camera-off` | 开启/关闭分离相机 | on 要求编辑就绪且 Fking；off 不要求编辑/FK。[Entry.cs:18–27](../HomeEditorModule/Entry.cs#L18) |
| home_editor | 服务动作 | `flight-on` / `flight-off` | 设置自由飞行；开启时记录玩家 Y | on 要求编辑就绪且已退出 FK；off 无此限制。[Entry.cs:20–34](../HomeEditorModule/Entry.cs#L20) |

HomeEditor 使用 `Split(' ')` 且不删除空项，多空格会改变项数。None 状态下上表以外的 `-xxx` 会被入口吞掉但没有动作；Pasting/跟随状态不执行 None/FK 指令。`-end` 后附加参数会绕过 Entry 的精确匹配，再落到 AutoHomeItem 的首词 -end 分支，将子状态置 None：[AutoHomeItem.cs:407–423](../HomeEditorModule/AutoHomeItem.cs#L407)。

## bilibili_screen（BilibiliScreenModule）

ID：[分发清单](../GameMods/Mods/version.json#L57)。聊天前缀 bili 小写；子动词转小写：[ScreenRuntime.cs:100–104](../BilibiliScreenModule/ScreenRuntime.cs#L100)、[428–437](../BilibiliScreenModule/ScreenRuntime.cs#L428)。网络操作通用要求：宿主频道就绪、服务器支持屏幕操作、没有上一条未完成操作：[ScreenRuntime.cs:400–404](../BilibiliScreenModule/ScreenRuntime.cs#L400)。

| 模块ID | 输入位置 | 语法 | 功能 | 前提与实际分发证据 |
|---|---|---|---|---|
| bilibili_screen | 聊天 | `bili` | 显示控制面板 | 仅1项。[ScreenRuntime.cs:432–433](../BilibiliScreenModule/ScreenRuntime.cs#L432) |
| bilibili_screen | 聊天 | `bili create` | 在玩家前方4米、上方2米创建4米宽屏幕 | 玩家已进入世界；通用网络前提。[ScreenRuntime.cs:439–445](../BilibiliScreenModule/ScreenRuntime.cs#L439) |
| bilibili_screen | 聊天 | `bili video <BV号或视频链接> [分P]` | 选择 B 站视频及分P | 至少3项，分P若省略从链接解析；仅屏幕拥有者可用；通用网络前提。[ScreenRuntime.cs:435–450](../BilibiliScreenModule/ScreenRuntime.cs#L435) |
| bilibili_screen | 聊天 | `bili live <直播间号或链接>` | 设置共享直播源 | 至少3项；通用网络前提。此 parser 未像 video 那样做 Owner 预拦截，权限还由下游请求决定。[ScreenRuntime.cs:435–454](../BilibiliScreenModule/ScreenRuntime.cs#L435) |
| bilibili_screen | 聊天 | `bili play` / `bili pause` | 共享播放/暂停 | 拥有者，通用网络前提。[ScreenRuntime.cs:435–456](../BilibiliScreenModule/ScreenRuntime.cs#L435) |
| bilibili_screen | 聊天 | `bili seek <秒>` | 跳到指定进度 | 拥有者，秒数有限且0–86400；通用网络前提。[ScreenRuntime.cs:435–459](../BilibiliScreenModule/ScreenRuntime.cs#L435) |
| bilibili_screen | 聊天 | `bili size <宽度米>` | 调整共享屏幕宽度 | 恰好3项；拥有者；有限数0.1–100；通用网络前提。[ScreenRuntime.cs:461–463](../BilibiliScreenModule/ScreenRuntime.cs#L461)、[ScreenRuntime.Window.cs:13–18](../BilibiliScreenModule/ScreenRuntime.Window.cs#L13) |
| bilibili_screen | 聊天 | `bili remove` | 移除共享屏幕 | 拥有者，通用网络前提。[ScreenRuntime.cs:435–436](../BilibiliScreenModule/ScreenRuntime.cs#L435)、[464](../BilibiliScreenModule/ScreenRuntime.cs#L464) |
| bilibili_screen | 聊天 | `bili retry` | 本机重新解析/重连当前视频或直播 | 当前屏幕有有效媒体；直播已暂停时只提示等待拥有者恢复播放。[ScreenRuntime.cs:465–468](../BilibiliScreenModule/ScreenRuntime.cs#L465) |
| bilibili_screen | 服务动作 | `open` / `close` | 显示/隐藏控制面板 | runtime 已初始化；加载先检查新版宿主 ScreenChanged 接口。[Entry.cs:11–24](../BilibiliScreenModule/Entry.cs#L11) |

除 size 有精确项数外，大部分 bili 分支不拒绝末尾多余参数；video 只用前两个参数，live/seek 只用第一个。

## chinese_chess（ChineseChessModule）

ID：[分发清单](../GameMods/Mods/version.json#L93)。前缀及动词忽略大小写，所有分支忽略末尾多余参数；进入分发即请求显示面板：[ChessRuntime.cs:115–120](../ChineseChessModule/ChessRuntime.cs#L115)、[207–225](../ChineseChessModule/ChessRuntime.cs#L207)。

| 模块ID | 输入位置 | 语法 | 功能 | 前提与实际分发证据 |
|---|---|---|---|---|
| chinese_chess | 聊天 | `xq` / `xq status` | 显示面板并报告当前棋桌/棋局 | 无已选棋桌也能报告提示。[ChessRuntime.cs:212–225](../ChineseChessModule/ChessRuntime.cs#L212) |
| chinese_chess | 聊天 | `xq board` | 在身前放置/移动自己的棋桌并建房，房主执红 | 频道就绪、身份存在、玩家位置有效；最多32桌。[ChessRuntime.cs:228–250](../ChineseChessModule/ChessRuntime.cs#L228) |
| chinese_chess | 聊天 | `xq local` | 仅提示“已移除本地棋盘，请用 xq board” | 实际保留的提示分支，不创建本地棋盘。[ChessRuntime.cs:216](../ChineseChessModule/ChessRuntime.cs#L216) |
| chinese_chess | 聊天 | `xq join` | 请求加入当前棋桌执黑 | 已选择棋桌，频道就绪，自己未入座，黑方为空。[ChessRuntime.cs:259–268](../ChineseChessModule/ChessRuntime.cs#L259) |
| chinese_chess | 聊天 | `xq leave` | 离开棋桌；房主会移除自己的棋桌 | 已选择棋桌；执黑且在线时发送离座请求。[ChessRuntime.cs:270–282](../ChineseChessModule/ChessRuntime.cs#L270) |
| chinese_chess | 聊天 | `xq reset` | 重置当前棋局 | 已选棋桌；联网棋桌仅房主且频道就绪。[ChessRuntime.cs:284–289](../ChineseChessModule/ChessRuntime.cs#L284) |
| chinese_chess | 聊天 | `xq resign` | 当前执棋方认输 | 已选棋桌、对局未结束、频道就绪；旁观者不可认输。[ChessRuntime.cs:291–299](../ChineseChessModule/ChessRuntime.cs#L291) |
| chinese_chess | 服务动作 | `open` / `close` | 显示/隐藏象棋面板 | display 实例存在。[Entry.cs:14–19](../ChineseChessModule/Entry.cs#L14) |

## draw_guess（DrawGuessModule）

ID：[分发清单](../GameMods/Mods/version.json#L66)。聊天只接受精确 paint 或 dg / dg 空格前缀；首词小写，dg 子动词转小写：[MainLogic.cs:55–59](../DrawGuessModule/MainLogic.cs#L55)、[134–145](../DrawGuessModule/MainLogic.cs#L134)。包括 UI 内部也调用的 parser 分支，不把 GameCommand 或 WireEnvelope 的其他字段当作命令。

| 模块ID | 输入位置 | 语法 | 功能 | 前提与实际分发证据 |
|---|---|---|---|---|
| draw_guess | 聊天 | `paint` / `dg` | 打开绘画面板 | 模块已初始化。[MainLogic.cs:140–143](../DrawGuessModule/MainLogic.cs#L140) |
| draw_guess | 聊天 | `dg hide` | 隐藏面板 | 无额外前提。[MainLogic.cs:145](../DrawGuessModule/MainLogic.cs#L145) |
| draw_guess | 聊天 | `dg mode guess` / `dg mode free` | 切换你画我猜/自由绘画；离开旧房间并重置展示 | 恰好3项；模式名内部转小写；连接/房间请求忙时不可切换。[MainLogic.cs:146–150](../DrawGuessModule/MainLogic.cs#L146)、[FreePaintingRuntime.cs:42–59](../DrawGuessModule/FreePaintingRuntime.cs#L42) |
| draw_guess | 聊天 | `dg save [名称，可含空格]` | 保存本地 PNG 画作 | 仅自由绘画，画布未在同步。[MainLogic.cs:151–155](../DrawGuessModule/MainLogic.cs#L151) |
| draw_guess | 聊天／UI内部同分发 | `dg boardselect <owner> [expectedInstance]` / `dg boardjoin <owner> [expectedInstance]` | 选择普通画架/加入绑定的游戏房间；两者同义 | 合计3/4项；画架属于当前频道；若提供实例必须一致；其他房间中需先退出；看别人普通画架只读。[MainLogic.cs:157](../DrawGuessModule/MainLogic.cs#L157)、[BoardRuntime.cs:77–95](../DrawGuessModule/BoardRuntime.cs#L77) |
| draw_guess | 聊天 | `dg status` | 输出房间/画架状态 | 无额外前提。[MainLogic.cs:158](../DrawGuessModule/MainLogic.cs#L158) |
| draw_guess | 聊天 | `dg board` | 创建/移动自己的频道画架 | 已连接且频道就绪、玩家位置可用；未在房间会转自由绘画。[MainLogic.cs:159–162](../DrawGuessModule/MainLogic.cs#L159)、[BoardRuntime.cs:62–75](../DrawGuessModule/BoardRuntime.cs#L62) |
| draw_guess | 聊天 | `dg connect` / `dg connect public` / `dg connect local` / `dg connect <地址> <端口>` | 复用宿主网络连接；默认宿主当前地址，或公共/本机默认地址 | 无当前房间、请求未忙、角色名有效；端口1–65535。parser 还接受第5项但完全不使用，不能当作可设置昵称；昵称取角色名。[MainLogic.cs:163–174](../DrawGuessModule/MainLogic.cs#L163)、[222–237](../DrawGuessModule/MainLogic.cs#L222) |
| draw_guess | 聊天 | `dg host <房间>` | 创建游戏房间并绑定自己的画架 | 恰好3项；guess 模式，已连接、频道同步、无当前房间、已放自己画架；房间不能以 free. 开头。[MainLogic.cs:175–178](../DrawGuessModule/MainLogic.cs#L175)、[247–267](../DrawGuessModule/MainLogic.cs#L247) |
| draw_guess | 聊天 | `dg join <房间> [房主昵称]` | 加入当前频道已绑定画架的游戏房间 | 3/4项；guess 模式，已连接、频道就绪且无当前房间；匹配画架存在，多同名房间需指定/点击画架。[MainLogic.cs:175–178](../DrawGuessModule/MainLogic.cs#L175)、[247–267](../DrawGuessModule/MainLogic.cs#L247) |
| draw_guess | 聊天 | `dg leave` | 离开当前房间 | 可直接调用。[MainLogic.cs:180](../DrawGuessModule/MainLogic.cs#L180) |
| draw_guess | 聊天 | `dg close` | 房主关闭/离开房间 | 必须房主；先于 switch 返回，后面的 case close 不可达，真实行为是 LeaveRoom。[MainLogic.cs:181–185](../DrawGuessModule/MainLogic.cs#L181) |
| draw_guess | 聊天 | `dg sync` | 请求/重放画布同步 | guess 模式需连接并进房；free 模式允许本地同步。[MainLogic.cs:186–188](../DrawGuessModule/MainLogic.cs#L186)、[FreePaintingRuntime.cs:68–71](../DrawGuessModule/FreePaintingRuntime.cs#L68) |
| draw_guess | 聊天 | `dg start [每人轮数] [每轮秒数]` | 开始你画我猜 | guess 模式且房主；最多4项；权威逻辑要求大厅/已结束、至少2人、轮数1–3、每轮30–180秒。[MainLogic.cs:186–196](../DrawGuessModule/MainLogic.cs#L186)、[AuthoritativeGame.cs:175–179](../DrawGuessModule/Core/AuthoritativeGame.cs#L175) |
| draw_guess | 聊天 | `dg next` | 房主跳过当前轮/推进下一轮 | 恰好2项，guess 已入房；房主与轮次/阶段验证。[MainLogic.cs:198–200](../DrawGuessModule/MainLogic.cs#L198)、[AuthoritativeGame.cs:124–132](../DrawGuessModule/Core/AuthoritativeGame.cs#L124) |
| draw_guess | 聊天／UI内部同分发 | `dg word <题目，可含空格>` | 当前画手提交题目 | guess 已入房，choosing 阶段且当前画手；题目去首尾空白后1–16字符且无控制字符。[MainLogic.cs:201–203](../DrawGuessModule/MainLogic.cs#L201)、[AuthoritativeGame.cs:228–240](../DrawGuessModule/Core/AuthoritativeGame.cs#L228) |
| draw_guess | 聊天 | `dg guess <答案，可含空格>` | 猜词 | guess 已入房、playing 阶段、非画手且未猜中；答案最多64字符，无控制字符；至少间隔0.3秒且5秒最多3次。[MainLogic.cs:201–203](../DrawGuessModule/MainLogic.cs#L201)、[AuthoritativeGame.cs:244–255](../DrawGuessModule/Core/AuthoritativeGame.cs#L244) |
| draw_guess | 聊天／UI内部同分发 | `dg draw <tool> <x1> <y1> <x2> <y2> <色值> <size> <stroke>` | 提交绘画操作；色值缺 # 会补上；stroke 变化标记新笔画 | 恰好10项；坐标/size 为 int，stroke 为 long。guess 已入房且当前画手、playing 阶段；tool 为 line/fill/clear/undo，坐标0–511、size1–32、色值在调色板内。free 另支持 brush，可离线绘画，受自身画架权限保护。[MainLogic.cs:186–214](../DrawGuessModule/MainLogic.cs#L186)、[AuthoritativeGame.cs:265–278](../DrawGuessModule/Core/AuthoritativeGame.cs#L265)、[SharedCanvas.cs:122–133](../DrawGuessModule/Core/SharedCanvas.cs#L122) |
| draw_guess | 服务动作 | `open` / `close` | 显示/隐藏绘画面板 | logic 存在；加载检查新版宿主 BroadcastBoardAsync/BoardMessageReceived。[Entry.cs:14–25](../DrawGuessModule/Entry.cs#L14) |

## map_hot_update（MapHotUpdateModule）

ID：[分发清单](../GameMods/Mods/version.json#L48)。聊天按所有空白拆分，前缀 ~map 和动词忽略大小写，必须恰好2项，否则只输出帮助：[Entry.cs:103–118](../MapHotUpdateModule/Entry.cs#L103)。

| 模块ID | 输入位置 | 语法 | 功能 | 前提与实际分发证据 |
|---|---|---|---|---|
| map_hot_update | 聊天 | `~map replace` | 后台准备、校验、加载/替换地图 | runtime 就绪，未在加载，有本地清单和地图包，目标场景已加载；如配置 SHA256 则需校验通过。[Entry.cs:26–29](../MapHotUpdateModule/Entry.cs#L26)、[MapImportRuntime.cs:196–219](../MapHotUpdateModule/MapImportRuntime.cs#L196) |
| map_hot_update | 聊天 | `~map status` | 输出地图模块状态 | runtime 就绪。[Entry.cs:30–32](../MapHotUpdateModule/Entry.cs#L30) |
| map_hot_update | 聊天 | `~map hide` | 隐藏清单匹配的旧场景及非人物NPC | 未在加载，有可读清单，目标场景已加载。[Entry.cs:33–35](../MapHotUpdateModule/Entry.cs#L33)、[MapImportRuntime.cs:360–367](../MapHotUpdateModule/MapImportRuntime.cs#L360) |
| map_hot_update | 聊天 | `~map inspect` | 输出场景/可见性诊断并写诊断报告 | runtime 就绪。[Entry.cs:36–38](../MapHotUpdateModule/Entry.cs#L36)、[MapImportRuntime.cs:36–87](../MapHotUpdateModule/MapImportRuntime.cs#L36) |
| map_hot_update | 聊天 | `~map render` | 修正城市渲染层和材质 | 目标场景已加载、地图已加载，有屏幕渲染相机及可用几何层。[Entry.cs:39–41](../MapHotUpdateModule/Entry.cs#L39)、[MapImportRuntime.cs:90–106](../MapHotUpdateModule/MapImportRuntime.cs#L90) |
| map_hot_update | 聊天 | `~map goto` | 移动玩家到地图出生锚点上方1米 | 目标场景已加载、地图已加载、出生锚点及本地玩家存在。[Entry.cs:42–44](../MapHotUpdateModule/Entry.cs#L42)、[MapImportRuntime.cs:125–135](../MapHotUpdateModule/MapImportRuntime.cs#L125) |
| map_hot_update | 服务动作 | `map-load` | 同 replace，开始地图加载/替换 | 同 ~map replace。[Entry.cs:61–67](../MapHotUpdateModule/Entry.cs#L61) |
| map_hot_update | 服务动作 | `map-rollback` | 正在加载时清准备状态，否则卸载当前地图并恢复旧地形 | runtime 存在；没有对应 ~map rollback 聊天分支。[Entry.cs:65](../MapHotUpdateModule/Entry.cs#L65)、[MapImportRuntime.cs:222–228](../MapHotUpdateModule/MapImportRuntime.cs#L222) |
| map_hot_update | 服务动作 | `map-status` | 向 MelonLogger 输出状态，runtime 空时 not_loaded | 模块动作可解析。[Entry.cs:66](../MapHotUpdateModule/Entry.cs#L66) |

## 其他独立模块

| 模块ID | 输入位置 | 语法 | 功能 | 前提与实际分发证据 |
|---|---|---|---|---|
| game_optimizer | 服务动作 | `open` / `close` | 显示/隐藏性能面板 | panel 已创建；当前分发清单 enabled=false，须先启用并加载。[Entry.cs:62–80](../GameOptimizerModule/Entry.cs#L62)、[分发清单:21–26](../GameMods/Mods/version.json#L21) |
| game_optimizer | 服务动作 | `details` | 切换性能面板详细视图 | panel 已创建；未找到注册的用户控制台/聊天命令。[Entry.cs:62–68](../GameOptimizerModule/Entry.cs#L62) |
| memorial_placement | 聊天 | `~memorial status` | 报告模块运行状态 | 本角色；runtime/entry 已加载；前缀/动词忽略大小写，按所有空白拆分且恰好2项。[Entry.cs:43–49](../MemorialPlacementModule/Entry.cs#L43)、[59–71](../MemorialPlacementModule/Entry.cs#L59) |
| memorial_placement | 聊天 | `~memorial reload` | 重新开始下载配置并校验资源 | 同上；不公开 IServiceProvider 动作。[Entry.cs:12–18](../MemorialPlacementModule/Entry.cs#L12)、[43–49](../MemorialPlacementModule/Entry.cs#L43) |
| chat_guard | 无用户命令／无服务动作 | — | 后台聊天/远端技能防护；通过配置文件热读取 | Entry 仅 ILogic，加载配置和补丁、每2秒检查配置；不能把 Diagnostics 方法当作控制台命令。[Entry.cs:13–29](../ChatGuardModule/Entry.cs#L13)、[31–58](../ChatGuardModule/Entry.cs#L31)、[91–95](../ChatGuardModule/Entry.cs#L91) |
| emoji | 无用户命令／无服务动作 | — | 运行自定义表情 UI/传输 | Entry 仅 ILogic；未注册用户聊天/控制台 parser；EMOJIPRIVATE 是网络协议命令，非用户输入命令。[Entry.cs:5–20](../EmojiModule/Entry.cs#L5)、[EmojiPrivateTransport.cs:7–21](../EmojiModule/EmojiPrivateTransport.cs#L7) |

以上每个服务动作均可显式组成控制台调用，例如 `ofcatalog module home_editor camera-on`、`ofcatalog module local_home close`、`ofcatalog module game_optimizer details`、`ofcatalog module map_hot_update map-rollback`。`ofcatalog modules` 可用于检查运行时真正加载的模块动作。协议中的 chess move、绘画 snapshot/chunk/syncbegin、SCREEN、EMOJIPRIVATE 等不单列为用户指令；只有实际聊天 parser 允许的 `dg draw` 等才计入。
