# TCP 文件服务器

此程序为客户端提供文件下载，默认监听 `0.0.0.0:10086`，与客户端默认端口一致。当前实现限定 Windows，使用 Windows 文件句柄 API 校验实际文件路径。构建需要支持 .NET 6 的 .NET SDK；运行需要 Windows x64 的 .NET 6 Runtime。

## 构建与启动

在仓库根目录打开 PowerShell：

```powershell
dotnet build .\TcpFileServer\TcpFileServer.csproj -c Release
```

推荐将需要分发的文件放入仓库根目录下的 `GameMods\Mods`，创建目录并启动服务器：

```powershell
New-Item -ItemType Directory -Force .\GameMods\Mods
dotnet .\TcpFileServer\bin\Release\net6.0\win-x64\TcpFileServer.dll 10086 .\GameMods\Mods
```

第二个参数是服务根目录，相对路径以启动进程时的工作目录为基准。客户端请求的文件名或相对路径以此目录为基准，例如请求 `example.dll` 对应 `GameMods\Mods\example.dll`。

程序不会自动创建服务根目录；目录不存在时会报错退出。**仅将可公开分发的文件放进服务根目录及其子目录。** 当前 TCP 协议没有身份认证或加密，能够连接此端口的客户端可以按相对路径下载根目录内的文件。

## 参数与退出

```text
TcpFileServer.exe [端口=10086] [根目录=程序所在目录\Mods] [最大连接数=64] [超时秒数=30] [同步配置=程序所在目录\TcpFileServer.sync.json]
```

所有参数均为位置参数。例如将连接上限设为 32、超时设为 15 秒：

```powershell
dotnet .\TcpFileServer\bin\Release\net6.0\win-x64\TcpFileServer.dll 10086 .\GameMods\Mods 32 15
```

端口允许范围是 1–65535，最大连接数是 1–4096，超时秒数是 1–3600。请求头与完整文件名共享一次读取期限；传输文件时，每块异步读取和写入共享一次期限，正常的大文件传输没有整文件总时长限制。超过连接上限的额外连接会被关闭。

在服务器控制台按 **Ctrl+C**，或输入 `stop` 并回车，即可停止监听、取消活跃传输并等待连接关闭。已运行的旧实例必须先退出，再手动启动新编译的二进制，才能加载此次更新；单独重新编译不会更新正在运行的进程。端口已占用时，新实例会报错退出。

## 请求显示与流量统计日志

控制台显示每个已完整解码的客户端请求，包含客户端地址、文件名或接口路径，例如 `[TCP] 请求 127.0.0.1:54321: "version.json"`。普通文件、资源接口、根同步清单和不存在/无效路径的请求均会显示；请求中的换行和控制字符转义后显示，中文保留可读。无法解码或未收完整的请求沿用错误提示。仅显示请求名称，不输出文件内容。流量统计的启动、周期和退出汇总只写入文件；日志写入失败仍显示一次故障提示。

启动后默认每 60 秒检查一次流量；本周期有接收或发送字节时，才在后台追加 JSONL 记录（流量统计不显示在控制台）到每日文件 `traffic-TcpFileServer-端口-yyyyMMdd.jsonl`（UTC 日期），空闲周期不写日志。启动和正常退出还分别写入 `start`、`stop` 记录，周期记录为 `interval`。日志包含累计及本周期的接收/发送字节数与字节/秒速率；跳过空闲周期不影响下一周期速率的计算，退出记录包含最后一个不足整周期的统计。每个实例按监听端口区分文件。

默认日志目录为程序所在目录的 `logs`。如果该目录位于服务根目录内，则改用同步配置文件所在目录的 `logs`；若仍在服务根目录内，程序明确报错退出。可用 `SERVER_TRAFFIC_LOG_DIR` 指定其他目录（相对路径以工作目录为基准），但必须位于服务根目录之外，且目录及祖先不能是重解析点，避免日志被公开下载或卷入镜像同步。

```powershell
$env:SERVER_TRAFFIC_LOG_DIR = 'D:\ServerLogs\TcpFileServer'
$env:TRAFFIC_LOG_INTERVAL_SECONDS = '60'
```

`TRAFFIC_LOG_INTERVAL_SECONDS` 允许整数 1–86400，默认 60 秒。统计分为两个类别：`clients` 为服务给客户端下载的全部连接（普通文件、资源、镜像清单、错误响应及坏请求均包括），`upstream` 为本实例主动向根服务器同步的连接。每个网络流只包装一次，包含请求/响应协议头；本地磁盘读写不计入。只统计 Stream 实际成功完成的读写字节，不包含 TCP/IP 头、重传和失败 Write 可能已发送的部分字节。因此日志反映应用层网络流量，不是网卡层总流量。根服务器给副本发送的数据计在根服务器的 `clients`，副本接收同一批数据计在副本的 `upstream`，汇总多节点时需注意这一口径。强制结束进程无法保证写入 `stop` 记录。

## 根服务器与定时同步

未设置上游的实例就是根服务器。把正式发布文件放进根服务器的服务目录；其他实例设置根服务器后，会同步整个目录（包括 DLL、`version.json` 和 `Resources` 等子目录），并照常为游戏客户端提供下载。根服务器与副本均需要运行支持此功能的新版本。

每个实例使用独立 JSON 配置，默认在程序目录生成 `TcpFileServer.sync.json`。多个实例共用同一套二进制时，请用第五个参数指定各自配置。配置必须放在服务目录以外；配置文件缺失时会创建默认配置，错误配置则报错退出。

```json
{
  "rootServer": "192.168.1.10:10086",
  "syncIntervalSeconds": 60,
  "syncTimeoutSeconds": 30
}
```

`rootServer` 为 `null` 或空字符串表示不从其他服务器同步。周期允许 1–86400 秒，超时允许 1–3600 秒（每次网络请求的总期限）；IPv6 地址用 `[::1]:10086` 格式。设置上游后启动立即检查，以后每轮结束等待指定周期。上游故障时保留本地文件并在下一周期重试，文件服务继续运行。

例如在另一台机器上准备 `D:\MirrorMods` 目录，将上述 JSON 保存到 `D:\ServerConfig\mirror.json`，然后运行：

```powershell
dotnet .\TcpFileServer\bin\Release\net6.0\win-x64\TcpFileServer.dll 10086 D:\MirrorMods 64 30 D:\ServerConfig\mirror.json
```

也可以在正在运行的服务器控制台设置，无需重启：

```text
root 192.168.1.10:10086
interval 60
sync
status
root off
```

- `root 地址:端口`：设置上游并立即检查；`root off`：停止同步，使当前实例独立提供本地文件。
- `interval 秒数`：修改周期并立即重新检查。根服务器和周期设置会原子保存到该实例的配置文件，下次启动继续使用。
- `sync`：安排立即检查；若本轮正在执行，则结束后再检查一次。多次触发会合并，不会并发写同一目录。
- `status`：查看上游、周期、同步状态与最近成功时间（UTC）。`stop` 或 Ctrl+C 同时取消同步与文件下载。

同步通过保留请求 `@mirror/manifest.json` 获得版本为 1 的 JSON 清单，字段为 `files: [{path,size,sha256}]`，然后沿用旧下载协议请求相对路径。先比较本地 SHA256，只下载变化文件。新文件在服务目录外暂存，长度、内容 SHA256 均验证成功后才开始发布；每个文件原子替换，根目录的 `version.json` 最后替换。正常下载中打开的旧文件仍可完成传输。

一轮下载/校验失败不会发布该轮新文件；磁盘故障等提交阶段错误可能导致部分文件已替换，下轮会重新核对并修复。此实现不提供整个目录跨文件事务，根服务器发布期间发生文件变化时，副本会因校验不符放弃本轮并稍后重试。**不删除副本上的多余文件**，因此上游删除文件不会自动删除副本旧文件；若需撤下模块，请先更新启用状态或版本清单，再按需手动清理各节点。

清单最多 10000 个文件、8 MiB；目录扫描最多 10000 个目录（含空目录）；单个文件沿用 `Int32.MaxValue` 上限。同步路径不允许越界、重解析点或 Windows 特殊设备名。上游配置不允许直接指向自身地址，部署时也应避免节点相互引用形成环。不要让两个实例写入同一个服务目录。上游需为可信服务器；SHA256 用于内容一致性校验，协议仍不提供身份认证或加密。

## 文件与协议约束

请求格式保持为 `[4 字节大端文件名字节数][UTF-8 文件名]`；响应保持为 `[1 字节状态][4 字节大端数据长度][数据]`。状态 `0` 表示成功、`1` 表示不存在、`2` 表示错误。

文件名 UTF-8 长度允许 1–4096 字节，文件大小不能超过 `Int32.MaxValue` 字节。服务器使用固定缓冲区流式发送文件。服务根目录、文件路径及各级祖先目录均不能是重解析点（例如目录联接或符号链接）；绝对路径、设备路径、NTFS 备用数据流以及越出根目录的路径会被拒绝。

## 运营资源热更新

无需重启，将运营图片放到 **服务根目录** 的 `Resources/emoji/` 中。例如根目录为 `GameMods/Mods` 时使用 `GameMods/Mods/Resources/emoji/`。资源不通过客户端上传。

沿用上述请求和响应帧，新增保留的虚拟请求：

- `@resources/<catalog>/manifest.json`：成功时返回 UTF-8 JSON，结构为 `{"version":1,"revision":"<sha256>","items":[{"hash":"<sha256>","name":"笑脸","size":123}]}`。
- `@resources/<catalog>/<sha256>`：成功时返回原始图片 bytes，内容 SHA256 必须匹配请求的 hash。hash 为 64 位小写十六进制，不接受真实文件名或任意路径。

`catalog` 仅允许小写 `[a-z0-9_-]`，长度 1–32。当前实现仅支持 `emoji`；其他语法合法的 catalog 返回状态 `1`。语法错误、路径穿越、反斜线、额外路径段和重解析目录返回状态 `2`。`emoji` 目录不存在时清单为空；找不到的 hash 返回状态 `1`。

`version:1` 是协议结构版本；`revision` 是按固定顺序序列化 `items` 数组（字段依次 hash/name/size）的 SHA256，可用于刷新判断。每次请求重新扫描目录，新增、替换、删除及名称变化自动生效。旧 hash 对应内容已移除时会返回不存在，客户端应刷新清单。清单与后续资源请求之间允许发生运营更新，因此客户端也应核对实际收到 bytes 的 hash。

只收录 `.png`、`.jpg`、`.jpeg`（扩展名大小写均可），扩展名前的文件名长度为 1–64，不允许首尾空白。链接共享 `EmojiValidation` 校验图片结构、PNG CRC/解压数据及 JPEG 标记，长宽均为 1–512 像素，每张最多 128 KiB。破损、越界、非法名称、不可读取或正在写入的文件不会进入清单。按完整文件名 Ordinal 排序后按 hash 去重，最多保留 128 项；超过 4096 个目录文件时请求失败，以限制扫描工作量。不要依赖超过 128 项的资源可被下载。

每次请求保留最多 128 个经验证的内存快照，校验、计算 hash、发送使用相同 bytes，不会按旧 hash 重开文件并发送新内容。扫描时持有目录与祖先句柄，禁止目录替换；文件仅共享读取，并复核实际打开句柄路径及各级重解析点。运营可在请求间更新文件；与扫描冲突的写入可能需要重试。原有文件下载的根目录边界与协议保持不变，虚拟接口没有上传功能。

## 复现验证

先完成上面的 Release 构建，然后在仓库根目录运行：

```powershell
python .\TcpFileServer\verify_tcp.py
```

或者在 `TcpFileServer` 目录内运行：

```powershell
python verify_tcp.py
```

脚本需要 Python 3，使用标准库，无需安装第三方依赖。它在 `TcpFileServer` 内创建临时测试数据，启动短生命周期服务器，通过真实 TCP 验证协议、旧 DLL 下载、路径越界与重解析点、流式文件内容、异步读写超时、连接上限及优雅退出；另覆盖资源清单与 hash 下载、PNG/JPG/JPEG、运行中新增替换、并发替换时 hash 一致性、128 项去重上限、破损图、尺寸/大小/名称越界、非法 catalog 与目录联接。完成后退出测试服务器并清理临时数据。若已有其他程序监听 10086，脚本会验证默认端口冲突退出，并明确跳过默认端口成功绑定检查，不会停止已有程序。

镜像功能使用独立的真实多进程验证脚本：

```powershell
python -X utf8 .\TcpFileServer\verify_mirror.py
```

现有实例锁住默认构建输出时，无需停止它即可将新版本构建到独立目录，并指定待测 DLL：

```powershell
dotnet build .\TcpFileServer\TcpFileServer.csproj -c Release -o .\artifacts\tcp-mirror-new
python -X utf8 .\TcpFileServer\verify_tcp.py .\artifacts\tcp-mirror-new\TcpFileServer.dll
python -X utf8 .\TcpFileServer\verify_mirror.py .\artifacts\tcp-mirror-new\TcpFileServer.dll
```

镜像脚本使用临时目录和动态端口，覆盖真实根/副本、启动/定时/手动同步、10MiB 文件、Unicode 子目录、跳过未变文件、保存配置与重启、离线继续服务、错误路径/哈希/截断不发布、旧客户端可用、在途取消和错误配置。会退出全部自建进程并清理临时文件。

流量统计使用独立的短测试，不重复上述完整协议/镜像验证：

```powershell
dotnet build .\TcpFileServer\TcpFileServer.csproj -o .\artifacts\tcp-traffic -c Release --no-restore
python -X utf8 .\TcpFileServer\verify_traffic.py .\artifacts\tcp-traffic\TcpFileServer.dll
```

脚本以动态端口启动根服务器与副本，逐字节核对文件、资源清单、错误帧、坏请求及镜像同步的 `clients`/`upstream` 累计值（含协议头），检查周期值求和、速率与 `start`/`interval`/`stop`，并检查日志目录越界配置拒绝、默认目录回退和周期参数校验。只退出脚本自己启动的进程，不停止已有服务。

当前项目保留 `net6.0` 以兼容已有部署；新 SDK 构建可能提示 NETSDK1138，因为 .NET 6 已停止支持。
