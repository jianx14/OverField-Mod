# PlaybackSync 独立行为验证

运行：

```powershell
dotnet run --project tools/BilibiliSyncVerification/BilibiliSyncVerification.csproj --configuration Release
```

目标框架 net6.0，仅使用 BCL。项目通过 Compile/Link 直接编译 `../../BilibiliScreenModule/PlaybackSync.cs`；没有复制状态机，没有 Unity、网络或真实等待。全部时间均为测试传入的虚拟单调秒数。退出码 0 表示全部通过，1 表示存在失败。

本次运行：SDK 9.0.308，Release，**25/25 passed; 0 failed**，退出码 0。

25 项独立行为断言覆盖（含无帧打断既有偏差计数的回归项）：初始 8 秒宽限、边界到期及连续三次大偏差、小误差正常播放、恰好 3 秒/略超过 3 秒、正常采样打断偏差计数、无帧禁止自动 seek、首次有帧重新积累、pending 防重入、15 秒 callback 缺失恢复、force 排队、complete 后使用最新 target（含已经到达该 target 的情况）、force 超时恢复、complete 后 8 秒冷却、显式 force 绕过初始宽限及冷却、0.15 秒边界、暂停精准校正、正反向漂移、reset 清 pending/force/计数及重启宽限，以及每秒慢缓冲同步。

慢缓冲模拟持续 60 秒：每秒调用一次同步，position 一直落后，seek 4 秒后完成，pending 期间无帧。实际 seek 秒数精确为 **10, 24, 38, 52**。

## Review 建议（未修改产品）

1. **无帧打断偏差计数已由主线修复并通过回归。** Reset(0) 后 t=8/9 有帧且大偏差，t=10 无帧，t=11/12/13 再有帧且大偏差，仅 t=13 seek；验证第 25 项覆盖此场景。主线在 `!hasFrame || !playing` 时清零计数符合连续采样要求。

2. **Complete 无 pending/操作代际校验。** 旧 seek 在 t=0 发起，t=1 排队 force，t=15 超时后新 seek 发起；若旧 seek 的延迟 complete 在 t=15.1 到达，`Complete(15.1)` 会把新 seek 的 pending 清除。随后 force 可以重入。应在调用层隔离旧播放器/旧 source 的事件，并尽可能为 reset/open/seek 引入代际约束。只增加 `if (!_pending) return` 能避免闲置回调重启冷却，无法区分新 pending 中旧回调；Unity 无操作 ID 时需要明确超时恢复和旧回调隔离策略。

3. **暂停自动校正也受 8 秒宽限/冷却及 hasFrame 约束。** 例如 `Reset(0)` 后 t=1 暂停且位置偏差 10 秒，非 force 调用返回 false，直到 t=8 才校正。这与当前测试“暂停在宽限之后精确至 0.15 秒”一致。若产品要求用户点击暂停后立即精准定位，应由明确的暂停/拖动事件传 force，或单独定义暂停路径策略；不要将每秒状态推送都变成 force。

4. **接入前置条件。** 新 source/open 时要调用 Reset，实际 seek 完成事件才调用 Complete；仅在 ShouldSeek 返回 true 后执行 time 赋值。若 player 不允许 seek、赋值失败或未实际提交，不能遗留 pending 而等待 15 秒。force 排队不存旧 target，要求 complete 后下一次同步传入最新 target；若期望回调当场处理，需要调用层主动安排该同步。

该验证只验证纯状态机，不能证明 Unity 解码器实际帧率、seekComplete 的触发时机或播放器接入正确。产品文件没有由本任务修改。
