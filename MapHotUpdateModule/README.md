# MapHotUpdateModule

地图热更新模块，遵循以下启动规则：

1. `OnLoad` 不加载地图包，只登记 `-------------------------------------------NPC(Clone)` 下的真实人形 NPC。
2. 只接受含 Animator、SkinnedMeshRenderer 或 `NPC_` 名称的角色对象；名称包含 item/prop/drop/weapon/物品/道具等的对象会排除。
3. 启动时按 `manifest.json` 的 `blocked_terrain_names` 禁用旧地形；没有清单时使用 `Terrain`、`TerrainRoot`、`MapTerrain`、`MAP_A_TERRAIN` 四个默认名称。
4. `map-load` 在主线程启动 AssetBundle 异步准备，先做 SHA-256 校验，再加载 `map_prefab` 到 inactive staging 实例。
5. 地图实例激活成功后，按 NPC ID 或 Prefab 查找锚点，只迁移可见 NPC；隐藏 NPC 保持原位置和状态，不强制分配锚点。
6. 迁移失败会销毁 staging 实例并恢复 NPC 原来的位置、旋转和可见状态。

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

## 聊天指令（v1.0.1）

模块热更新到 v1.0.1 后，本地玩家在聊天输入框发送：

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
- `map-rollback`：卸载当前地图
