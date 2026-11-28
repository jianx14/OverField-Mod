# 使用 OF_SF 私服登录并加载现有 Mod

本适配增加 `LoginBackend: "OFSFLauncher"`。注册、验证码、证书验证、一次性票据与游戏进程绑定由 [OF_SF 登陆器](https://github.com/YCLiuge/OF_SF_Launcher)负责；Mod 不再安装 Lolo 的自动登录、HTTP/TCP 重定向、隧道、热更跳过、沙盒抽卡、禁用教程及错误遮罩补丁。现有其他 Mod 仍由 MelonLoader 加载。

这不是把 OF_SF 当作 Lolo 的 SDK 服务。它的公网 18443 端口使用 TLS 连接后的 `OF-SF/1 ACCOUNT` / `GAME` 前导；不能直接填写到旧 `BaseUrl`。本模式中 BaseUrl/GatewayHost/GatewayPort 不生效，也不读取 `private-server-account.json`。

## 操作步骤

1. 从上述项目的官方 Releases 获取 OF_SF 登陆器，在它的设置中选择你的 TapTap 国服 PC 1.1.12，填写服主给出的地址。私有证书按服主提供的指纹或 CA 核验。
2. 用该区服的独立账号注册或登录，让登陆器准备好隔离客户端。目录一般为登陆器工作目录下的 `Client`，包含 `.of-private-client.json`，其父目录包含 `client-config.json`。先退出游戏。
3. 在本项目根目录运行安装脚本。`GameDirectory` 必须是上一步的隔离副本；`ModSourceDirectory` 是已经装好 MelonLoader 和你要使用的 Mod 的原游戏目录：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\private-server\Install-OFSFClient.ps1 `
  -GameDirectory 'D:\OF_SF\Client' `
  -ModSourceDirectory 'D:\TapTap\PC Games\176228'
```

如果隔离副本已安装 MelonLoader 和其他 Mod，省略 `ModSourceDirectory` 即可。安装会保留目标已有模块，不复制旧账号文件，并单独备份和更新重定向插件及其配置。此操作不会下载或运行远程代码。

4. **以后从 OF_SF 登陆器登录并启动游戏**。直接双击副本的 launcher.exe 无法完成登陆器的进程绑定。游戏内若仍出现原发行方的 NEKOTAN/渠道窗口，按 OF_SF 自身流程处理；区服账号密码只在 OF_SF 登陆器输入。
5. MelonLoader 日志应包含 `OF_SF launcher owns login/dispatch/game gateway`。若仍显示 `Authenticating local account` 或 Lolo HTTP hooks，检查是否选错了 Client 目录、是否有重复旧版重定向 DLL，并退出游戏后重新安装。

## 保留本地 Lolo

原游戏目录和 Lolo 服务器无需改动，各自使用自己的账号与存档。若要在已安装 MelonLoader 的目录显式切回 Lolo：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\private-server\Install-Client.ps1 `
  -GameDirectory 'D:\TapTap\PC Games\176228' -LoginBackend Lolo
```

切回时按原部署恢复你需要的 AutoLogin、DisableGuides 等选项；安装器保留已有选项，OFSF 模式曾主动设为 false 的选项不会自动重置为 true。

## 构建与验证范围

适配插件版本 0.5.0：`dotnet build private-server/ClientRedirect/ClientRedirect.csproj -c Release`，产物 `private-server/client/OverField.PrivateServer.dll`。

独立测试：

```powershell
dotnet run --project private-server/Backend.Verify/Backend.Verify.csproj -c Release
dotnet run --project private-server/LocalLogin.Verify/LocalLogin.Verify.csproj -c Release
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\private-server\Test-OFSFClientInstall.ps1
```

源码对照基线：OF_SF `af82cad4e56c4e57ad9f26d39f019ffa149708d7`；OF_SF_Launcher `da4711bb30bd86a29315f7c3dcc5c6b68bdd0518`。已核对认证、TLS 网关前导、派发与启动后的 PID 绑定，采用其既有完整登录链。安装器及插件行为已离线回归。2026-11-27 使用用户提供的真实区服 `home-www.u3980474.nyat.app:18443` 和测试账号完成在线验证：系统信任链与主机名校验通过，协商 TLS 1.3；region、密码登录、游戏票据预约均 HTTP 200；GAME 通道返回 `VerifyLoginTokenRsp`（1002）、状态 OK、有效用户 ID、区服开放。验证后主动断开，未发送进入角色场景的请求；密码与短期票据未写入交付文件。

以上证明账号到游戏网关的协议链路可用，尚未验证 Unity 客户端实际进图、渠道窗口、热更或具体 Mod 表现，也未验证 B站或 Steam 客户端。
