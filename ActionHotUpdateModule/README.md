# 角色动作与同房跟随

进入可操作角色的场景后按 `F8` 试播《Don't Forget Me》第一段，播放时再按一次可停止。移动也会取消播放。

按 `Alt+9` 打开 Mod 控制台，在输入框输入指令并按回车。

| 指令 | 用途 |
| --- | --- |
| `~action list` | 列出当前动作的 ID、名称与目录来源 |
| `~action play dont_forget_me_01` | 播放第一段。末尾数字可换成 `01` 到 `07` |
| `~action play dont_forget_me` | 连续播放《Don't Forget Me》的 7 段骨骼动作，共 188.87 秒 |
| `~action stop` | 停止动作并还原骨骼 |
| `~action status` | 查询模块版本、所在房间、中继状态、骨骼帧数、远端角色匹配和按钮注册情况 |
| `~action reload` | 重读本地覆盖文件并触发服务器同步 |
| `~action sync` | 仅同步服务器动作，立即反馈结果 |

全身版还可单独播放 `dont_forget_me_01` 到 `dont_forget_me_07`。开始播放时会报告当前角色实际绑定的骨骼数量。每个角色只会使用自己模型中存在且能匹配的骨骼。VMD 未包含源模型骨架，导入器以近似骨长烘焙腿部 IK。导入内容为骨骼动作。

## 同房跟随

双方在 Mod 控制台执行 `up` 更新模块，并执行 `~action sync` 检查服务器动作目录。两人进入同一场景和频道后，一人开始播放，另一人靠近到水平 2.5 米且高差 2 米以内，点击游戏的「跟随动作」。跟随会从领跳者当前进度播放，移动即可退出。通过本地覆盖或内置目录播放的动作只在本机可见。

动作播放期间，可在两台客户端执行 `~action status`，核对房间、远端状态和角色匹配。按钮显示为「已注册」表示模块已调用游戏的交互接口，实际可见性以游戏界面为准。

## 通过热更新服务器发布动作

1. 在 `Mods/Resources/action/actions.json` 的 `actions` 数组中加入新动作。
2. 发布完整 MMD 动作目录。仓库对应目录位于 `GameMods/Mods/Resources/action`。
3. 在 `Resources` 目录运行 `generate_manifest.cmd -NoPause -Root action`。每次修改动作文件后都要重新生成清单。客户端根据清单中的文件大小和 SHA-256 校验资源。
4. v1.1.1 及以上客户端在模块加载时和运行中每 60 秒检查一次。可用 `~action sync` 或 Mod 控制台的 `up` 立即检查。后续只发布动作文件和资源清单即可。

删除服务器目录中某个条目可撤回该动作，发布 `{"schema":1,"actions":[]}` 可撤回整组动作。断线、资源缺失或校验失败时，保留上次加载成功的服务器目录。正在播放的动作会用原数据播完。

## 本地覆盖和数据格式

游戏端自动把服务器目录缓存到 `UserData/Action/actions.cache.json`。在同一目录放置 `actions.json` 可整体覆盖动作目录，编辑或删除后执行 `~action reload`。删除后恢复服务器目录。覆盖文件无效时，保留之前生效的目录。

目录根对象包含 `schema` 和 `actions`。旧版 `schema: 1` 最大 256 KiB，新版 `schema: 2` 最大 8 MiB。每段动作包含 `id`、`duration`（0.2–30 秒）、`fade` 和轨道，还可写 `label`。每条通道接受 2–600 个关键帧，时间从 0 严格递增，末帧等于动作时长。

- `tracks` 保留 `leftUpper`、`leftLower`、`rightUpper`、`rightLower` 四种手臂方向。每帧为 `[秒, x, y, z]`，指向下一关节，采用角色空间，`x` 向右、`y` 向上、`z` 向前。
- `bones` 用于 `schema: 2`。键可以是 `human:Hips` 等 Unity `HumanBodyBones` 名称，也可以是 `path:Bip001/Bip001 Pelvis` 等相对于当前角色模型根的精确骨骼路径。每个骨骼可有 `rotation`（`[秒, x, y, z, w]` 四元数）和 `offset`（`[秒, x, y, z]` 平移，每轴 ±5 Unity 单位）。增量使用静止姿势的模型轴。模块优先读取 Avatar 或蒙皮绑定姿势。缺少绑定数据的骨骼使用开始播放时的局部姿势估算。
- v1.2.1 起，全身动作可设置 `"keepHandsOutsideTorso": true`。模块根据当前角色的肩宽和躯干长度估算避让范围，修正进入该范围的手腕，保留手部朝向。该范围是近似包络，效果随角色模型而异。
- v1.2.3 起，全身动作可加 `armDirections`。它使用与 `tracks` 相同的四条手臂方向轨道，坐标轴随角色躯干当前姿势变化。双臂方向从源动作采样，避免将角色当前手臂姿态当作源动作的起始姿态。
- `schema: 2` 还可在根对象加入 `sequences`，例如 `[{"id":"dance","parts":["dance_01","dance_02"]}]`。分段使用相同的 `bones` 选择器和躯干避让选项，相邻片段共用接缝帧。整曲仅在开头和结尾淡入淡出。动作和序列合计最多 32 个。

在仓库根目录可以运行 VMD 转换器。传入 `--base` 可合并已有动作。长动作自动输出分段和全长播放 ID。

```powershell
python tools/ActionVmdImport/import_vmd.py 'dont forget me.vmd' actions.json --id dont_forget_me --label 'Don''t Forget Me' --target-rest-angle 41.3 --keep-hands-outside-torso --retarget-arm-directions --max-error 3
```

可在仓库根目录运行以下命令，以 CMU 格式的 BVH 文件生成动作 JSON。导入器支持 `--id`、`--side` 和帧范围，多个生成文件中的动作可合并到同一个 `actions` 数组。

```powershell
python tools/ActionBvhImport/import_cmu.py 141_16.bvh custom-actions.json --start-frame 6
```

## 构建和发布

按仓库根说明准备本地引用后，在仓库根目录构建。为单独发布，先输出到独立目录。

```powershell
$out = Join-Path $PWD 'artifacts/action-module-stage'
dotnet build .\ActionHotUpdateModule\ActionHotUpdateModule.csproj -c Release -p:ModsDirectory="$out"
```

把 `ActionHotUpdateModule.dll` 放入更新服务器的文件目录，再把生成清单中 ID 为 `action` 的条目合入服务器的现有清单。执行项目的 `up` 指令后，客户端会在运行中下载并加载新版本。更新模块代码前应增加项目的 `Version`。

## BVH 导入示例来源

上面的 BVH 导入命令使用 Carnegie Mellon University Motion Capture Database 的 141-16，跳过前六帧并仅提取右臂方向。使用条款见 CMU 数据库首页。 [CMU 141](http://mocap.cs.cmu.edu/search.php?subjectnumber=141) · [BVH 镜像](https://github.com/una-dinosauria/cmu-mocap/blob/master/data/141/141_16.bvh) · [使用条款](http://mocap.cs.cmu.edu/)

> The data used in this project was obtained from mocap.cs.cmu.edu. The database was created with funding from NSF EIA-0196217.
