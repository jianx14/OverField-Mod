# OF_SF 插件直连（不使用 OF_SF 登陆器）

客户端插件 0.8.1 修复 0.8.0 的原生空地址挂钩风险：不再选取 MainSDK 抽象声明，发现渠道方法时排除继承自该抽象基类的包装；安装 HTTP、网关与 SDK 补丁前验证生成方法的原生 MethodInfo 和实际代码入口均非零，并拒绝标为 Abstract 的原生声明。必要入口不可用时安全停用，可选入口跳过；日志记录安装目标。此修复经过真实 TapTap 包装元数据核对与合成空入口测试，尚需游戏重启确认截图中的崩溃消失。Visual Studio 实时调试弹窗是游戏原生异常的后续提示，不需要为此启用调试器。保留原账号与配置即可替换升级。

客户端插件 0.8.0 对齐 OF_SF_Launcher 在 r9 之后合并三渠道适配的 main（`6cabfe586e30a4af1cffcf518c7aeacab3089189`，不是 r9 标签本身）。增加按程序版本选择 TapTap / B站 / Steam 派发与 SDK 登录分支、更新 LastLoginSDKUID、隔离渠道角色上报与用户中心，并为 Steam 在内存设置本机 HostPlayMode 资源地址。登录验证码请求被拒绝不再误报为“注册关闭”。保留首次登录保存与以后自动登录。

支持的程序 build：TapTap `2026-10-21-14-05-50`、B站 `2026-10-21-14-06-13`、Steam `2026-10-24-12-00-58`；其他 build 拒绝挂载。B站与 Steam 目前仅通过合成 SDK / 派发 / 资源回归，尚未实机验证登录和进图，上游也仍标记这两个渠道进服待验证。不要把自动化通过当作实机兼容保证。

客户端插件 0.7.0 增加游戏内首次账号设置：缺少 `UserData/ofsf-account.json` 时显示“登录已有账号 / 注册新账号”，成功后保存配置并继续进服；以后自动登录。已有账号配置时保持原自动登录行为，不弹出首次设置。无需安装器：退出游戏后替换 `Mods/OverField.PrivateServer.dll`，保留现有双服主配置即可。

客户端插件 0.6.1 修复 MelonLoader 原生宿主的 BaseDirectory 为空时，派发初始化报 `The path is empty` 的问题：统一将配置与资源根目录解析为绝对路径。双服配置及账号文件无需更改。新增空 BaseDirectory 宿主回归，后端测试共 17 项通过。

客户端插件 0.6.0 增加 `OFSFDirect`。由游戏进程内的插件完成私服密码登录、票据预约及证书校验的 TLS ACCOUNT/GAME 转发，同时提供仅监听本机的派发和已安装资源服务。无需启动 OF_SF 登陆器或本地 Lolo 服务。

## 安装

本项目实机基础仍为 TapTap PC 1.1.12（build 2026-10-21-14-05-50）。B站 / Steam 对应 build 使用各自的完整发行文件与匹配的 MelonLoader 互操作程序集；不能混用 TapTap 的程序集或资源。客户端须有完整资源、MelonLoader 和本项目依赖。Steam 支持已安装缓存的基础版本及上游识别的 `2026-11-25-17-28-12` 资源版本；缓存尚未选择版本时仅允许发行包自带基础 manifest，损坏缓存不回退。缺少文件直接失败，不下载补齐。无需先用 OF_SF 制作隔离 Client；不要修改原始 launcher.exe、GameAssembly.dll 或资源 bundle。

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

回归结果：自动登录 38 项、后端模式 16 项、派发及真实资源 41 项、安装 10 个场景、重定向策略 185 项通过。传输默认验证覆盖无认证拒绝、首帧边界、关闭连接及不信任证书拒绝。重连刷新已实现，但尚未在实际游戏断线流程中验证。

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
