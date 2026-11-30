# 海滨城市 COAST.001

完整可行走的低多边形城市外景：140×120 米陆地、20 栋建筑，商业街、住宅区、市政广场、公园池塘、海滨步道、码头及灯塔。建筑包含窗框、阳台、屋檐、烟囱、店招和遮阳篷，街道包含路灯、树木、长椅和护栏。建筑为封闭外景，无室内、动态交通或海浪动画。

## 使用

已安装到 `D:\TapTap\PC Games\176228\UserData\MapHotUpdate`。进入 `Home_Day_001_Modify` 后，在游戏聊天输入：

```text
~map replace
~map status
```

需要回到出生点时使用 `~map goto`。模块仍为已确认能导入的 v1.0.6。新增地图只替换地图包和清单，不需要重编译模块。

六个原有人形 NPC 的映射：

| ID | 现有 NPC | 位置 |
|---|---|---|
|10001|NPC_绫_咖啡店妹妹|咖啡店前 Cafe_Aya|
|10002|NPC_梓_咖啡店姐姐|咖啡店前 Cafe_Azusa|
|10003|NPC_雪莉_杂货店|杂货店前 Grocery_Shelly|
|10004|NPC_理查德_服装店|服装店前 Clothing_Richard|
|10007|NPC_夕月_饰品店|饰品店前 Jewelry_Yuyue|
|10008|NPC_常苔石_海边小摊|海滨摊位旁 Seaside_Changtaishi|

本地图只有位置锚点，NPC 继续使用游戏原实例及原隐藏状态。清单保留 24 项人形白名单和原先 8 项场景隐藏配置。玩家独立出生点为 `Anchors/PlayerSpawn`。

## 重建

1. Blender 5.2 后台运行 `create_city.py`，输出 `artifacts/coastal-city/CoastalCity.blend` 和布局数据。
2. 打开该 blend，运行 `export_and_preview.py` 导出 FBX；后台传 `-- render` 渲染三个预览机位。导出端已根据 Unity 一米探针实测对 XY 预旋转，源模型保持 Blender 的东/北/上坐标。
3. Unity 2021.3.45f2c1 项目 `C:\Users\86156\Desktop\工具\地图项目\My project` 的 `Assets/Editor/BuildCoastalCity.cs` 对应本目录同名源码。菜单 Tools/Coastal City/Build Bundle 构建 Windows64 LZ4 包。
4. 也可写入 `Assets/CoastalCity/build.request`：`{"sourceRoot":"C:/Users/86156/Desktop/工具/mod"}`，刷新资源并等编辑器完成编译；请求只消费一次，失败需要重发。
5. `powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/CoastalCity/Install-CoastalCity.ps1` 备份旧地图并安装。脚本不改变永久执行策略。

输出位于 `artifacts/coastal-city`。Unity 新资产单独放在 `Assets/CoastalCity`，旧地图资产保留。

## 碰撞和性能

最终城市 35 个 MeshRenderer、101076 个三角面、253 个材质子网格槽位、18 个静态非凸 MeshCollider、7 个锚点。35 个渲染对象不等于 35 次绘制；实际帧率需在游戏中测量。

`COL_` 分块包含地面、建筑、海滨护栏等实体碰撞；`DEC_` 包含窗框、店招等装饰，不附加碰撞。模型按 35 米格网分块，Unity 不再合并。预览中的灯光由 Blender 使用；地图包无灯光，由运行时 v1.0.6 提供太阳。

## 还原

初次安装备份在游戏地图目录的 `backups/before-coastal-20261130-030203`，包含旧清单和旧地图包。恢复其清单至地图目录，再在游戏输入 `~map replace` 即可加载原测试地图。旧包也保留在地图目录。

预览来自 Blender，不能据此认定游戏内效果、帧率或完整行走体验已经实测。
