# MemorialPlacementModule 1.0.0

独立 net6.0 / x64 / Unity IL2CPP ILogic 热更新模块。不会修改地图、游戏场景原有对象、基础 mod 或服务器公共逻辑。

## 部署与资源协议

构建：`dotnet build MemorialPlacementModule/MemorialPlacementModule.csproj -c Release`

项目直接引用已部署的 `GameMods/Mods/mod.dll`，不重编基础 mod。沿用 `build/HotUpdate.targets`，输出 `GameMods/Mods/MemorialPlacementModule.dll` 并刷新该目录 `version.json`：module id `memorial_placement`，version `1.0.0`，priority `100`。

服务端根目录为现有 TcpFileServer 启动参数指定的 GameMods 根目录，部署以下两个普通文件，路径大小写建议保持一致：

- `Resources/memorial/placement.json`
- `Resources/memorial/memorial.bundle`

客户端复用 `LogicUpdater.Instance.ServerEndpoints`，按地址顺序尝试。普通 TCP 文件请求：int32 大端 UTF8 路径字节长度 + 路径字节；响应：byte status（0成功、1不存在、2错误）+ int32 大端 payload 长度 + payload。不使用 `@resources` 虚拟路由（现有 ResourceCatalog 仅支持 emoji）。无上传、无需服务器公共代码改动。

配置限制 64 KiB，bundle 限制 256 MiB，每次 TCP 请求期限 120 秒。bundle 采用流式磁盘下载，使用 SHA256 验证，验证通过后原子移动到 `UserData/MemorialPlacement/cache/<sha256>.bundle`。每次准备独立临时文件；配置总从服务端下载，不静默使用旧配置。已校验的缓存 bundle 可复用，每次复用先重新校验 SHA256；损坏缓存自动重下。失败自动退避重试（2/4/8/16/32/60 秒，上限60秒），每轮重新尝试全部服务器地址。

## 配置

下列坐标仅为格式示例，部署时必须填写实际 scene/position/yaw 及实际 bundle 哈希：

```json
{
  "version": 1,
  "enabled": true,
  "scene": "ACTUAL_SCENE_NAME",
  "position": { "x": 0.0, "y": 0.0, "z": 0.0 },
  "yaw": 0.0,
  "bundle": "memorial/memorial.bundle",
  "sha256": "REPLACE_WITH_64_HEX_SHA256",
  "prefab": "assets/memorial/memorial.prefab",
  "face_material_names": ["MemorialFace"],
  "face_renderer_names": ["MemorialFace"],
  "add_collider": false
}
```

`scene/position(x,y,z)/yaw/sha256` 必须显式提供；不允许重复 JSON 属性、非有限坐标/角度、目录穿越、绝对 bundle 路径。`bundle` 是 Resources 下的相对路径，必须在 `memorial/` 目录内，客户端自动加 `Resources/` 前缀。其余字段可省略，默认值如上；version 仅支持1。position 是世界坐标，yaw 是绕世界Y轴的度数；不根据玩家当前位置、不按地形射线、不更改玩家位置。

## prefab 与材质约定

预制体地址建议固定为 `assets/memorial/memorial.prefab`。碑面 renderer 或 material 命名 `MemorialFace`（匹配忽略大小写，兼容 material 的 ` (Instance)` 后缀）。碑面使用 `Universal Render Pipeline/Unlit`，必要时回退 `Unlit/Texture`；其他材质必须找到 `Universal Render Pipeline/Lit`。bundle应保留这些Shader，避免构建剥离导致 `Shader.Find` 失败。

运行时创建独立材质，保留兼容属性，并显式桥接 `_BaseMap` / `_MainTex`、纹理缩放、偏移及 `_BaseColor` / `_Color`。不替换成白贴图；碑面未提供纹理则报告错误并重试。prefab至少包含一个Renderer，所有material槽必须有效。不修改原始资源材质。默认保留 prefab 原有 Collider；`add_collider: true` 且 prefab 完全没有 Collider 时，按所有Renderer世界包围盒在root本地空间合并生成BoxCollider。

## 生命周期与线程

OnLoad自动开始下载；所有下载、JSON、文件及哈希处理在后台。Unity AssetBundle加载、Instantiate、Renderer/Material/Collider/Transform调用只在创建runtime的ILogic主线程执行。Unity资源加载使用主线程同步调用，避免OnUnload时留下无法取消的原生异步加载请求；大型包加载可能短暂阻塞一帧，建议保持资源精简。

严格要求目标场景是当前active scene且isLoaded。进入自动放置一次，退出或同名场景handle改变则停用并销毁实例、运行时材质且卸载bundle；重入使用已验证本地包重建。OnUnload和reload取消后台准备，并忽略旧任务结果，卸载所有当前Unity资源。正在下载期间场景切换不会创建任何非目标场景对象；仅下载完成后当前active scene满足配置才创建。

本地玩家命令：

- `~memorial status`：阶段、目标场景、放置状态、重试次数、下次重试UTC、最近错误。
- `~memorial reload`：清理当前实例并重新获取配置/校验下载，不需要重启模块。

## 验证

`dotnet run --project tools/MemorialVerification/MemorialVerification.csproj -c Release`

该独立工具直接链接真实配置、下载与Runtime源码，使用受控Unity托管假体，不加载真实Unity。共27项检查：配置验证、分片TCP帧、SHA256校验、缓存复用、损坏缓存重下载、临时文件清理、缺失/超限/截断响应、取消，以及后台prepare/主线程放置、重复Update、同名场景handle变化、退出重入、卸载、错误线程拒绝、失败Task自动重试、卸载后迟到Task忽略。实际材质贴图、坐标朝向、碰撞体和热卸载需在游戏内验证，托管假体或传输测试不能替代Unity运行时验证。

可对实际服务器验证完整配置解析、bundle下载与哈希：`dotnet run --project tools/MemorialVerification/MemorialVerification.csproj -c Release -- --live HOST:PORT`。成功输出 LIVE PASS及真实scene/position/yaw/hash；缓存写入本工具artifacts/live，不触碰游戏实例。
