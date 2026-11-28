# 游戏场景导出试验

从本机游戏 YooAsset 包读取家园 `Home_Day_001_Modify`，目标是生成可在 Unity 中浏览的场景。原游戏的服务器、脚本逻辑、专用 Shader 不属于该试验的还原范围。只读取游戏文件，输出到工作区。

## 路线

1. `map_scene.py` 复用已有 YooAsset manifest 解析器，从最新 manifest 解析场景和传递依赖，检查大小、MD5、CRC32。默认输出 `artifacts/scene-export-20261123/scene-map.json`。
2. `Offline` 使用已有 AssetStudio DLL 读取资源。默认仅检查，`--export` 仅导出目标场景容器内的根节点为 FBX，避免把所有依赖 prefab 当成场景实例。
3. `UnityProject` 包含 Unity 编辑器导入器、独立资产转换器和自由飞行相机。支持尝试原生场景 bundle，或导入离线 FBX。实际成功路径及验证结果以交付目录报告为准。

## 离线导出

```powershell
python tools/SceneExport/map_scene.py
# 可通过 --scene 场景名片段选择其他场景，--output 指定不同输出目录
dotnet build tools/SceneExport/Offline/Offline.csproj -c Release
tools/SceneExport/Offline/bin/Release/net6.0/Offline.exe artifacts/scene-export-20261123 --export
```

依赖引用本仓库已有 `tools/ModelExport/Offline/bin/Release/net6.0` 中的 AssetStudio 及 FBX 原生 DLL。需要先准备角色导出工具依赖（参照 `tools/ModelExport/README.md`）。

## 验证边界

源文件哈希通过不表示导出后视觉完全还原；FBX 不包含原游戏完整组件体系。`playmode-validated` 表示 Unity 能加载生成场景进入 Play 模式，不能据此声称战斗、交互、联网或任务系统可运行。材质回退需要观察实际画面；粒子、灯光、地形、碰撞及烘焙数据需按实际导出路径逐项确认。
