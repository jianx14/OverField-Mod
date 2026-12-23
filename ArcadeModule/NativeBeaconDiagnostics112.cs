using Il2Cpp;
using Il2CppInutan;
using MelonLoader;
using mod;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ArcadeModule;

/// <summary>Versioned, main-thread probes avoid resolving an older hotloaded assembly.</summary>
public static class ArcadeAcceptance148Release
{
    static Il2CppSystem.Action<AbstractPanel>? _opened;
    static UIResLoader? _loader;
    static GameObject? _home;
    public static void UpdateNetwork() => _ = ModLoader.LogicUpdater.Instance.CheckSingleModuleAsync("logic_main");
    public static void UI(string action, string path) => NativeArcadeUI.Verify(action, path);
    public static void Beacon(string action, string path) => NativeArcadeBeacon.Verify(action, path);
    public static void Table(string action, string path) => (ArcadeRuntime.Current ?? throw new InvalidOperationException("Arcade runtime not loaded")).VerifyDoudizhu(action,path);
    public static void Scratch(string action, string path)
    {
        try { (ArcadeRuntime.Current ?? throw new InvalidOperationException("Arcade runtime not loaded")).VerifyScratch(action, path); }
        catch (Exception ex) { File.WriteAllText(path + ".action-error.txt", ex.ToString()); }
    }
    public static void Capture(string action, string path)
    {
        try
        {
            if (action == "hud-put" || action == "hud-recycle" || action == "hud-jump-down" || action == "hud-jump-up" || action == "hud-dodge")
            {
                var root = GameObject.Find("ModArcade_NativeCarryView");
                var pathInView = action == "hud-put" ? "Canvas/StateRoot/Rect/右下模块/放下按钮/按钮" : action == "hud-recycle" ? "Canvas/StateRoot/Rect/右上模块/退出按钮/按钮" : action == "hud-dodge" ? "Canvas/StateRoot/Rect/右下模块/闪避按钮/按钮" : "Canvas/StateRoot/Rect/右下模块/跳跃按钮/按钮";
                var b = root.transform.Find(pathInView).GetComponent<UGUI_ButtonEvent>();
                var e = new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current);
                if (action == "hud-jump-down") b.OnPointerDown(e);
                else if (action == "hud-jump-up") b.OnPointerUp(e);
                else { b.OnPointerDown(e); b.OnPointerUp(e); b.OnPointerClick(e); }
            }
            else if (action == "views")
            {
                var views = new JArray();
                foreach (var v in UnityEngine.Object.FindObjectsOfType<UI_TeamGamePlay_ViewAPI>(true))
                    views.Add(new JObject { ["name"] = v.name, ["ptr"] = v.Pointer.ToString(), ["active"] = v.gameObject.activeInHierarchy, ["ctrl"] = v.Ctrl?.Pointer.ToString() });
                foreach (var s in UnityEngine.Object.FindObjectsOfType<UITeamGamePlaySystem>(true))
                    views.Add(new JObject { ["system"] = s.name, ["ptr"] = s.Pointer.ToString(), ["active"] = s.IsActive, ["view"] = s._ViewAPI?.Pointer.ToString() });
                File.WriteAllText(path + ".views.json", views.ToString());
            }
            else if (action == "home")
            {
                _loader ??= UIResLoader.Allocate();
                var prefab = _loader.GetGameObject("Assets/ResBundle/UI/UI_Root_Home/Processed/UI_Root_Home.prefab");
                File.WriteAllText(path + ".prefab.json", new JObject { ["prefab"] = prefab?.name }.ToString());
                if (prefab != null)
                {
                    _home = prefab;
                    _home.transform.SetParent(UIMainSystem.Instance.ViewAPI.transform.parent, false);
                    var v = _home.GetComponent<UI_Home_ViewAPI>();
                    v.OnInit();
                    v.Set_Main_Active(true); v.Set_LeftUp_Active(false, false);
                    v.Set_Pickup_Active(false); v.Set_Bag_Active(false); v.Set_Eye_Active(false);
                    v.Set_MoveBack_Active(false); v.Set_MoveForward_Active(false); v.Set_MoveLeft_Active(false); v.Set_MoveRight_Active(false);
                    v.Set_RemotePickUp_Active(false); v.Set_RemoteTakeBack_Active(false);
                    v.Set_ApplyRoomDecor_Active(false); v.Set_RestoreRoomDecor_Active(false);
                    v.Set_Putdown_Active(true); v.Set_Recycle_Active(true);
                    v.Set_Main_Active(false);
                    foreach (var h in UnityEngine.Object.FindObjectsOfType<UI_TeamGamePlay_ViewAPI>(true)) h.gameObject.SetActive(false);
                    File.WriteAllText(path + ".tree.json", PanelTree(v).ToString());
                }
            }
            else if (action == "home-clear") { foreach (var h in UnityEngine.Object.FindObjectsOfType<UI_Home_ViewAPI>(true)) UnityEngine.Object.Destroy(h.gameObject); }
            else if (action == "grid")
            {
                var item = OnlineTeamSystem.Instance.ownBeacon;
                var samples = new JArray();
                foreach (var height in new[] { 0f, 1f, 5f, 20f })
                {
                    int id = IPlacementGridSystem.DetectGrid(item.transform.position + Vector3.up * height, out var hit);
                    if (id != 0) IPlacementGridSystem.SetCurrentGrid(id);
                    samples.Add(new JObject { ["height"] = height, ["id"] = id, ["hit"] = hit.ToString(),
                        ["canPlace"] = IPlacementGridSystem.currentGrid?.CanPlace(item.gridCollider, item.carryItem) });
                }
                File.WriteAllText(path + ".samples.json", samples.ToString());
            }
            else if (action == "hud-sync")
            {
                var p = UIMgr.Instance.GetPanelFromActive(29) ?? UIMgr.Instance.LoadPanelInfo(29);
                p.m_ResLoader ??= ResLoader.Create();
                var prefab = p.m_ResLoader.Load<GameObject>(UIDataTable.Get<ePanelID>(ePanelID.UI_Root_OnlineTeamBeacon).assetPath);
                File.WriteAllText(path + ".prefab.json", new JObject { ["prefab"] = prefab?.name }.ToString());
                if (prefab != null) p.OnPanelResLoadSuccess(prefab);
                p.AddMaster(-1, 0, Array.Empty<Il2CppSystem.Object>());
                p.OpenPanel();
                p.SetActive(true, true);
            }
            else if (action == "prepare")
            {
                IPlacementGridSystem.SetActiveGrids(true);
                var item = OnlineTeamSystem.Instance.ownBeacon;
                item?.UpdateTitle();
                OnlineTeamSystem.Instance.OnUpdate();
                var p = UIMgr.Instance.GetPanelFromActive(29) ?? UIMgr.Instance.LoadPanelInfo(29);
                p.AddMaster(0, 0, Array.Empty<Il2CppSystem.Object>());
                p.LoadPanelResAsync();
                p.OpenPanel();
            }
            else if (action == "hud")
            {
                _opened = new Action<AbstractPanel>(panel => File.WriteAllText(path + ".callback.json", PanelTree(panel).ToString()));
                UIMgr.Instance.OpenPanel<ePanelID>(ePanelID.UI_Root_OnlineTeamBeacon, _opened, Array.Empty<Il2CppSystem.Object>());
            }
            else if (action == "hud-load")
            {
                var ui = UIMgr.Instance;
                var panel = ui.GetPanelFromActive(29) ?? ui.LoadPanelInfo(29);
                panel.AddMaster(0, 0, Array.Empty<Il2CppSystem.Object>());
                panel.OpenPanel();
            }
            else if (action == "coop") NativeArcadeUI.Verify(action, path);
            else if (action == "beacon") { NativeArcadeBeacon.Verify("host", path); NativeArcadeBeacon.Verify("pick", path); }
            else if (action != "status") NativeArcadeBeacon.Verify(action, path);
        }
        catch (Exception e) { File.WriteAllText(path + ".action-error.txt", e.ToString()); }
        MelonCoroutines.Start(Later(path));
    }
    static System.Collections.IEnumerator Later(string path)
    {
        yield return new WaitForSecondsRealtime(3);
        Dump(path);
        ScreenCapture.CaptureScreenshot(Path.ChangeExtension(path, ".png"), 1);
    }
    static JObject PanelTree(AbstractPanel panel) => new() { ["name"] = panel.name, ["type"] = panel.GetIl2CppType().FullName,
        ["nodes"] = new JArray(panel.GetComponentsInChildren<Transform>(true).Select(t => new JObject { ["name"] = t.name, ["path"] = NodePath(t, panel.transform), ["active"] = t.gameObject.activeInHierarchy, ["button"] = t.GetComponent<UnityEngine.UI.Button>() != null })) };
    static string NodePath(Transform t, Transform root) => t.Pointer == root.Pointer || t.parent == null ? t.name : NodePath(t.parent, root) + "/" + t.name;
    public static void Dump(string path)
    {
        var report = new JObject();
        try
        {
            report["scene"] = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            report["player"] = TipMsgCore.i?.mainplayer?.transform.position.ToString();
            var native = OnlineTeamSystem.Instance;
            var item = native.ownBeacon;
            report["beacon"] = item == null ? null : new JObject { ["position"] = item.transform.position.ToString(), ["stat"] = item.stat.ToString(), ["title"] = item.tmpTitle?.text,
                ["titleActive"] = item.tmpTitle?.gameObject.activeInHierarchy, ["titleEnabled"] = item.tmpTitle?.enabled, ["titlePosition"] = item.tmpTitle?.transform.position.ToString(), ["carry"] = item.carryItem?._CarryState.ToString() };
            report["icon"] = item?.icon == null ? null : new JObject { ["active"] = item.icon.gameObject.activeInHierarchy, ["enabled"] = item.icon.enabled, ["bounds"] = item.icon.bounds.ToString(), ["material"] = item.iconMat?.name, ["texture"] = item.iconMat?.mainTexture?.name };
            var grids = new JArray(); report["grids"] = grids;
            var sys = Il2Cpp.Singleton<PlacementGridSystem>._Instance;
            if (sys?.grids != null) foreach (var pair in sys.grids)
            {
                var entry = pair.Value.entry;
                grids.Add(new JObject { ["id"] = pair.Key, ["name"] = entry?.name, ["active"] = entry?.gameObject.activeInHierarchy, ["position"] = entry?.transform.position.ToString(),
                    ["renderer"] = entry?.meshRenderer?.enabled, ["bounds"] = entry?.meshCollider?.bounds.ToString(), ["layer"] = entry?.gameObject.layer });
            }
            if (item != null)
            {
                report["detectedGrid"] = IPlacementGridSystem.DetectGrid(item.transform.position, out var hit);
                report["gridHit"] = hit.ToString();
                report["detectedGround"] = IPlacementGridSystem.DetectGround(item.transform.position, out var ground);
                report["groundHit"] = ground.ToString();
            }
            report["mainView"] = UIMainSystem.Instance.ViewAPI == null ? null : PanelTree(UIMainSystem.Instance.ViewAPI);
            report["homeViews"] = new JArray(UnityEngine.Object.FindObjectsOfType<UI_Home_ViewAPI>(true).Select(v => new JObject { ["name"] = v.name, ["scene"] = v.gameObject.scene.name, ["active"] = v.gameObject.activeInHierarchy, ["nodes"] = PanelTree(v) }));
            var panels = new JArray(); report["panels"] = panels;
            var ui = Il2Cpp.SingletonMonoActived<UIMgr>._Instance;
            if (ui?.m_ActivePanelInfoList != null) foreach (var p in ui.m_ActivePanelInfoList)
                if (p.uiID == 29) panels.Add(new JObject { ["id"] = p.uiID, ["panelID"] = p.panelID, ["ready"] = p.isReady, ["visible"] = p.customVisibleFlag, ["state"] = p.m_PanelState.ToString(), ["view"] = p.abstractPanel == null ? null : PanelTree(p.abstractPanel) });
        }
        catch (Exception e) { report["error"] = e.ToString(); }
        File.WriteAllText(path, report.ToString());
    }
}
