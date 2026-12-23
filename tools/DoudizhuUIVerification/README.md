# 斗地主牌桌离线验证

此项目直接编译生产 `DoudizhuTable.cs`，用记录式 Unity API stub 调用实际 `Draw`，检查座位、缩放、手牌边界、点击命中、按钮禁用、发送载荷、状态同步和资源释放。扩展检查覆盖三种自身座次下三席位的 1/10/20 张出牌区、不遮手牌或操作区、三家出牌不互叠、连续及重复快照、轮到某人清理其旧牌、新轮空牌、换局与版本缺口清理，以及外部 GUI tint/disabled/matrix 隔离与恢复。对家最多十列两行，自己最多二十列单行。

此项目不加载 Unity，不发送操作系统鼠标事件，也不验证真实联机。`DoudizhuAvatars` 使用独立 stub，始终返回 null 来覆盖中性备用头像；`headId`/地主等诊断字段可在这里检查，但实际 `UIReader` / `UIResLoader` 加载、共享资源生命周期、头像图集裁剪和真实字体渲染必须实机验收。

从仓库根目录运行：

```powershell
dotnet run --project .\tools\DoudizhuUIVerification -c Release
```

传入导出路径可记录示例牌局的绘图指令与纹理：

```powershell
dotnet run --project .\tools\DoudizhuUIVerification -c Release -- .\tools\DoudizhuUIVerification\playing-draw.json
python .\tools\render_doudizhu_ui_preview.py --target .\artifacts\ddz141-ui-preview.png
```

导出示例同时保留左右玩家已观察到的出牌，并带有同一帧的 `layout` 诊断信息。验证报告输出在本目录 `verification-report.json`，可复制为发布版报告。

预览脚本需要 Pillow 和 Windows 微软雅黑字体，近似字体排版与纹理九宫格拉伸；生成的图片明确标注为非实机截图和头像仅实机加载。真实游戏启动并加载对应版本后，另用 `tools/doudizhu_ui_live_acceptance.py` 执行实机鼠标验收。
