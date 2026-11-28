# B站共看世界屏幕

独立热更新模块 `bilibili_screen`（`BilibiliScreenModule.dll`）。同一 Mod 聊天频道共享一块世界屏幕，由创建屏幕的连接控制。视频以各玩家自己的网络直连 B站/CDN，频道服务器只保存和广播 BV号、分P、屏幕位置、播放/暂停和毫秒进度。

## 构建与部署

```powershell
dotnet build BilibiliScreenModule/BilibiliScreenModule.csproj -c Release -m:1 -p:UseSharedCompilation=false
dotnet build 服务器/Chat.Server/Chat.Server.csproj -c Release -m:1 -p:UseSharedCompilation=false
```

模块和配套宿主输出至 `GameMods/Mods/`，构建自动生成 `version.json` 中的 `bilibili_screen` 条目。模块已加入 `mod/mod.sln`。

首次使用需要更新频道服务器程序，并将本次生成的 `mod.dll` 替换到游戏，重启一次游戏：旧宿主没有屏幕消息 API。将模块 DLL 与完整版本清单发布到现有 TcpFileServer 的模块分发目录；宿主沿用现有远程清单/本地缓存加载流程。此后仅修改模块时，提高项目 Version 后重新构建和发布，即可按现有更新器热更新，不需要重启游戏。不要把模块当作另一个 MelonLoader 入口插件安装。

宿主由原有 NetChater 连接频道服务器，本模块借用连接，不主动连接其他频道，不关闭宿主 socket。所有一起观看的玩家需要新版宿主、该模块并处于同一频道。

若看到“未知命令：SCREEN”，说明实际运行的频道服务器仍是旧版。运行 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\服务器\tools\publish-screen-server.ps1` 生成独立 Release 包，部署并重启实际服务进程，确认启动日志包含 `1.2.0-screen-live` 与 `SCREEN -> SCREENMSG`；只重编译源码不会更新正在运行的服务。详细步骤见 [SCREEN 部署说明](../服务器/tools/SCREEN-DEPLOY.md)。重启后在游戏中输入 `net reconnect`。模块 v1.0.1 会明确提示此版本不兼容，并停止对旧服务重复轮询。

## v1.4.0 B站直播共看

创建屏幕后，勾选输入框左侧“直播”，输入直播间号或 `https://live.bilibili.com/房间号`，点击“观看直播”。也可以输入 `bili live 6` 或 `bili live https://live.bilibili.com/6`。拥有者选择的房间会同步给同频道玩家，后加入者也会取得房间与播放状态。短房间号会在各玩家本机解析为真实房间号，当前仅支持正在开播的 AVC HTTP-FLV 直播，未开播/轮播会给出提示。

视频依旧由每位玩家本机直连 B站。频道服务器只广播房间号和控制状态，不接收直播媒体或签名 CDN 地址。直播无需 SESSDATA，使用已安装的本机 FFmpeg 将 AVC/AAC FLV 转为 stdout fragmented MP4，再通过随机令牌本机环回 HTTP 交给 Unity。全程内存背压，不写无限增长的直播缓存，也不让 FFmpeg 读取远程播放列表。API/CDN 严格允许列表，不携带 Cookie，不输出签名 URL。

直播隐藏时间含义并禁用进度拖动、前后跳转、手输跳转和画质切换，不触发合集续播。拥有者可“停看直播 / 继续直播”：停看会断开所有跟随玩家本机流，继续时重新连接直播前沿，不提供暂停缓存或回看。亮度和音量仍可分别调整。各玩家网络缓冲不同，直播不承诺帧级同步。

连接或解码失败、30秒无新画面时最多自动重连3次（5/10/20秒），之后可手动“重连直播”；切换源、停看、换频道或热卸载会取消任务并终止本模块启动的 FFmpeg。已安装 FFmpeg 的玩家可直接复用；未安装时按下文 FFmpeg 部署步骤安装。

**升级要求：** 本版新增频道 `setLive/liveRoomId` 协议，必须同时部署本次生成的 `GameMods/Mods/mod.dll`（替换后重启游戏一次）、`BilibiliScreenModule.dll` 与 `version.json`，并将频道服务器升级到 **1.2.0-screen-live**。单独热更新模块无法为旧宿主补齐 ChatClient 方法；模块会明确提示。服务器 Release 包位于 `artifacts/LiveProtocol/release`，详细部署步骤见 [SCREEN 部署说明](../服务器/tools/SCREEN-DEPLOY.md)。本次构建未启动或替换正在运行的服务器。协议齐备后，后续仅修改模块仍可热更新。

验证：47项房间输入/API/安全/取消断言；真实 FFmpeg 合成 AVC/AAC FLV 经私有代理转为 fMP4 并解码首帧，四种生命周期（断开/取消/换台/卸载）进程退出与播放槽释放；真实 B站 API 房间6解析到7734200；真实 TCP 屏幕协议64项、普通聊天19项、GAME26项。Unity 游戏内直播解码兼容性、面板显示及多人实际观看延迟仍需实测。

## v1.3.0 播放面板、亮度与合集续播

控制面板改为分区深色布局，默认640×656，展开高级项为640×760，按窗口大小自动缩放。频道时间轴支持点击和拖动，显示预览时间，松开后只提交一次共享跳转；前后10秒按钮与手输秒数入口保留。切视频、换频道、关闭面板、失焦或失去拥有者权限会取消未提交的拖动。使用所选分P的 API 时长，避免 DASH 渐进 MP4 的空时长；时长未知时显示未知并禁用拖动，仍可输入秒数。流式跳转会等待完整缓存生成索引再对齐。

本机亮度可调25%–200%，默认100%，提供重置；亮度、音量与画质只影响自己。优先使用支持颜色乘法的内置无光照着色器，不改变视频源画质；若游戏未包含支持该属性的着色器，亮度控件禁用。授权、媒体信息和完整缓存切换折叠在高级项中。

支持从 B站公开视频元数据读取合集顺序，也支持多分P视频。面板显示当前集/总集，拥有者可点“下一集”或勾选“合集自动播放”。自动续播仅在频道处于播放状态、进度到达时长且本机已经播放接近片尾时触发，一集只尝试一次；末集不循环。切换成功后恢复播放，失败可手动重试下一集。拥有者需保持在线且运行模块，访客跟随频道同步；新拥有者需自行开启。列表最多200项，接口未提供有效合集时退回多P，未提供时不显示合集入口。不新增服务器协议，视频依旧由每个玩家直连获取。

验证：媒体元数据、合集解析与既有转接回归106项通过；进度条与合集续播状态模型35项通过，覆盖访客权限、松开只提交一次、取消与代际变化、未知时长、片尾判断、缓冲/暂停不误切及末集不循环。游戏内实际UI显示、着色器亮度效果与多人观看仍需实测。

```powershell
dotnet run --project tools/BilibiliUiVerification/BilibiliUiVerification.csproj -c Release
dotnet run --project tools/BilibiliSourceVerification/BilibiliSourceVerification.csproj -c Release
```

## v1.2.0 DASH 边缓存边播放

默认优先渐进播放：本机 FFmpeg 通过带随机令牌的 localhost 分轨 Range 接口读取 B站音画，输出逐段可读的 fragmented MP4。首个完整音画片段就绪后即交给 Unity 播放，后台继续缓存，不再必须等待整片下载。分轨代理使用原有 CDN 域名、请求头、重定向限制；本地 SESSDATA 仍仅用于 B站 API，音画数据不经过频道服务器。FFmpeg 只收到本机地址。

面板显示“流式DASH”及后台读取量，音量与暂停仍只影响播放器，后台可继续缓存。没有固定首帧等待时长；网速、视频关键帧间隔和本机解码器都会影响启动速度。可点击“完整缓存”主动切换兼容通路，缓存等待期间该按钮变为“取消缓存”。

渐进 MP4 在生成期间没有稳定的全片索引：本版不对它强制 seek。晚加入、远距离跳转或持续偏离共享进度时，自动等待完整缓存并生成可跳转的 faststart MP4，再打开不同的本机 URL 对齐频道进度。Unity 解码错误、30秒准备超时或播放停滞同样触发完整缓存回退。后台正常完成时，这一步只做本地无转码重封装，不重新下载；上游或合流失败则尝试受限的完整缓存重试。若 Windows/Unity 不支持渐进 MP4，实际仍需等待完整缓存。

每次视频解析累计上游读取预算为2GiB（包含重复读取与失败重试），渐进输出与兼容输出各最多2GiB，磁盘峰值约4GiB。取消、换片、换频道和热卸载会停止本机子进程并清理缓存。游戏内 Windows/Unity 的实际渐进播放兼容性仍需实测。

## v1.1.1 嵌入式运行时目录修复

修复热加载时 `LocalBilibiliAuth` 构造器抛出 `A valid game root is required` 导致加载失败的问题。游戏内优先使用 MelonLoader 的游戏根目录，后备 Unity dataPath 的父目录、有效的 AppContext 基目录及进程目录；只接受已存在的绝对目录，不把空值或相对路径解释为当前工作目录。授权文件、FFmpeg、DASH 缓存与“打开授权目录”统一使用这一根目录。所有候选不可用时，本地授权进入不可用状态，不再阻断模块加载，媒体路径不可用时仍可尝试 progressive 回退。无效授权根目录不读写或删除任何文件。

回归结果：授权与路径解析 467/467，媒体源与本机转接 96/96；Release 构建 0 警告、0 错误，版本清单 1.1.1 的 SHA256 与 DLL 一致。新增空/非法/相对根目录、目录 getter 抛异常、多候选回退及全部失败的覆盖；隔离当前目录诱饵文件验证无误读取、创建或删除。游戏内热加载仍需实际确认。

通过现有热更新流程加载 `bilibili_screen v1.1.1` 后，输入 `bili` 检查面板与视频。此修复不需要新增频道服务器协议。

## v1.1.0 DASH 高清与本地授权

优先请求 DASH，选择不超过本机所选档位的最高 H.264/AVC 视频和 AAC 音轨。玩家本机直连 B站 CDN 下载两轨，使用本机 FFmpeg `-c copy` 无转码合并，再通过带令牌的本机 HTTP Range 通路交给 Unity VideoPlayer。音画在同一个 MP4 中由播放器统一计时，沿用频道同步、跳转和晚加入逻辑；预缓存结束会对齐当前频道进度。不是边下载边播放，首次需要等待整片缓存；长视频等待更久。下载、合流状态在面板显示。缺少 FFmpeg、不支持的 DASH 或合流失败时尝试原有 progressive MP4，实际可能只有 360p。

每位玩家首次需要在自己的游戏根目录安装一次 FFmpeg（热更新 DLL 不包含原生工具）：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\Install-BilibiliMedia.ps1 -GameRoot 'D:\TapTap\PC Games\176228' -Download
# 或使用自己已有的可信 ffmpeg.exe：
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\Install-BilibiliMedia.ps1 -GameRoot 'D:\TapTap\PC Games\176228' -SourcePath 'D:\Tools\ffmpeg.exe'
```

安装器从 ffmpeg.org 推荐分发方 gyan.dev 下载 essentials ZIP，核对同源 SHA256，检查 `-version`，仅安装到 `UserData/BilibiliScreen/ffmpeg.exe`，不修改 PATH。不同已有版本需显式 `-Force` 替换。

登录授权可选，不会扫描浏览器或自动提取账号。需要高清权限时，在自己的浏览器登录 B站，从该站开发者工具 Application/存储 → Cookies 中复制自己账号的 `SESSDATA` 值，在游戏面板点“打开授权目录”，将值存入该目录的 `session.txt`，再点“导入本地授权”。也接受 `SESSDATA=值` 或完整 Cookie 内容，但只提取 SESSDATA。文件使用 ASCII/UTF-8 无 BOM，单行无换行。授权文件明文保留在本机，不应分享或放到模组分发目录；导入只验证格式，是否登录有效仍由 B站接口决定。授权仅发送至固定 B站 API 地址，不发送到 CDN、FFmpeg、日志或频道。点“清除本地授权”会清空内存并删除该固定文件；删除失败会明确提示。

每个人使用自己的网络与账号权限，1080p 不保证对所有视频/账号可用，不绕过会员、地区或付费限制。默认仍请求 720p，面板可选 1080p，并分别显示接口实际档位、源分辨率与贴图分辨率。播放模式和回退原因会显示在准备提示中。切视频、改画质、切频道和卸载会取消缓存并清理本模块临时文件。预缓存上限为音画合计 2 GiB，合流过程需要额外临时磁盘空间。

## v1.0.6 游戏内渲染画质

取消固定 1280×720 视频贴图：准备完成后按播放器实际编码分辨率分配 ARGB32 RenderTexture，最长边上限 1920，并遵守显卡纹理上限。1080p 不再先降采样为 720p，低分辨率源也不会被强行放大。使用双线性过滤、Clamp 边缘、4 级各向异性过滤，不生成 mipmap，关闭贴图动态缩放。屏幕按视频显示比例（包含像素宽高比）等比放入原有 16:9 区域，避免 4:3 和竖屏拉伸。准备事件随热卸载解绑，替换贴图时释放旧资源。

本机画质栏同时显示源尺寸、贴图尺寸和源帧率（不是实测播放帧率）。输入 `update` 加载 `bilibili_screen v1.0.6`，输入 `bili` 打开面板；可选 1080p 并检查实际源/贴图是否为 1920×1080。B站匿名接口可能只提供低画质，保留 v1.0.5 自动回退；不会把 360p 伪装为高清。不改变游戏全局画质、频道协议或视频直连通路。默认仍优先 720p，性能不足可选择低画质。

构建与自动测试不代表游戏观感已实测：请用同一视频近距离检查文字边缘、4:3/竖屏比例、切换画质和热重载后有无黑屏。远处观看仍受游戏相机分辨率和抗锯齿影响。

## v1.0.5 联机画质回退

修复不同玩家因 B站返回的可用画质不同而出现黑屏的问题。每台客户端仍独立请求本机画质；若 720p/1080p 不返回单段 H.264 progressive MP4，会自动按请求档位回退到更低画质，最低尝试 360p，并在面板显示实际输出分辨率。视频流仍不经过频道服务器。

所有玩家输入 `update` 加载 `bilibili_screen v1.0.5` 后，再由拥有者播放；好友端如果仍黑屏，输入 `bili` 打开面板查看“视频获取失败”或“本机视频解码失败”的具体提示。

## v1.0.4 UI与画质优化

重做共看控制面板，按连接状态、屏幕信息、视频源、共享控制、本机播放和音量分区显示；面板会自动按窗口缩放，访客不能操作频道播放控制。增加本机画质选择：360p、480p、720p、1080p，切换后重新由本机获取对应的渐进式 MP4，并显示播放器实际分辨率和帧率。服务端只同步屏幕和播放控制，视频流仍不经过 mod 服务器。

输入 `update` 加载 `bilibili_screen v1.0.4`，输入 `bili` 打开面板。首次建议 720p；网络或机器解码压力较大时可切换 480p。

## v1.0.3 播放卡顿修复

修复同步循环可能每秒重复设置 `VideoPlayer.time`、打断异步跳转和解码缓冲的问题。跳转等待 `seekCompleted`，完成后留 8 秒缓冲宽限；正常播放只有连续三次偏差超过 3 秒才自动校时，首次定位和手动跳转仍及时执行。缓冲时不反复调用 Play；播放/暂停及屏幕位置变化不再仅因快照版本改变就强制跳转。跳转事件随模块卸载解绑。

游戏内输入 `update` 加载 `bilibili_screen v1.0.3`，输入 `bili` 打开面板点“重试视频”再播放。此版本包含 v1.0.2 的请求头兼容修复，视频仍由本机直连 B站。流畅度需要在游戏内复验，构建和同步策略测试不等于实测帧率。

## v1.0.2 黑屏修复

Windows Media Foundation 请求视频时会发送合法的 `GetContentFeatures.DLNA.ORG: 1` 请求头。旧版代理错误地禁止头名中的点，返回 HTTP 400，导致原生播放器报 `0xC00D36C4`（无法识别视频字节流）。v1.0.2 按 RFC 9110 接受完整 tchar 字符集，保留重复头、请求体、非法字符和路径验证。新增原生 DLNA 请求回归，完整代理测试 64/64；用户所用 BV1xYWd6hE9o 的带 DLNA 头真实 Range 请求返回 206 和有效 MP4 文件头。

面板增加本机首帧状态与解码失败提示，不再仅凭准备状态就声称已播放。游戏内发送 `update`，确认加载 `bilibili_screen v1.0.2` 后输入 `bili` 打开面板，点“重试视频”和“播放”。无需重启游戏或频道服务器。最终世界画面及声音仍需游戏内确认。

## 使用

进入世界和频道后，通过模组面板动作或 `bili` 打开控制面板（Esc 关闭）：

1. 点击“在面前创建屏幕”。默认在角色前方 4 米、中心高 2 米处创建宽 4 米的 16:9 屏幕。
2. 输入 BV号或完整 `https://www.bilibili.com/video/BV…` 链接，点击“设置视频”。支持链接中的 `?p=2`，或在输入末尾加 ` 2` 选择分P。
3. 点击“播放”；创建者可暂停、按秒跳转和移除屏幕。其他玩家自动同步，可以独立调整音量、重试本机视频。

也可通过游戏本地聊天命令操作（前导点可选）：

| 命令 | 功能 |
| --- | --- |
| `bili` | 打开面板 |
| `bili create` | 创建频道屏幕 |
| `bili video BV1xx411c7mD` | 设置视频，初始暂停 |
| `bili video BV1xx411c7mD 2` | 设置第 2 P |
| `bili play` / `bili pause` | 播放 / 暂停 |
| `bili seek 120.5` | 跳到 120.5 秒 |
| `bili remove` | 移除频道屏幕 |
| `bili retry` | 重新获取当前视频，仅影响本机 |

服务器拒绝非创建者控制。创建者离开频道或断线时移除屏幕；模块热卸载只清除本机对象和事件，不删除服务器屏幕，因此重新加载后可以恢复。离频道或共享连接变化时立即清除本机屏幕，后来加入者最迟在下一次 5 秒快照轮询恢复状态。播放时每秒检查漂移；可跳转通路在缓冲宽限期后连续三次偏差超过3秒才自动校时。渐进通路不对未完成索引反复 seek，连续三次偏差超过5秒时切换完整缓存对齐；网络、缓冲与解码差异会造成短暂不同步。

## 视频通路与支持范围

```text
B站 API / CDN → 每位玩家本机 127.0.0.1 随机端口转接 → Unity VideoPlayer → 世界屏幕
频道服务器 ↔ BV号 / 分P / 位置 / 播放状态 / 时间戳
```

本地转接用于补齐 B站要求的 Referer/User-Agent，并处理 Range/HEAD 请求。它仅监听回环地址，使用随机路径令牌，限制并发，不把媒体 URL 或流发送给频道服务器；卸载时取消请求并关闭监听。progressive 通路按需流式转发；DASH 通路通过本机分轨 Range 转接输入 FFmpeg，边读取边无转码生成 fragmented MP4 并播放，按需回退完整缓存的 faststart MP4。

当前支持 **H.264/AVC + AAC DASH** 以及 **单段、带音轨的 H.264 progressive MP4**，请求档位为本机所选 360p/480p/720p/1080p。匿名或可选本地授权的可用画质由 B站决定。不支持直播、番剧专用解析、b23 短链直接解析、HEVC/AV1/Dolby/FLAC 音轨和多段 progressive；不绕过付费/会员/地区限制。每位玩家都需要自行访问 B站，并按需配置自己的本地授权，凭据不在频道间交换。

## 验证

v1.2.0 回归：原有媒体链路96项、本地授权与路径467项、同步与画面比例34项通过；新增真实 FFmpeg 渐进链路13项通过。真实匿名 `BV1GJ411x7h7` 返回 `DashStreaming`，实际 qn=32（480p），本机 HTTP 200 首个完整 moof/mdat 验证通过。未使用真实账号凭据，游戏内 Unity 渐进解码与双客户端观感仍待实测。

渐进播放链路的真实 FFmpeg 集成用例（节流的音画分片、未下载完返回地址、前缀双轨解码、Range/凭据隔离、兼容回退、后台故障与取消清理）：

```powershell
dotnet run --project tools/BilibiliSourceVerification/BilibiliSourceVerification.csproj -c Release -- --progressive-ffmpeg 'D:\TapTap\PC Games\176228\UserData\BilibiliScreen\ffmpeg.exe'
```

```powershell
dotnet run --project tools/BilibiliSourceVerification/BilibiliSourceVerification.csproj -c Release -p:UseSharedCompilation=false -m:1
dotnet run --project tools/BilibiliSourceVerification/BilibiliSourceVerification.csproj -c Release -- --metadata-only
dotnet run --project tools/BilibiliAuthVerification/BilibiliAuthVerification.csproj -c Release
dotnet run --project tools/BilibiliSyncVerification/BilibiliSyncVerification.csproj -c Release
# 对独立测试频道服务器运行（请指定测试实例的 host/port）：
dotnet run --project 服务器/Chat.Demo/Chat.Demo.csproj -c Release -- --host 127.0.0.1 --port 15603 --smoke-screen
```

v1.1.0 新增验证：媒体源/转接/DASH 96/96，本地授权 74/74，同步与贴图比例 34/34；最终 Release 构建 0 警告、0 错误，版本清单为 1.1.0 且 SHA256 与 DLL 一致。匿名真实 `BV1GJ411x7h7` 请求 qn=80，实际选中 qn=32（480p）DASH，完整本机下载合流后 HTTP 206 / MP4 ftyp 验证通过。未使用真实账号凭据，也未验证已登录 B站 1080p 播放。

```powershell
dotnet run --project tools/BilibiliSourceVerification/BilibiliSourceVerification.csproj -c Release -- --live-dash BV1GJ411x7h7 --ffmpeg 'D:\TapTap\PC Games\176228\UserData\BilibiliScreen\ffmpeg.exe'
```

真实 FFmpeg 使用两秒 1920×1080 AVC + AAC 分轨，经过模拟 CDN 下载、生产无转码合流、本机 HTTP 206/MP4 文件头检查、完整双轨解码和两秒时长验证。可复现命令：

```powershell
dotnet run --project tools/BilibiliSourceVerification/BilibiliSourceVerification.csproj -c Release -- --real-ffmpeg 'D:\TapTap\PC Games\176228\UserData\BilibiliScreen\ffmpeg.exe'
```

完整本地视频转接验证使用模拟 B站/CDN（不需要真实账号），覆盖 Range、HEAD、来源请求头、非法路径、格式拒绝、取消及卸载。本地转接使用 TcpListener，不依赖 Windows HTTP.sys 或管理员 URL 注册。可加 `-- --live BV1GJ411x7h7` 验证真实 B站 API→可信备用 CDN→本地 Range→MP4 文件头通路；仅读取前 32 字节，不输出带签名媒体地址。

本次开发验证结果（2026-11-27）：

| 项目 | 结果 |
| --- | --- |
| 模块 Release 构建 | v1.0.2 构建成功，0 错误；本次连带重编宿主存在 105 条原有警告；热更新服务实测返回 v1.0.2 |
| 本地视频转接完整测试 | 64/64，通过真实回环 TCP，API/CDN 使用模拟响应；包含 WMF DLNA 请求头和 RFC tchar 回归 |
| 频道屏幕端到端测试 | 35/35 |
| 现有聊天 / 游戏协议回归 | 19/19、26/26 |
| 真实 B站视频链路 | BV1GJ411x7h7 → 本机转接：HTTP 206，32 字节，MP4 ftyp 验证通过 |

游戏内验收还需双客户端检查可见面、声音、解码能力、晚加入、暂停/跳转、切频道和模块反复热更新；编译和网络测试不代表已通过实机验收。

宿主动作接口：`Entry` 实现 `IServiceProvider`，通过 `typeof(IReadOnlyDictionary<string, Action>)` 获取 `open`（显示）、`close`（隐藏） 动作。重复 `open` 保持显示，现有聊天指令和场景操作保留。
