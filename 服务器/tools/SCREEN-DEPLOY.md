# SCREEN 服务器部署（1.3.0-screen-size）

客户端提示 `unknown_command SCREEN`，表示实际连接的服务器尚未识别 SCREEN。仓库已有源码不代表公网旧服务已经更新；必须由管理员将本次 Release 发布部署到实际服务目录并重启对应服务。本发布不连接公网、不改动运行中服务。

## 仓库 server 交付目录

每次成功构建 Chat.Server 项目后，完整运行文件会自动保存到仓库根目录的 `server/latest/`。若 `server/` 根目录文件未被占用，还会同步覆盖根目录运行文件，保留已有的 `start.cmd`、配置和其他文件；占用时输出警告，根目录保持原文件，新版本可从 `server/latest/` 取得，停止服务后再整套复制到根目录。`build-manifest.json` 随本次复制重新生成，记录实际版本、构建配置及 SHA256。Debug 构建也会同步并明确标记 Debug；正式部署请使用 Release 构建或下方发布脚本。发布脚本完成后会再次用最终发布文件同步该目录。只复制文件，不重启任何运行中的服务。

```powershell
dotnet build .\服务器\Chat.Server\Chat.Server.csproj -c Release
```

验证工具若需隔离构建而不刷新交付目录，可传 `-p:SyncServerOutput=false`。

## 发布与校验

在仓库根目录执行：

```powershell
pwsh -NoProfile -File .\服务器\tools\publish-screen-server.ps1
# 可选：-OutputDirectory D:\releases\ScreenServer -ArtifactsDirectory D:\builds\ScreenServer
# Windows PowerShell 5.1 且本机执行策略禁用脚本时，可仅对这次子进程放行：
powershell -NoProfile -ExecutionPolicy Bypass -File .\服务器\tools\publish-screen-server.ps1
```

默认生成 `artifacts/ScreenSizeProtocol/release`。脚本只发布 `服务器/Chat.Server/Chat.Server.csproj`，明确使用 Release、net9.0、`--self-contained false`、`UseAppHost=false`，并写入 `1.3.0-screen-size` 指纹。禁止从旧 `bin/Debug` 复制 DLL 或启动旧 EXE。发布先写全新临时目录再复制本次文件，保留输出目录内用户其他文件。

`build-manifest.json` 记录构建指纹、发布时间，以及本次每个发布文件的 SHA256 与字节数（不包含清单自身）。仅清单列出的文件加清单自身属于发布包；不要直接打包已有输出目录，以免夹带用户文件、旧 Debug DLL 或旧 EXE。部署必须包含同一次发布的：

- `Chat.Server.dll`
- `Chat.Server.deps.json`
- `Chat.Server.runtimeconfig.json`

`Chat.Server.pdb` 是可选符号；`DEPLOY.md` 为本说明。Windows PowerShell 校验示例：

```powershell
$dir = (Resolve-Path .\artifacts\ScreenSizeProtocol\release).Path
$manifest = Get-Content -Raw (Join-Path $dir 'build-manifest.json') | ConvertFrom-Json
foreach ($entry in $manifest.files) {
    $file = Join-Path $dir $entry.file
    if ((Get-FileHash -Algorithm SHA256 -LiteralPath $file).Hash -ne $entry.sha256) { throw "SHA256 mismatch: $file" }
}
```

## 客户端与服务器配套升级

频道宽度同步需要同时部署新版 **host mod.dll**（内含 `public Task<ScreenSnapshot> ResizeScreenAsync(string channel, double width, CancellationToken token = default)`）和本次服务器发布。仅热更 UI DLL 无法向已加载的 ChatClient 添加此 API，必须完整更新宿主并重新加载。旧 SCREEN 服务器不支持 resize 时返回 bad_screen。resize 仅允许当前 owner，width 为有限 double、0.1..100 世界单位；成功只改变 Placement.width，保留 XYZ/yaw、视频/直播、播放状态和位置（允许自然时间推进），并向全频道广播完整快照，失败不改 version。

直播共看需要同时部署新版 **host mod.dll**（内含新增 ChatClient.SetScreenLiveAsync 与 ScreenSnapshot.LiveRoomId）和本次服务器发布。现有 UI 热更新 DLL 无法向已加载的 ChatClient 新增方法，仅热更 DLL 不足以启用直播；应由管理员安排宿主完整更新并重新加载新版 host。旧服务器支持 SCREEN 但不支持 setLive 时会返回 bad_screen。房间只传整数元数据，禁止任意 URL 与媒体。

## 管理员部署

这是 .NET 9 跨平台框架依赖发布，不携带运行时或 apphost。Windows/Linux 目标须安装 .NET 9 Runtime；用同一份 DLL 启动：

```sh
dotnet /实际部署目录/Chat.Server.dll --host 0.0.0.0 --port 9000
```

维护窗口内备份原服务文件与启动配置，将本次清单所列文件上传到实际启动目录，核验 SHA256，再将 systemd、面板或 Windows 服务启动路径指向该 DLL 的绝对路径。沿用生产服务原有 host/port/频道/心跳等参数。只有管理员重启对应服务后才会载入新版；仅上传文件不会更新仍在运行的旧进程。回滚时恢复整套旧产物及启动配置。

启动日志应显示 `构建 1.3.0-screen-size` 以及支持 `SCREEN -> SCREENMSG`，同时保留 BOARD 支持说明。旧版日志只显示 `BOARD -> BOARDMSG`；若部署后仍是旧 BOARD 构建指纹或仍返回 `unknown_command SCREEN`，应检查实际进程的 DLL 路径和重启状态。不能仅凭发布成功认定公网服务已升级。

SCREEN 是独立屏幕权威控制协议：先 HELLO 并加入频道，`SCREEN` 接受 create、resize、setVideo、setLive、play、pause、seek、snapshot、remove；状态变更广播 `SCREENMSG`，成功请求返回含权威快照的 OK。snapshot 返回 OK 快照。只有创建连接可控制，房主离开会清屏；传输控制元数据，不携带 URL、凭证或媒体内容。保留原有聊天、GAME_* 与 BOARD 协议。详细字段及错误以 `服务器/SCREEN-PROTOCOL.md` 为准。

## 本机隔离冒烟

使用现有 `Chat.Demo --smoke-screen` 进行 90 项断言。先确认本机端口 19081 空闲；若已被占用，停止本次测试并排查，禁止终止占用者。另开终端只启动本次发布的服务器：

```powershell
dotnet .\artifacts\ScreenSizeProtocol\release\Chat.Server.dll --host 127.0.0.1 --port 19081 --heartbeat 1 --timeout 3
```

另一个终端执行：

```powershell
dotnet build .\服务器\Chat.Demo\Chat.Demo.csproj -c Release --artifacts-path .\artifacts\ScreenSizeProtocol\build -m:1 -p:UseSharedCompilation=false
dotnet .\artifacts\ScreenSizeProtocol\build\bin\Chat.Demo\release\Chat.Demo.dll --host 127.0.0.1 --port 19081 --smoke-screen
```

应看到 90 项通过、0 失败，退出码 0；测试后在启动测试服务器的终端按 Ctrl+C，关闭自己启动的进程。该测试不连接公网，不使用生产端口；切勿停止现有服务或按进程名批量结束 dotnet。若以脚本启动，记录自己返回的 PID，并在 finally 只清理这个 PID。冒烟日志可作为旁证保存在发布目录，日志不属于清单中的部署文件。
