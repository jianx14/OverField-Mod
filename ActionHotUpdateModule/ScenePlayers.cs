using System.Globalization;
using Il2Cpp;
using Il2CppInutan;
using UnityEngine.SceneManagement;

namespace ActionHotUpdateModule;

internal readonly record struct ScenePlayer(long Id, string Name, Unit Unit);

// Unity-thread only. PlayerEntities contains the game's scene roster, including players
// whose models may not be loaded yet. Resolve the current native unit on every lookup.
internal static class ScenePlayers
{
    // Instance lazily initializes these systems, even on the logo screen. Only the game should do that.
    private static PlayerSystem? System => SingletonMono<PlayerSystem>._Instance;

    internal static Unit? LocalUnit => System?.MainCharacterEntity?.Unit;

    internal static bool TryGetLocal(out ScenePlayer player, out string scope)
    {
        player = default;
        scope = "";
        var scene = SceneManager.GetActiveScene();
        var system = System;
        if (system == null || !scene.IsValid() || !scene.isLoaded) return false;
        var id = system.MainPlayerID;
        var model = system.MainPlayerEntity?.PlayerModel;
        var unit = system.MainCharacterEntity?.Unit;
        if (id <= 0 || model == null || model.PlayerId != id || !IsVisible(unit)) return false;
        if (!TryGetScope(scene, out scope)) return false;
        player = new ScenePlayer(id, model.NickName ?? "", unit!);
        return true;
    }

    internal static bool TryGetRemote(long id, out ScenePlayer player)
    {
        player = default;
        if (id <= 0 || !TryGetLocal(out var local, out _) || id == local.Id) return false;
        var system = System;
        var entities = system?.PlayerEntities;
        return entities != null && entities.TryGetValue(id, out var entity) &&
            TryResolveRemote(local, id, entity, out player);
    }

    internal static IEnumerable<ScenePlayer> VisibleRemotes(ScenePlayer local, Func<long, bool> include)
    {
        var entities = System?.PlayerEntities;
        if (entities == null) yield break;
        foreach (var entry in entities)
        {
            if (entry.Key <= 0 || entry.Key == local.Id || !include(entry.Key)) continue;
            if (TryResolveRemote(local, entry.Key, entry.Value, out var player)) yield return player;
        }
    }

    private static bool TryResolveRemote(ScenePlayer local, long id, PlayerEntity? entity, out ScenePlayer player)
    {
        player = default;
        var model = entity?.PlayerModel;
        if (model == null || model.PlayerId != id || model.IsPlayerSelf) return false;
        // The native getter assumes the team, team model and character dictionary already exist.
        // Scene roster entries may arrive before the remote team has finished loading.
        var team = entity?.TeamEntity;
        var teamModel = team?.TeamModel;
        var characters = team?.CharacterEntities;
        if (teamModel == null || characters == null ||
            !characters.TryGetValue(teamModel.MainCharacterID, out var character)) return false;
        var unit = character?.Unit;
        if (!IsVisible(unit) || unit == local.Unit || unit!.gameObject.scene.handle != local.Unit.gameObject.scene.handle)
            return false;
        player = new ScenePlayer(id, model.NickName ?? "", unit);
        return true;
    }

    private static bool IsVisible(Unit? unit) => unit != null && unit.gameObject.activeInHierarchy &&
        unit.gameObject.scene.isLoaded && unit.UnitScripts?.UnitRoot_Model is { } model && model != null && model.activeInHierarchy;

    private static bool TryGetScope(Scene scene, out string scope)
    {
        scope = "";
        var render = SingletonMonoActived<SceneSystem>._Instance;
        var manager = SingletonMono<ScenesManagerSystem>._Instance;
        if (render == null || render.LastSceneLoadIsRunning || manager == null || manager._WaittingNextSceneData) return false;

        // The HomeSystem channel is a long, including private homes keyed by a player's UID.
        if (scene.name == "Home_Day_001_Modify")
        {
            long channel = IHomeSystem.sys?.channelId ?? 0;
            if (channel <= 0) return false;
            scope = "home:" + channel.ToString(CultureInfo.InvariantCulture);
            return true;
        }

        // Channel numbers may repeat across maps. A notice from the previous scene cannot identify this instance.
        var data = manager._SceneDataNotice?.Data;
        int sceneId = render.CurrentSceneID;
        if (data == null || sceneId <= 0 || data.SceneId != (uint)sceneId || data.ChannelId == 0) return false;
        scope = FormattableString.Invariant($"world:{sceneId}:{data.ChannelId}");
        return true;
    }
}
