using Il2Cpp;
using Il2CppInutan;
using mod;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ArcadeModule;

/// <summary>Local-only native beacon investigation. Never sends original MP requests.</summary>
public static class ArcadeBeaconProbe
{
    static OnlineTeamBeacon? _beacon;
    internal static void Clear()
    {
        if (_beacon == null) return;
        var beacon = _beacon;
        beacon.TakeBack(false);
        beacon.Recycle();
        _beacon = null;
    }
    public static void Run(string action, string path)
    {
        var report = new JObject { ["action"] = action };
        try
        {
            var player = TipMsgCore.i?.mainplayer;
            if (player == null) throw new InvalidOperationException("Player is unavailable");
            if (action == "create")
            {
                if (_beacon != null) throw new InvalidOperationException("Probe already exists; clear it first");
                if (OnlineTeamSystem.Instance.ownBeacon != null) throw new InvalidOperationException("Native beacon already exists");
                _beacon = OnlineTeamBeacon.Get(OnlineTeamGameType.Casual);
                _beacon.Initialize(PlayerSystem.Instance.MainPlayerID, player.transform.position, player.transform.eulerAngles.y, CarryStat.HasPutDown);
                _beacon.SetInfo("消失方块 · 本地信标检查", 1, 1, 16);
                // Native UpdateButtons may rebuild buttons after placement. Disable the interaction
                // component throughout this probe so original MP callbacks cannot be clicked.
                if (_beacon.unitButtons != null) _beacon.unitButtons.enabled = false;
                _beacon.DestroyButtons();
            }
            if (action == "pick") _beacon?.PickUp(player.GetComponent<Unit>(), false);
            if (action == "put") _beacon?.PutDown(player.transform.position + player.transform.forward * 2, player.transform.eulerAngles.y, false);
            if (action == "clear") Clear();
            if (_beacon != null)
            {
                report["stat"] = _beacon.stat.ToString();
                report["active"] = _beacon.gameObject.activeInHierarchy;
                report["id"] = _beacon.id;
                report["position"] = _beacon.transform.position.ToString();
                report["picker"] = _beacon.picker != null;
                report["carryItem"] = _beacon.carryItem != null;
            }
            report["success"] = true;
        }
        catch (Exception ex) { report["error"] = ex.ToString(); }
        System.IO.File.WriteAllText(path, report.ToString());
    }
}
