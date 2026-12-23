# MapHotUpdateModule

## Unity 布局导入（v1.1.0）

使用 [Unity 预制体工程说明](<C:/Users/86156/Desktop/工具/mod/artifacts/GamePrefabLibrary/使用说明.md>) 导出游戏清单与布局 JSON。清单的 `layout_file` 指向布局 JSON，支持精确原 Bundle 预制体地址和花园对象层级。模块通过游戏的 YooAsset 包读取本机已有资源，按导出的 TRS 摆放。缺少地址、Bundle 依赖或可见网格时会报告错误并保留当前地图。

游戏退出后，在仓库根目录执行以下命令，将 v1.1.0 安装到本机的 `map_hot_update` 缓存项。

```powershell
py -3.10 tools/SceneExport/PrefabLibrary/install_layout_module.py 'D:/TapTap/PC Games/176228'
```

安装会输出备份目录。若要恢复模块版本，在游戏退出后执行同一命令并追加 `--restore '<备份目录>'`。恢复仅修改此地图模块的本地缓存项。安装时启用本地版本选择，避免相同或更早的远程模块覆盖本地版本。

## 旧版独立 AssetBundle 的自动加载

1. 在游戏根目录的 `UserData/MapHotUpdate` 放入运行时地图包和 `manifest.json`。清单的 `target_scene` 固定为 `Home_Day_001_Modify`，省略时使用同一个默认值。
2. 进入花园，等花园系统和游戏相机就绪后，模块自动读取清单。若配置了 `package_sha256`，后台校验通过后才异步加载 AssetBundle。只有花园是当前活动场景时才会加载或替换地图。
3. 地图包读完后，模块再次确认花园和相机就绪，再激活地图、迁移可见人形 NPC、配置渲染并隐藏匹配的原场景对象。清单设置 `spawn_on_load: true` 时，还会等本地玩家就绪并前往 `player_spawn` 上方 1 米。执行 `~map rollback` 会恢复自动传送之前的位置。
4. 每次进入花园自动尝试一次。若文件缺失或加载失败，使用 `~map status` 查看错误，修正后用 `~map replace` 重试。地图已经加载时，手动替换失败会保留现有地图。
5. 离开花园、卸载模块或执行 `~map rollback` 会取消待激活的地图、卸载当前地图，并恢复仍存在的旧场景对象和已迁移 NPC 的位置。手动回退后，当前这次停留期间暂停自动加载，仍可用 `~map replace` 手动加载。

樱花港清单使用 `compatibility_surfaces: true`。街景材质使用固定日光，保留颜色、贴图、法线、发光与叶片裁切，省去 URP Lit 的运行时光照和实时阴影。此设置适用于樱花港的 Windows Direct3D 11 构建。

## 打包地图

之前场景导出记录中的源游戏资源版本为 Unity `2021.3.45f2c1`。回导游戏应使用与运行中游戏一致的 Unity 编辑器，构建目标为 Windows x64；不要直接使用工作区浏览工程的 Unity 6 打包回导。

从 Blender 导出时只选择地形、建筑、道路等地图几何，不导出此前生成的蓝色 NPC 代理、NPC 父节点、说明文字、预览相机和灯光。游戏里的人物实例由模块保留。导入后检查单位（1 单位 = 1 米）、朝向、材质和地面碰撞体。地图应自包含，避免引用额外分包；当前模块没有加载依赖 bundle 的逻辑。

在 Unity 工程中建立 `Assets/MapHotUpdate/CityMap.prefab`。根节点必须是地图整体，建议结构为：

```text
CityMap
└── Anchors
    ├── Cafe_Aya
    ├── Cafe_Azusa
    ├── Grocery_Shelly
    └── Clothing_Richard
```

将 Blender 场景先导出为 FBX，导入 Unity 后拖入场景并制作成这个 Prefab。把 `BuildMapBundle.Editor.cs` 放到 Unity 工程的 `Assets/Editor/`，执行菜单 `Tools/Map Hot Update/Build City Map Bundle`。构建结果中的 `test_map_c_city` 文件就是地图包；旁边的 `.manifest` 是 Unity 构建信息，不要把它作为 `package_file`。

把地图包复制到：

```text
UserData/MapHotUpdate/test_map_c_city
```

然后把 `manifest.example.json` 复制到 `UserData/MapHotUpdate/manifest.json`，确认 `package_file` 为 `test_map_c_city`，`map_prefab` 为构建日志输出的 Prefab key，并填入锚点映射。例如：

```json
"anchor_by_prefab": {
  "NPC_绫_咖啡店妹妹": "Anchors/Cafe_Aya",
  "NPC_梓_咖啡店姐姐": "Anchors/Cafe_Azusa",
  "NPC_雪莉_杂货店": "Anchors/Grocery_Shelly",
  "NPC_理查德_服装店": "Anchors/Clothing_Richard"
}
```

可用 PowerShell 计算地图包哈希：

```powershell
(Get-FileHash .\\UserData\\MapHotUpdate\\test_map_c_city -Algorithm SHA256).Hash.ToLowerInvariant()
```

把结果写入 `manifest.json` 的 `package_sha256`。

## 聊天指令

需要手动加载或替换时，在游戏聊天输入框发送：

```text
~map replace
```

每次执行都会重新读取 `UserData/MapHotUpdate/manifest.json`，加载并替换地图；首次执行用于加载地图。更新地图包时建议使用新的包文件名，并更新清单的 `package_file`、`version` 和 `package_sha256`，然后再次发送指令。加载进行中重复发送会提示“地图正在加载”。

```text
~map status
```

查询状态、当前地图、NPC迁移数、旧场景匹配数和错误信息。直接发送 `~map` 可查看用法。v1.0.2 起反馈同时显示在本地 Mod 面板和 MelonLoader 日志，不发送公共聊天。

v1.0.3 改为检查 `target_scene` 指定的 `Home_Day_001_Modify` 是否已加载，并明确将地图实例放进该场景，以兼容多场景加载。替换、隐藏和前往地图要求该场景已加载。地图加载成功后才隐藏 `blocked_terrain_names` 指定的原场景对象，以及 NPC 父节点下的非人物子对象。名称包含 `/` 时按父子路径匹配。人物依据 Humanoid Animator 或 `human_npc_prefabs` 精确名单判定；Generic 动画人物需加入名单，名称去掉 `(Clone)`。示例名单来自资源表，实际保留名单需结合游戏实例核对。隐藏保存原状态，模块卸载、回退或离开目标场景时恢复；目前未实现拦截游戏最初的地形加载。

v1.0.4 支持截图中的实例命名：`NPC_绫_咖啡店妹妹_10001`、`NPC_梓_咖啡店姐姐_带垫脚_10002`。优先匹配精确预制体名称，然后仅对已配置人物识别末尾数字实例 ID 和 `_带垫脚` 变体；不会按任意名称前缀识别人物。锚点优先级为完整实例名称、末尾数字 ID、归一化预制体名称。清单已按 ID 10001–10004 配置现有 4 个锚点；其余人物保持原可见状态，没有配置锚点则不移动。

v1.0.5 针对运行诊断中“13 个网格正常、8 个在视锥内、全部使用 Standard 但不可见”增加材质兼容修复。仅为地图的 Standard/缺失/不受支持材质创建独立替代材质：SRP 优先使用运行时可找到的 URP/Unlit，否则退回 Unlit/Color、Sprites/Default；保留材质颜色并使用白色纹理，不依赖已隐藏 TOD 的灯光。此路径用于当前纯色测试城市，不保留 Standard 的纹理和 PBR 外观。关闭城市自身的动态遮挡，避免原场景烘焙遮挡数据影响；不改全局相机遮挡设置。替代材质在地图卸载时释放；诊断记录当前管线与材质 pass。相机或 Shader 初始化失败时中止本次加载，保留旧场景。实际显示效果需要游戏内确认。

v1.0.6 在确认游戏为 URP、v1.0.5 城市可见后增加阴影：城市材质优先 URP Lit/Simple Lit，开启 ShadowCaster 和 ReceiveShadows，粗糙非金属表面；找不到 Lit 时继续 Unlit 并明确提示无法投影。地图自带可卸载方向光（原 TOD 方向光已随隐藏目标关闭），设为 RenderSettings.sun，启用 URP 主光阴影、相机 renderShadows，阴影距离至少 60 米；管线支持软阴影时使用软阴影，否则硬阴影。卸载、回退、离开目标场景时释放灯光，并在设置仍为本模块写入值时恢复管线/相机/太阳光。诊断包含模型投影/接收开关、灯光类型及阴影强度。最终外观和游戏 Shader 阴影变体是否完整仍需实机验证。

- `~map hide`：重新读取清单，在目标场景直接隐藏配置对象和非人物 NPC，无需重载地图包。
- `~map render`：选择主相机（没有主相机时选择输出到屏幕的游戏相机），将城市渲染器设为该相机已启用、且原场景几何最常使用的层；没有场景层样本时选相机启用的非 UI/Ignore Raycast 层。只调整城市对象，启用其渲染器、清除 forceRenderingOff 和 ShadowsOnly；加载时自动执行。修改相机后可手动重试。
- 替换与前往锚点后自动生成诊断：记录玩家距城市范围、相机视锥匹配数、层匹配数及交集、材质 Shader 支持、网格顶点数、灯光状态。视锥匹配不代表已通过遮挡或材质渲染。
- `~map inspect`：导出 `UserData/MapHotUpdate/diagnostics.txt`，包括玩家位置、地图渲染器及 bounds、场景根节点和 NPC 映射。
- `~map goto`：前往清单 `player_spawn` 指定的现有地图锚点上方 1 米。测试地图没有独立 PlayerSpawn，示例使用 `Anchors/Cafe_Aya`，执行前需已加载地图。

其他玩家的消息不会执行这些指令，模块卸载时移除自己的 Harmony 补丁。

宿主动作仍可使用：

- `map-load`：加载并激活地图
- `map-status`：输出当前状态
- `map-rollback`：取消加载、恢复原花园，并暂停本次停留的自动加载
