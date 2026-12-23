# 斗地主本地欢乐豆验证

在仓库根目录运行：

```powershell
dotnet run --project tools/DoudizhuWalletVerification/DoudizhuWalletVerification.csproj -c Release
```

项目链接生产钱包源文件，目标为 net6.0，仅引用仓库现有 Newtonsoft.Json，不依赖 Unity 或 NuGet 测试框架。每次运行在输出目录创建唯一测试目录，结束后清理，不读取实际用户钱包。

钱包 API：

```csharp
internal sealed class DoudizhuWallet
{
    public DoudizhuWallet(string path);
    public void Observe(JObject? state, string selfId);
    public JObject Diagnostics(string matchId = "");
}
```

`state` 是 arcade 内层快照。构造时直接读取或创建文件，初始余额 10000；只有完整三人、自己是成员、地主和胜方有效、`exists=true`、`gameType=doudizhu`、`phase=finished`、`ddz.reason=empty_hand` 才能结算。叫分取有效 `ddz.bids` 的最高值 1..3。取消、旁观、非正常结束和不完整快照不改余额或去重记录。

`ddz.settlementCap` 必须是开局冻结的最少玩家余额，为正整数；缺少此字段时不结算。每份金额为 `min(100 * bid * multiplier, settlementCap / 2)`，除法向下取整，地主两份、农民一份。炸弹/王炸由服务端累计 `bombCount`，`multiplier` 必须等于 `1 << bombCount`，计数范围为 0..14；只有这两个字段均缺失时兼容为计数 0、倍率 1。任一字段存在时必须两者均合法。不推测春天倍率。

损失再次限制为本地可用余额，余额清零时立即补给 10000。`lastSettlement.delta` 是实际输赢，`refill` 单独表示补给，`balance` 是补给后余额；明细还含 `channel,matchId,bid,multiplier,bombCount,settlementCap,landlord,won`，其中后两项为布尔值。传入非空 `Diagnostics(matchId)` 时，最近结算不属于该局则返回 `lastSettlement=null`。顶层另有 `balance,initialGrant,baseScore,refillAmount,error,storagePath,multiProcessSupported`；`refillAmount=10000` 是补给规则常量。

文件同时保存余额和完整结算账本，以频道（不区分大小写）和 matchId（区分大小写）组成唯一键。写入同目录临时文件并 flush 后使用原子替换；成功前不更新内存余额或去重记录。读取时逐项核对账本与余额，坏文件或已知文件丢失会明确报错并停止结算保存，保留原文件，不自动回退旧备份或重新赠币。初始化或后续 IO 错误可在后续任意快照重试，因此大厅阶段即可恢复余额显示和开局余额上报；修复坏文件后也可重试。健康状态的非终局快照不访问磁盘。

同一个加载的程序集内的实例通过静态锁串行化，并在写前重读，覆盖正常热加载后重建实例、重启及重复快照。多进程或两个独立加载的程序集同时写同一文件不受支持；诊断明确返回 `multiProcessSupported=false`。保留完整账本以永久去重，文件大小和读写成本随完局数量增长。

验证覆盖所有席位/地主身份/输赢/叫分组合、倍率 1/2/4/16384、王炸等效、旧倍率字段兼容、倍率非法组合、最低余额封顶与零和、1 豆零输赢、重复/重建/跨频道/唯一键碰撞、清零补给、取消/断线/超时/旁观/畸形快照、两实例及并发调用、JSON 与账本损坏、原子替换失败和文件读取失败后重试。写失败测试使用 Windows 文件共享标志阻止替换，因此该完整验证项目面向 Windows 运行。
