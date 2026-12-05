# mod/ 宿主命令只读审计

范围：仅当前仓库 `mod/` 宿主实现（MsgUI、Tips、TipMsgCore、A_maintool、tool、相关宿主状态游戏与 NetCommands）。未进入 Logic、独立模块、private-server 或服务端实现。本文只改动本独占中间文档，未修改源码。以下是静态代码可达性审计，未连接游戏实测。来源均是当前源码行号，链接相对仓库根目录。

## 入口、前缀和权限结论

| 用户入口/规则 | 实际路径与语义 | 来源 |
|---|---|---|
| 打开本地控制台 | 左 Alt + 主键盘 9；不是 F9。宿主先在游戏界面找到技能按钮完成 init，之后才调用 MsgUI.OnUpdate | [MsgUI.cs:32–49](../mod/MsgUI.cs#L32-L49)、[Program.cs:69–88](../mod/Program.cs#L69-L88) |
| 本地提交 | 输入框 onEndEdit 绑定 OnCommandSubmit；非空原文先用本人的昵称调用 `command`，再调用 `updatecommand`，然后解析控制台注册命令 | [MsgUI.cs:219](../mod/MsgUI.cs#L219)、[MsgUI.cs:331–347](../mod/MsgUI.cs#L331-L347) |
| **本地输入不自动加 `~`，不自动发游戏聊天** | `tp 1 2 3` 原样进入 A_maintool；`~tp 1 2 3` 不匹配宿主 tp。`~emo` 等状态词必须自己输入 `~`。`sendComd` API 同样只是本地两阶段分发 | [MsgUI.cs:335–336](../mod/MsgUI.cs#L335-L336)、[TipMsgCore.cs:167–174](../mod/TipMsgCore.cs#L167-L174)、[TipMsgCore.cs:338–341](../mod/TipMsgCore.cs#L338-L341) |
| 游戏聊天接收 | 只轮询游戏 `Current` 频道，消息数变化时仅消费最后一条，不遍历新增批次。仅在活动场景名为 `Home_Day_001_Modify` 且已取得 mainplayer 时运行；聊天窗口/ChatModel 尚未初始化则不轮询 | [TipMsgCore.cs:113–149](../mod/TipMsgCore.cs#L113-L149) |
| 普通宿主命令权限 | A_maintool 的所有文字命令仅 `name == mainplayername` 执行；本地输入天然使用本人的名字，因此可用。游戏聊天里只有本人发的普通命令可执行；这些命令不受 Stute=None 限制 | [TipMsgCore.cs:167–174](../mod/TipMsgCore.cs#L167-L174) |
| `~` 状态词入口 | 外层要求首字符 `~` 且 Stute=None；大多数状态词仅本人，bot 开启时的部分词允许当前聊天频道其他人触发。没有统一“去掉 ~ 再执行普通命令”的宿主逻辑 | [TipMsgCore.cs:174–212](../mod/TipMsgCore.cs#L174-L212) |
| 命令大小写/空格 | help/clear/print 名称 ToLower，按空格分割且移除空项；A_maintool 与 EmotionTool 按 `Split(' ')` 保留空项且大小写敏感；状态词完整字符串相等。建议命令和参数间只用单个半角空格，不支持带空格昵称或引号转义 | [MsgUI.cs:339–347](../mod/MsgUI.cs#L339-L347)、[A_maintool.cs:56–59](../mod/tool/A_maintool.cs#L56-L59)、[EmotionTool.cs:181–189](../mod/tool/EmotionTool.cs#L181-L189) |
| 真正发到游戏聊天 | 显式 `chat ...` 调 sendchat→SendMessageData；宿主状态提示 Send/OK/ERR 也会发到 Current，文本加 `msg:` 前缀。普通本地输入本身不会发聊天，但执行结果可以产生聊天消息 | [A_maintool.cs:258–294](../mod/tool/A_maintool.cs#L258-L294)、[TipMsgCore.cs:308–337](../mod/TipMsgCore.cs#L308-L337)、[TipMsgCore.cs:343–357](../mod/TipMsgCore.cs#L343-L357) |
| 网络聊天与游戏聊天区别 | `# 文本` 转 NetChater.Send→已挂接业务后端；不是游戏 Current。网络收到的消息在宿主 OnChatMessage 仅日志输出，不再调用 command，不能据此当作远程控制命令入口 | [A_maintool.cs:343–348](../mod/tool/A_maintool.cs#L343-L348)、[NetChater.cs:214–218](../mod/st/NetChater.cs#L214-L218)、[TipMsgCore.cs:361–367](../mod/TipMsgCore.cs#L361-L367) |
| 独立模块扩展边界 | updatecommand 最后触发 Tip_actions；本文只说明这个扩展点，不推断订阅者的命令语法或前缀规则 | [TipMsgCore.cs:158–165](../mod/TipMsgCore.cs#L158-L165) |

## 本地控制台内置命令

仅在本地 MsgUI 注册表中执行，不会因在游戏聊天发送相同文本而执行注册回调。注册命令之前仍然会先经过上述宿主两阶段分发。

| 语法 | 功能/前提/边界 | 来源 |
|---|---|---|
| `help` | 输出当前注册命令名称和 Tips.a 中的说明。**Tips 不是可用性清单**，包含家园迁移命令、无实现命令及错误文件名 | [MsgUI.cs:35–37](../mod/MsgUI.cs#L35-L37)、[MsgUI.cs:367–378](../mod/MsgUI.cs#L367-L378)、[Tips.cs:13–60](../mod/st/Tips.cs#L13-L60) |
| `print [任意文本...]` | 参数按空格重新连接后写本地控制台日志 | [MsgUI.cs:386–389](../mod/MsgUI.cs#L386-L389) |
| `clear` | 注册存在但函数体只有注释，**当前不清屏**，不能列为有效清屏功能 | [MsgUI.cs:380–384](../mod/MsgUI.cs#L380-L384) |

## 本人普通命令（本地原样输入 / 本人游戏 Current 聊天原文）

通用前提：宿主已取得本人的角色与游戏系统引用；聊天入口还受上述场景和聊天初始化条件约束。除单独说明外，语法下的词和子命令大小写敏感，不加 `~`。

| 语法 | 功能与参数 | 必要前提/实际边界 | 来源 |
|---|---|---|---|
| `tp <x> <y> <z>` | 3 个 float 世界坐标；设置角色位置和宿主 Y 高度 | 无合法数值则 ERR；参数数目必须 4 段 | [A_maintool.cs:80–90](../mod/tool/A_maintool.cs#L80-L90) |
| `tp <昵称或序号>` | 整数先当玩家字典枚举序号，范围 0…Count−1；非整数按昵称查找 | players 中须有目标；纯数字昵称会先被解释成序号；名单随角色发现更新，无独立“列出序号”命令 | [A_maintool.cs:91–120](../mod/tool/A_maintool.cs#L91-L120)、[TipMsgCore.cs:70–94](../mod/TipMsgCore.cs#L70-L94) |
| `f [速度]` | 无参数切换升高；有 float 参数直接开启并设速度，可为负。默认 0.5 | 记录当前 Y；逐帧 Y += speed×deltaTime；Esc 关闭。不是无人机自由飞行命令 | [A_maintool.cs:19–30](../mod/tool/A_maintool.cs#L19-L30)、[A_maintool.cs:122–134](../mod/tool/A_maintool.cs#L122-L134) |
| `r <x> <y> <z>`；`r` | 指定 3 个 float 欧拉角，持续锁定角色旋转；裸 `r` 关闭已有锁定 | 执行任意 r 先撤销 rr，只有 3 个合法值才重新开启；Esc 关闭 | [A_maintool.cs:32–35](../mod/tool/A_maintool.cs#L32-L35)、[A_maintool.cs:135–145](../mod/tool/A_maintool.cs#L135-L145) |
| `rt <整数>` | 1 开启、其他整数关闭 useReturn | 默认 true；开启时每帧将 StandGroundPosition 设为角色当前位置。不是传送返回某个记录点 | [A_maintool.cs:21–38](../mod/tool/A_maintool.cs#L21-L38)、[A_maintool.cs:249–257](../mod/tool/A_maintool.cs#L249-L257) |
| `look <1或2或3>` | 1 FirstCamera；2 Cross；3 Fixed | 1 还设 FollowMoveSmooth=30、关闭角色淡出；其他可解析整数设 5 和开启淡出，但非 2/3 不切相机模式 | [A_maintool.cs:215–237](../mod/tool/A_maintool.cs#L215-L237) |
| `look fov <float>` | 设置游戏相机 FOV | 直接调用 SetFOV，宿主不校验范围 | [A_maintool.cs:238–247](../mod/tool/A_maintool.cs#L238-L247) |
| `dcmx [昵称]` | 无参数：将本人位置/旋转归零，导出本人第 0 子物体，名 mx；有昵称：目标角色位置/旋转归零、输出名 mx_昵称 | **带昵称仍把本人模型传给 ExportToOBJ**，不能准确描述为导出目标模型。需有玩家与模型根；LOD=0、导纹理=true，目录“导出模型/” | [A_maintool.cs:62–78](../mod/tool/A_maintool.cs#L62-L78)、[ConstMsg.cs:11–12](../mod/tool/ConstMsg.cs#L11-L12)、[ModelExporter.cs:37–53](../mod/tool/ModelExporter.cs#L37-L53) |
| `put <x> <y> <z> <ry>` | 指定位置与 Y 轴角度放下手持家具 | 须有 IHomeSystem.sys、detectInfo 及手持物；每个解析失败参数保留 0，非整体拒绝 | [A_maintool.cs:162–178](../mod/tool/A_maintool.cs#L162-L178) |
| `gp cl_list` | 把 allFurnitures 当前值追加到 tempitems，再清空该字典 | 家园系统必须存在；追加前不清 tempitems，重复使用会累积 | [A_maintool.cs:183–194](../mod/tool/A_maintool.cs#L183-L194) |
| `gp cl_all` | Destroy 缓存家具 GameObject 并清空 tempitems | 操作的是 cl_list 缓存，不是遍历当前场景全部家具 | [A_maintool.cs:195–204](../mod/tool/A_maintool.cs#L195-L204) |
| `gp reput` | 协程遍历缓存，拾起后按原位置/旋转重新放下，每阶段间隔 0.6 秒 | 需有效家园系统与非空缓存；跳过已销毁项目。Tips“需要先放一个物品”只是提示，代码实际使用 detectInfo.gridId | [A_maintool.cs:205–208](../mod/tool/A_maintool.cs#L205-L208)、[A_maintool.cs:358–430](../mod/tool/A_maintool.cs#L358-L430) |
| `gp stop` | 置 gpstop=true，请求停止 reput | 下一次遍历项开头检查并复位；不立即中断当前项；无运行任务时会留标记给后续任务 | [A_maintool.cs:209–212](../mod/tool/A_maintool.cs#L209-L212)、[A_maintool.cs:376–383](../mod/tool/A_maintool.cs#L376-L383) |
| `chat <单段文本> [频道整数]` | 调游戏聊天 SendMessageData(text,0,频道)；不写频道默认为 Current | 只允许总长 2 或 3 段，不支持文本内空格/引号；频道直接强制转换 eChatChannelType，宿主未校验枚举有效值；聊天系统未就绪则仅日志 | [A_maintool.cs:258–294](../mod/tool/A_maintool.cs#L258-L294)、[TipMsgCore.cs:343–357](../mod/TipMsgCore.cs#L343-L357) |
| `chat !<整数ID> [频道整数]` | 发送空正文和指定 ID（表情/预定义聊天 ID）；`!` 是 chat 参数前缀 | 使用 TrimStart('!')，可移除连续前导 !；需要 int；不写频道为 Current | [A_maintool.cs:261–285](../mod/tool/A_maintool.cs#L261-L285) |
| `by` | 收集本人及 players 中的 [Player] 变换，切换 JellyScaleAnimator 循环/停止 | 仅无参数执行；是否重建目标列表依据动画器目标数与 players.Count 比较 | [A_maintool.cs:296–332](../mod/tool/A_maintool.cs#L296-L332) |
| `wave` | OceanCreator 活跃则销毁海洋，否则在本人位置创建 | 未限制额外参数；只依据 IsActive 切换 | [A_maintool.cs:333–342](../mod/tool/A_maintool.cs#L333-L342) |
| `ai set <单段提示词>` | 清除历史并设置 AI system message | 必须总共 3 段；多词提示不支持；仅修改 provider 门面，未加载 provider 时缓存请求，不能据此断言 AI 问答已可用 | [A_maintool.cs:146–160](../mod/tool/A_maintool.cs#L146-L160)、[AI.cs:113–133](../mod/st/AI.cs#L113-L133) |
| `update` | 异步调用 CheckAndUpdateAllAsync 并立刻 OK | 此处只审计宿主触发点，不审计 Logic/模块内部更新实现；OK 不代表异步操作已完成 | [A_maintool.cs:349–352](../mod/tool/A_maintool.cs#L349-L352) |

### 宿主网络命令门面（实际网络业务依赖已挂接后端）

以下仍是可达的宿主输入解析入口，但连接/发送实际委托 IBusinessNetworkBackend。无 backend 时 ConnectAsync 仅记住连接意图并返回完成任务，Send 则日志“业务模块尚未就绪”；不能把它描述成宿主独立完成网络通信。没有审计后端内部语法。

| 语法 | 功能/参数/前提 | 来源 |
|---|---|---|
| `net` | 已连接或正在连接则打印状态；否则按当前 Host/Port 和本人昵称连接 | [A_maintool.cs:343–345](../mod/tool/A_maintool.cs#L343-L345)、[NetCommands.cs:13–22](../mod/st/NetCommands.cs#L13-L22) |
| `net status` | 状态显示连接中/未连接/昵称/频道准备情况 | [NetCommands.cs:9–10](../mod/st/NetCommands.cs#L9-L10)、[NetCommands.cs:23–24](../mod/st/NetCommands.cs#L23-L24) |
| `net disconnect` | 取消连接意图并调用后端断开 | [NetCommands.cs:25](../mod/st/NetCommands.cs#L25)、[NetChater.cs:200–205](../mod/st/NetChater.cs#L200-L205) |
| `net reconnect` | 先断开，再按当前 Host/Port 和本人昵称连接 | [NetCommands.cs:26–29](../mod/st/NetCommands.cs#L26-L29) |
| `net public` | 使用宿主预设 PublicHost/PublicPort 和本人昵称连接 | [NetCommands.cs:30](../mod/st/NetCommands.cs#L30)、[NetChater.cs:15–16](../mod/st/NetChater.cs#L15-L16) |
| `net local` | 连接 127.0.0.1:9000；仅审计客户端入口，不审计本地服务器 | [NetCommands.cs:31](../mod/st/NetCommands.cs#L31) |
| `net connect [主机[:端口]]` | 无地址用当前 Host/Port；显式地址经 ParseEndpoint；允许 tcp://，IPv6 写 `[地址]:端口`，不允许账号、非根路径、query、fragment；端口 1–65535；省略端口时预设公网主机用 PublicPort，其他用 9000 | [NetCommands.cs:32–37](../mod/st/NetCommands.cs#L32-L37)、[NetCommands.cs:49–61](../mod/st/NetCommands.cs#L49-L61) |
| `net <含点或冒号的地址>` | 兼容旧简写；同样使用 ParseEndpoint；裸 localhost 必须写 `net connect localhost` 或加端口 | [NetCommands.cs:39–45](../mod/st/NetCommands.cs#L39-L45) |
| `# <文本...>` | 向业务网络聊天发送；**必须把 # 作为单独首 token**，`#hello` 无匹配；TrimStart('#') 只移除 #，留下其后的空格 | [A_maintool.cs:58–59](../mod/tool/A_maintool.cs#L58-L59)、[A_maintool.cs:346–348](../mod/tool/A_maintool.cs#L346-L348)、[NetChater.cs:214–218](../mod/st/NetChater.cs#L214-L218) |

net 的 verb 用 ToLowerInvariant，连接参数的空 token 在 A_maintool 转交前会过滤。连接要求有效端口及非空昵称；Host/Port/BaseNick 会在宿主记录以便后端替换后恢复连接意图。[NetCommands.cs:23](../mod/st/NetCommands.cs#L23)、[A_maintool.cs:344](../mod/tool/A_maintool.cs#L344)、[NetChater.cs:185–198](../mod/st/NetChater.cs#L185-L198)。

## `~` 状态指令与游戏聊天交互

以下所有进入状态的 `~` 词要求 Stute=None（`~stop` 例外）。本地输入也能触发本人允许的词，无需先真实发送聊天。usebot 初始 false。

| 语法 | 谁能触发/前提 | 功能与边界 | 来源 |
|---|---|---|---|
| `~bot` | 本人，None | 开启 usebot，允许当前频道用户使用 bot 分支词；不进入新的 Stute | [TipMsgCore.cs:49–50](../mod/TipMsgCore.cs#L49-L50)、[TipMsgCore.cs:174–208](../mod/TipMsgCore.cs#L174-L208) |
| `~nobot` | 本人，None | 关闭 usebot；若已进入游戏/emo，需要先 ~stop 回 None，不能直接在非 None 退出 bot | [TipMsgCore.cs:174](../mod/TipMsgCore.cs#L174)、[TipMsgCore.cs:208–209](../mod/TipMsgCore.cs#L208-L209) |
| `~help` | usebot=true，任何名字，None | 向游戏 Current 发固定帮助，只列 ~help / ~五子棋 / ~boom；不同于本地 help | [TipMsgCore.cs:176–185](../mod/TipMsgCore.cs#L176-L185) |
| `~this` | usebot=true，任何名字，None；players 中有该名字 | 将宿主本人移到发言者 players[name].position；未判不存在键 | [TipMsgCore.cs:195](../mod/TipMsgCore.cs#L195) |
| `~boom` | usebot=true，任何名字，None | 随机数 0…999；进入建队状态，提示 114/0721 | [TipMsgCore.cs:194](../mod/TipMsgCore.cs#L194)、[TipMsgCore.cs:238–245](../mod/TipMsgCore.cs#L238-L245)、[Game_Boom.cs:12–17](../mod/Game_Boom.cs#L12-L17) |
| `114` | Boomsta0 且队伍为空，任何名字 | 创建队伍并成为队长，提示 514 加入 | [Game_Boom.cs:20–27](../mod/Game_Boom.cs#L20-L27) |
| `514` | Boomsta0 且已有队伍 | 加入队伍；同名重复拒绝 | [Game_Boom.cs:30–42](../mod/Game_Boom.cs#L30-L42) |
| `0721` | Boomsta0，已有队伍，仅队长（第一个队员） | 开始猜数字，切 Booming | [Game_Boom.cs:44–50](../mod/Game_Boom.cs#L44-L50) |
| `<整数>` | Booming，已加入且轮到该名字 | 猜中结束；否则必须在当前开区间 (min,max) 内，更新范围；越界回退轮次；不在队伍者不处理 | [Game_Boom.cs:56–90](../mod/Game_Boom.cs#L56-L90) |
| `~五子棋` | usebot=true，任何名字，None | 切 Qizi5sta，提示 111 加入；真正开局需要下述家园网格与家具系统 | [TipMsgCore.cs:187–192](../mod/TipMsgCore.cs#L187-L192) |
| `111` | Qizi5sta，任何名字 | 先黑后白，第 2 次加入自动开局；没有同名去重，同一名字可占两席 | [TipMsgCore.cs:216–225](../mod/TipMsgCore.cs#L216-L225)、[Game_Qizi5.cs:361–365](../mod/Game_Qizi5.cs#L361-L365) |
| `0` | Qizi5ing，轮到的黑/白玩家 | 以发言者角色当前位置换算 15×15 棋格落子，**不是输入 x y**。宿主本人被移动到对应格并操作家园棋子家具。要求已存在 PlacementGrid_9999(Clone)/Grid_1、players 中有玩家、相关 UIHomeSystem 与棋子家具可选 | [Game_Qizi5.cs:253–264](../mod/Game_Qizi5.cs#L253-L264)、[Game_Qizi5.cs:266–325](../mod/Game_Qizi5.cs#L266-L325)、[Game_Qizi5.cs:175–182](../mod/Game_Qizi5.cs#L175-L182) |
| `over` | Qizi5ing，黑或白玩家 | 结束并启动清盘协程，回收 stacount 后新增家具；正常清盘完成回 None | [Game_Qizi5.cs:271](../mod/Game_Qizi5.cs#L271)、[Game_Qizi5.cs:355–359](../mod/Game_Qizi5.cs#L355-L359)、[Game_Qizi5.cs:92–153](../mod/Game_Qizi5.cs#L92-L153) |
| `~setQiPan` | 本人，None；家园放置网格和至少一件可识别家具 | 立即初始化网格/已有家具位置与缩放，再进入逐帧 15×15 交替铺棋盘；使用 5040014/5040007，每阶段 1.5 秒，完成回 None | [TipMsgCore.cs:199](../mod/TipMsgCore.cs#L199)、[TipMsgCore.cs:233–237](../mod/TipMsgCore.cs#L233-L237)、[Game_Qizi5.cs:28–44](../mod/Game_Qizi5.cs#L28-L44)、[Game_Qizi5.cs:58–88](../mod/Game_Qizi5.cs#L58-L88) |
| `~emo` | 本人，None | 进入 EmotionTool 模式，后续 - 命令/数字键生效，详见下表 | [TipMsgCore.cs:204–207](../mod/TipMsgCore.cs#L204-L207)、[TipMsgCore.cs:158–164](../mod/TipMsgCore.cs#L158-L164) |
| `~stop` | 任何 Stute；本人或 usebot=true 时任何名字 | 只把 Stute 设 None，**不关闭 usebot、不清 f/r/m、不显式 StopPlaying 协程、不取消已运行清盘/其他协程** | [TipMsgCore.cs:252–258](../mod/TipMsgCore.cs#L252-L258) |

## EmotionTool 模式指令（宿主仍执行）

前提：先本人 `~emo`，之后以本人名字提交以下原文；别人的消息会被替换为 `0`，不能执行文字动作命令。默认组 1、loop=false、默认间隔 0.9 秒、默认动作 3385。参数使用半角空格，大小写敏感。本文没有把独立模块可能存在的相似指令算入。

| 语法 | 功能/参数限制/实际边界 | 来源 |
|---|---|---|
| `-select <1…8>` | 切换当前编辑组；至少 2 段，额外参数未拒绝 | [EmotionTool.cs:191–209](../mod/tool/EmotionTool.cs#L191-L209) |
| `-set <id> [time] ...` | 追加当前组动作。id=int，若紧随 token 可解析 float，则**必被吃为该动作间隔**；因此 `-set 1 2 3 4` 是动作1间隔2、动作3间隔4，并非4个动作。间隔≤0 播放时用默认值；非法 ID 仅警告仍添加 | [EmotionTool.cs:211–253](../mod/tool/EmotionTool.cs#L211-L253)、[EmotionTool.cs:122–124](../mod/tool/EmotionTool.cs#L122-L124) |
| `-settime <id> <float>` | 修改当前组第一个同 ID 动作间隔；当前组和动作须存在 | [EmotionTool.cs:255–286](../mod/tool/EmotionTool.cs#L255-L286) |
| `-remove <id>` | 删除当前组全部同 ID 项，非只删第一项 | [EmotionTool.cs:288–313](../mod/tool/EmotionTool.cs#L288-L313) |
| `-list` | 日志列当前组动作 ID 与时间，发送 OK | [EmotionTool.cs:315–327](../mod/tool/EmotionTool.cs#L315-L327) |
| `-reset` | 清空当前组；组不存在则 ERR | [EmotionTool.cs:329–339](../mod/tool/EmotionTool.cs#L329-L339) |
| `-loop <0/1/on/off/true/false>` | 设置循环；参数转小写，支持 ON 等 | [EmotionTool.cs:341–363](../mod/tool/EmotionTool.cs#L341-L363) |
| `-time <float秒>` | 设置默认间隔，最小钳制 0.1 | [EmotionTool.cs:365–384](../mod/tool/EmotionTool.cs#L365-L384) |
| `-setdefault <int动作ID>` | 设置空组触发时播放的默认动作 | [EmotionTool.cs:386–404](../mod/tool/EmotionTool.cs#L386-L404) |
| `-sv` | 保存全部组、默认间隔、loop、默认 ID，路径为 `mod储存数据/emotion动作配置.json`，不是 Tips 写的 emotion_groups.json；不支持文件名参数选择路径 | [EmotionTool.cs:55–61](../mod/tool/EmotionTool.cs#L55-L61)、[EmotionTool.cs:406–409](../mod/tool/EmotionTool.cs#L406-L409)、[ConstMsg.cs:11](../mod/tool/ConstMsg.cs#L11) |
| `-rd` | 从上述固定文件读入，文件不存在只日志；外层仍发送 OK | [EmotionTool.cs:64–85](../mod/tool/EmotionTool.cs#L64-L85)、[EmotionTool.cs:411–414](../mod/tool/EmotionTool.cs#L411-L414) |
| `-msg` | 日志显示组数/动作数/当前组/loop/默认间隔/默认ID/播放状态 | [EmotionTool.cs:416–422](../mod/tool/EmotionTool.cs#L416-L422) |
| `-p <int动作ID> [任意单段占位]` | 立即播放动作；2段调用 PlayEmotionAction(...,false)，3段调用 (...,true)；第三 token **不读取内容**。无效路径只警告，不播放 | [EmotionTool.cs:423–454](../mod/tool/EmotionTool.cs#L423-L454) |
| 数字键 `1…8` | 本机键盘触发对应组播放；同组正在播放则忽略，换组先停止；空组播默认动作。**聊天文本 `1` 不是播放组命令** | [EmotionTool.cs:132–164](../mod/tool/EmotionTool.cs#L132-L164)、[EmotionTool.cs:459–467](../mod/tool/EmotionTool.cs#L459-L467) |
| 数字键 `0` | 本机停止当前组播放；**聊天文本 `0` 不等价** | [EmotionTool.cs:168–177](../mod/tool/EmotionTool.cs#L168-L177)、[EmotionTool.cs:470–474](../mod/tool/EmotionTool.cs#L470-L474) |

## 不能当作可用功能列出的宿主残留、迁移路径、无入口工具

| 文本/路径 | 判定与证据 | 来源 |
|---|---|---|
| `~home`；家园 `-fk`、`-fl <名字>`、`-cc [part]`、`-set`、`-cp <0/1> [t]`、`-sv [Y] <文件名>`、`-rd [Y] <文件名>`、`-end` | **宿主已不执行这些家园编辑命令**。Tips 仍列出，但 command 没有 ~home/家园命令分发，updatecommand 不更新 HomeSeting。AutoHomeItem 仅共享船只剪贴板，明确标注编辑运行时在 HomeEditorModule，矩形复制抛异常提示使用模块 -cc。不能把帮助条目算作宿主可用功能；独立模块版本由别的审计负责。注意 emo 状态的同名 -set/-sv/-rd 是另一套仍有效指令 | [Tips.cs:31–43](../mod/st/Tips.cs#L31-L43)、[TipMsgCore.cs:158–165](../mod/TipMsgCore.cs#L158-L165)、[TipMsgCore.cs:197–212](../mod/TipMsgCore.cs#L197-L212)、[AutoHomeItem.cs:24–35](../mod/AutoHomeItem.cs#L24-L35)、[mod.csproj:2](../mod/mod.csproj#L2) |
| `~sc` → `-getmoon` / `-getbox` | ~sc 仍能把 Stute 设 Scenseing，但宿主 switch/updatecommand 无 Scenseing 处理；后两个只有 Tips 条目。**只有进入空状态的副作用，无可用场景扫描功能**；须 ~stop 恢复，不能在可用表里宣称扫描有效 | [Tips.cs:44–46](../mod/st/Tips.cs#L44-L46)、[TipMsgCore.cs:158–165](../mod/TipMsgCore.cs#L158-L165)、[TipMsgCore.cs:200–203](../mod/TipMsgCore.cs#L200-L203)、[TipMsgCore.cs:213–251](../mod/TipMsgCore.cs#L213-L251) |
| `%<AI问题>` | **不可达分支**：要求外层 msg[0]=='~'，内层又要求 msg[0]=='%'，不可能同时满足。AskAI 方法虽有实现，不能列为宿主可用聊天 AI | [TipMsgCore.cs:174–183](../mod/TipMsgCore.cs#L174-L183)、[TipMsgCore.cs:263–307](../mod/TipMsgCore.cs#L263-L307) |
| `setcd <0/1>` | Tips 明写未启用，A_maintool 无此 case。SpellTool 的 Harmony 补丁每次 TryCastActiveSpell 都 SetSpellNowCD(...,0f)，但没有对应用户命令开关 | [Tips.cs:52](../mod/st/Tips.cs#L52)、[SpellTool.cs:9–19](../mod/tool/SpellTool.cs#L9-L19)、[A_maintool.cs:59–353](../mod/tool/A_maintool.cs#L59-L353) |
| `title` | 只有 Tips“名字显示”说明，宿主分发无 case；不能列为宿主可用命令。是否由其他模块实现不在本文范围 | [Tips.cs:60](../mod/st/Tips.cs#L60)、[A_maintool.cs:59–353](../mod/tool/A_maintool.cs#L59-L353) |
| `m` 家具移动 | case 确实只置 m=true，但逐帧处理还要求 itemtemp!=null；宿主源码仅声明该字段，无赋值入口。因此**仅靠宿主文字 m 无法选取/移动家具**，不能作为完整可用模式列出。若外部模块填入 itemtemp，则 WASD/Shift/Ctrl 移动，Tab 提交放下、CapsLock 切跟随、Esc 退出，属于条件行为 | [A_maintool.cs:179–182](../mod/tool/A_maintool.cs#L179-L182)、[A_maintool.cs:432–500](../mod/tool/A_maintool.cs#L432-L500) |
| `ai`、`ai <任意>`、4段 ai、`ai <非set> <参数>` | 解析分支为空或没有匹配，不执行 AI 问答；唯一有效形式是上表 ai set 单段提示词 | [A_maintool.cs:146–160](../mod/tool/A_maintool.cs#L146-L160) |
| `~run` | 自动家园状态入口已注释，不能使用 | [TipMsgCore.cs:210](../mod/TipMsgCore.cs#L210) |
| `boat init` / `boat` / `.` 开头测试输入 | **当前宿主无这些执行入口**：A_maintool 全部分发 case 无 boat 或点号；TipMsgCore.command 仅普通分发、~状态词和游戏状态输入，updatecommand 只有棋盘/emo/A_maintool 及 Tip_actions 扩展事件。AutoHomeItem 与 Net_BoatData 仅剩共享船只数据 ABI，不构成命令实现。任何模块在 Tip_actions 下另行处理的同名命令不算宿主执行，本审计不推断模块行为 | [A_maintool.cs:56–353](../mod/tool/A_maintool.cs#L56-L353)、[TipMsgCore.cs:158–259](../mod/TipMsgCore.cs#L158-L259)、[AutoHomeItem.cs:24–35](../mod/AutoHomeItem.cs#L24-L35)、[NetData.cs:49–66](../mod/st/NetData.cs#L49-L66) |
| BundleTool / OBJLoader / FileManager / HomeTool | 工具 API 不等于控制台命令：BundleTool 仅资源枚举与查找、OBJLoader 为 OBJ 读取、FileManager 为文件操作 API、HomeTool 为家园确认/拾放 API；未在宿主文字分发表注册对应额外命令。ModelExporter 只有经 dcmx 暴露的路径计入 | [BundleTool.cs:14–48](../mod/tool/BundleTool.cs#L14-L48)、[OBJLoader.cs:10](../mod/tool/OBJLoader.cs#L10)、[HomeTool.cs:10–47](../mod/tool/HomeTool.cs#L10-L47)、[A_maintool.cs:59–353](../mod/tool/A_maintool.cs#L59-L353) |
| CustomCameraController / DroneFlyController | 宿主会驱动其 Update，但 A_maintool 没有文字启停命令。相机/无人机公开 Start/Activate 方法及内部鼠标/键盘处理不等于宿主控制台命令；不推断独立模块按钮或命令。普通 look/f 已另列 | [Program.cs:88–96](../mod/Program.cs#L88-L96)、[A_maintool.cs:39](../mod/tool/A_maintool.cs#L39)、[CameraTool.cs:45–98](../mod/tool/CameraTool.cs#L45-L98)、[DroneFlyController.cs:107–139](../mod/st/DroneFlyController.cs#L107-L139) |

## 审计限制与容易误解的运行时边界

1. 游戏聊天轮询按消息数量而非稳定 ID，只看最后一条；不能保证批量到达时每条指令执行，也不处理其他游戏频道。
2. 本地输入比聊天轮询少一层场景判断，但多数动作直接引用 mainplayer/game systems；UI 可以打开不代表角色尚未初始化时命令就能安全执行。
3. 只有注册回调 `_commands[cmd].Invoke` 包在 MsgUI 的 try/catch，前置 command/updatecommand 未在该 try 内；一些无判空命令可能在调用回调前抛异常。
4. 命令造成的实际游戏/文件/网络副作用只从代码描述；本审计没有执行指令、加载游戏、构建工程或修改源码。
