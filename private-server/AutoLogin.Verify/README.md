# AutoLogin 独立验证

本项目为 .NET 9 console，无 NuGet 包。直接链接生产 `../ClientRedirect/AutoLogin.cs`，使用仓库的 `../../libs/Mono.Cecil.dll` 读取实际游戏程序集，不加载其原生依赖。

从仓库根目录执行：

```powershell
dotnet run --project private-server/AutoLogin.Verify/AutoLogin.Verify.csproj --configuration Release
```

可在 `--` 后传入其他 `Assembly-CSharp.dll` 的绝对路径。默认路径从项目输出目录推导，运行工作目录不影响它。失败返回退出码 1，成功返回 0。

## 已运行结果

2026-11-26，.NET SDK 9.0.308，Release：**38 passed, 0 failed**，无构建警告。完整控制台输出见 `verification-output.txt`。

真实 `Assembly-CSharp.dll` SHA256：

`EF94DFBA25BCEBAEB218EAF8F89917E169B4E0D86BEE998962F11D69D79BFA0B`

此次链接的 `AutoLogin.cs` SHA256：

`0F676F93A101D641937CAA44B2159E0115762193E2A4FB7E4E81B05066073156`

## 真实元数据检查（21 项）

- MainSDK.IsInit 为可读写 Boolean；SDKUid、SDKToken、SDKUserName 为可读写 String。
- SDKHandler.Instance 存在且具有 static getter；_mainSDK 的实际类型为 MainSDK；LoginSDK() 存在。
- UILoginSystem.RegionInfo getter 存在，类型为 Il2Cpp.RegionInfo；OnReady()、Close()、OnSDKLoginDone()、OnStartGame(String) 签名匹配。
- QuickSDK_cn_win 的嵌套 _Init_d__2 存在；__4__this 是可读的 QuickSDK_cn_win 属性；MoveNext() 返回 Boolean。
- QuickSDK_cn_win.UploadRoleInfo(GameRoleInfo)、OpenUserCenter()、LogoutSDK() 存在且返回 Void。
- QuickSDK_cn_win 继承 MainSDK；额外核对了注销路径使用的 MainSDK.OnLogoutDone()。

上述要求全部匹配，没有发现实际元数据不一致。

## 行为检查（17 项）

`Stubs.cs` 提供反射可见的游戏替身、Harmony 注册与 prefix/postfix 分发替身、Melon 日志替身，以及使用 TaskCompletionSource 控制成功/失败完成时机的 LocalLoginClient。测试通过公开游戏方法进入注册的补丁，实际执行链接的 AutoLogin 源码。

- 八个 Harmony 目标完成注册，仅 OnReady 使用 postfix。
- 多次 Start/Login 点击在登录未完成时只产生一次登录任务，不进入网关。
- 后台任务完成本身不修改游戏状态；主线程 Tick 才设置 UID、网关 token、用户名并通知 UI。
- RegionInfo 为 null 时不进入；随后非 null 时仅进入一次。
- 已成功登录后点击 Start 可重试网关，不再次登录。
- 游戏属性/回调访问均记录线程，验证都发生在主线程；登录调用发生在线程池。
- 失败不通知成功、不进入网关；日志只含异常类型、不泄露异常消息；点击 Start 后可以重新认证成功进入。
- Close 在登录完成前，或登录完成后但 region 尚未就绪时，均阻止后续 Tick 进入网关。
- 初始化迭代器设置 IsInit、返回 false，原 SDK MoveNext 不执行。
- UploadRoleInfo/OpenUserCenter/LogoutSDK 的原 SDK 方法被抑制；注销清空身份并触发 OnLogoutDone。

## 验证范围

元数据验证针对真实 DLL；行为验证使用测试分发器模拟 Harmony 的 prefix/postfix 规则。它证明当前 AutoLogin 逻辑在可控时序下满足这些断言，不能代替实际 IL2CPP 游戏中的 Harmony 安装、网关连接与 UI 生命周期集成验证。此项目不发 HTTP 请求，不读写真实账号文件。
