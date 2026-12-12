using System;
using Il2Cpp;
using Il2CppProtocol;

namespace MemorialPlacementModule;

internal static class MemorialAction
{
    internal static int Resolve(Action<string> report)
    {
        var configs = ExpressionConfigureManager.Expression;
        if (configs == null) return 0;
        int found = 0;
        foreach (var config in configs)
        {
            var text = StringConfigureManager.FindStringExpression(config.TextID, false);
            if (text == null) continue;
            bool match = false;
            for (var i = 0; i < text.Text.Count; i++)
                if (text.Text[i]?.Trim() == "跪下捶地") match = true;
            if (!match) continue;
            report($"跪下捶地配置候选：id={config.ID}, text={config.TextID}, type={config.ExpressionType}, path={UnitEmotionSystem.Instance.GetEmotionActionPath(config.ID)}");
            if (config.ExpressionType != eExpressionType.Action) continue;
            if (found != 0 && found != config.ID) throw new InvalidOperationException("跪下捶地存在多个动作配置，拒绝猜测");
            found = config.ID;
        }
        if (found != 0)
        {
            var path = UnitEmotionSystem.Instance.GetEmotionActionPath(found);
            if (string.IsNullOrWhiteSpace(path) || path == "Assets/ResBundle/.prefab")
                throw new InvalidOperationException("跪下捶地动作资源路径无效：" + found);
            report($"已精确匹配动作：跪下捶地，id={found}, path={path}");
        }
        return found;
    }
    internal static void Play(int id, Action<string> report)
    {
        var player = mod.TipMsgCore.i?.mainplayer;
        var unit = player == null ? null : player.GetComponent<Unit>();
        if (id <= 0 || unit == null) throw new InvalidOperationException("祭奠动作或本地玩家尚未就绪");
        UnitEmotionSystem.Instance.PlayEmotionAction(unit, id, true);
        report("已触发祭奠：跪下捶地，id=" + id);
    }
}
