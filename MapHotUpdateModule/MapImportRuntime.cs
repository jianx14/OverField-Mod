using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using MelonLoader;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MapHotUpdateModule;

internal sealed class MapImportRuntime : IDisposable
{
    private const string DefaultNpcParent = "-------------------------------------------NPC(Clone)";
    private readonly string _root = Path.Combine(Path.GetDirectoryName(Application.dataPath)!, "UserData", "MapHotUpdate");
    private int _migrated;
    private int _terrainMatches;
    private readonly List<(GameObject Object, bool Active)> _disabledTerrain = new();
    private readonly List<NpcRecord> _npcs = new();
    private readonly MapRenderMaterials _mapMaterials = new();
    private readonly MapShadowLighting _shadowLighting = new();
    private MapManifest? _manifest;
    private GameObject? _activeMap;
    private AssetBundle? _stagedBundle;
    private GameObject? _stagedPrefab;
    private AssetBundleCreateRequest? _bundleLoad;
    private AssetBundleRequest? _prefabLoad;
    private bool _loading;
    private string _status = "created";
    private string _lastError = "";

    public string Status => $"status={_status}, npcs={_npcs.Count}, migrated={_migrated}, terrain_matches={_terrainMatches}, active_map={_activeMap?.name ?? "none"}, config={Path.Combine(_root, "manifest.json")}, error={_lastError}";

    public void Inspect()
    {
        var text = new StringBuilder().AppendLine(Status);
        text.AppendLine("active_scene=" + SceneManager.GetActiveScene().name + ", target_loaded=" + InTargetScene);
        text.AppendLine("render_pipeline=" + MapRenderMaterials.PipelineDescription);
        var renderers = _activeMap != null ? _activeMap.GetComponentsInChildren<Renderer>(true).ToArray() : Array.Empty<Renderer>();
        var enabled = renderers.Where(r => r.enabled && r.gameObject.activeInHierarchy).ToArray();
        if (mod.TipMsgCore.i.players.TryGetValue(mod.TipMsgCore.i.mainplayername ?? "", out var player) && player)
        {
            text.AppendLine("player_position=" + player.position);
            if (enabled.Length > 0)
            {
                var bounds = enabled[0].bounds;
                foreach (var renderer in enabled.Skip(1)) bounds.Encapsulate(renderer.bounds);
                var distance = Vector3.Distance(player.position, bounds.ClosestPoint(player.position));
                Entry.Report($"城市范围={bounds}，玩家距城市边界={distance:F1}米；启用渲染器={enabled.Length}");
            }
        }
        if (_activeMap != null) text.AppendLine($"map_scene={_activeMap.scene.name}, map_position={_activeMap.transform.position}");
        foreach (var renderer in renderers)
        {
            var mesh = renderer.GetComponent<MeshFilter>()?.sharedMesh;
            text.AppendLine($"map_renderer={renderer.name}, enabled={renderer.enabled}, active={renderer.gameObject.activeInHierarchy}, layer={renderer.gameObject.layer}, bounds={renderer.bounds}, mesh={mesh?.name}, vertices={mesh?.vertexCount}, cast_shadows={renderer.shadowCastingMode}, receive_shadows={renderer.receiveShadows}");
            foreach (var material in renderer.sharedMaterials)
                text.AppendLine(material == null ? "material=MISSING" : $"material={material.name}, shader={material.shader?.name}, supported={material.shader?.isSupported}, queue={material.renderQueue}, pipeline_tag={material.GetTag("RenderPipeline", false)}, passes={string.Join("|", Enumerable.Range(0, material.passCount).Select(i => material.GetPassName(i)))}");
        }
        foreach (var camera in Camera.allCameras)
        {
            var planes = GeometryUtility.CalculateFrustumPlanes(camera);
            var inFrustum = enabled.Count(r => GeometryUtility.TestPlanesAABB(planes, r.bounds));
            var layerVisible = enabled.Count(r => (camera.cullingMask & (1 << r.gameObject.layer)) != 0);
            var candidates = enabled.Count(r => (camera.cullingMask & (1 << r.gameObject.layer)) != 0 && GeometryUtility.TestPlanesAABB(planes, r.bounds));
            text.AppendLine($"camera={camera.name}, scene={camera.gameObject.scene.name}, tag={camera.tag}, position={camera.transform.position}, forward={camera.transform.forward}, mask={camera.cullingMask}, near={camera.nearClipPlane}, far={camera.farClipPlane}, targetTexture={camera.targetTexture?.name}, frustum_matches={inFrustum}, layer_matches={layerVisible}, visible_candidates={candidates}");
            Entry.Report($"相机 {camera.name}：视野内模型={inFrustum}/{enabled.Length}，可渲染层模型={layerVisible}/{enabled.Length}，两者匹配={candidates}");
        }
        if (Camera.allCameras.Length == 0) Entry.Report("未发现活动相机");
        foreach (var light in Resources.FindObjectsOfTypeAll<Light>())
            if (light.gameObject.scene.IsValid()) text.AppendLine($"light={light.name}, enabled={light.enabled}, active={light.gameObject.activeInHierarchy}, intensity={light.intensity}, mask={light.cullingMask}, type={light.type}, shadows={light.shadows}, strength={light.shadowStrength}, is_sun={RenderSettings.sun == light}");
        foreach (var go in Resources.FindObjectsOfTypeAll<GameObject>())
        {
            if (!go.scene.IsValid()) continue;
            var t = go.transform;
            // Include scene roots and their immediate children to identify actual terrain parents.
            if (t.parent && t.parent.parent) continue;
            var path = t.parent ? t.parent.name + "/" + go.name : go.name;
            text.AppendLine($"scene={go.scene.name}, object={path}, position={t.position}, active={go.activeInHierarchy}");
        }
        foreach (var npc in _npcs)
            if (npc.Root) text.AppendLine($"npc={npc.Key}, visible={npc.Root.gameObject.activeInHierarchy}, mapped_anchor={FindAnchorName(npc) ?? "MISSING"}");
        var reportPath = Path.Combine(_root, "diagnostics.txt");
        File.WriteAllText(reportPath, text.ToString());
        Entry.Report("场景诊断已写入 " + reportPath);
    }

    public void RepairRendering()
    {
        EnsureTargetScene();
        if (_activeMap == null) throw new InvalidOperationException("尚未加载城市模型，请先执行 ~map replace");
        var camera = Camera.main;
        if (camera == null || !camera.isActiveAndEnabled || camera.targetTexture != null)
            camera = Camera.allCameras.FirstOrDefault(c => c.isActiveAndEnabled && c.targetTexture == null && c.cullingMask != 0 && c.cameraType == CameraType.Game);
        if (camera == null) throw new InvalidOperationException("没有找到渲染到屏幕的游戏相机");
        var sceneLayers = Resources.FindObjectsOfTypeAll<MeshRenderer>()
            .Where(r => r.gameObject.scene == TargetScene && !r.transform.IsChildOf(_activeMap.transform)
                && (camera.cullingMask & (1 << r.gameObject.layer)) != 0
                && r.gameObject.layer != LayerMask.NameToLayer("UI") && r.GetComponent<MeshFilter>()?.sharedMesh != null)
            .GroupBy(r => r.gameObject.layer).OrderByDescending(g => g.Count()).ToArray();
        var layer = sceneLayers.Length > 0 ? sceneLayers[0].Key : Enumerable.Range(0, 32)
            .Where(l => (camera.cullingMask & (1 << l)) != 0 && l != LayerMask.NameToLayer("UI") && l != LayerMask.NameToLayer("Ignore Raycast"))
            .DefaultIfEmpty(-1).First();
        if (layer < 0) throw new InvalidOperationException("游戏相机未启用可用的几何层，相机=" + camera.name);
        var count = 0;
        foreach (var renderer in _activeMap.GetComponentsInChildren<Renderer>(true))
        {
            for (Transform? t = renderer.transform; t != null && (t == _activeMap.transform || t.IsChildOf(_activeMap.transform)); t = t.parent)
                t.gameObject.SetActive(true);
            renderer.gameObject.layer = layer;
            renderer.enabled = true;
            renderer.forceRenderingOff = false;
            if (renderer.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly)
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            count++;
        }
        _mapMaterials.Repair(_activeMap);
        _shadowLighting.Configure(_activeMap, camera);
        _diagnosticFrames = 2;
        Entry.Report($"城市渲染层已修正：相机={camera.name}，mask={camera.cullingMask}，layer={layer}({LayerMask.LayerToName(layer)})，渲染器={count}。若仍不可见，请查看自动诊断的视锥和材质信息。");
    }

    public void GoToMap()
    {
        EnsureTargetScene();
        if (_activeMap == null) throw new InvalidOperationException("尚未加载地图，请先执行 ~map replace");
        var anchor = FindDeep(_activeMap.transform, _manifest!.PlayerSpawn);
        if (!anchor) throw new InvalidOperationException("地图缺少玩家出生点: " + _manifest.PlayerSpawn);
        var motor = mod.TipMsgCore.i.mainplayer;
        if (!motor) throw new InvalidOperationException("本地玩家未就绪");
        motor.SetPosition(anchor!.position + Vector3.up);
        _diagnosticFrames = 2;
        Entry.Report("已前往地图出生点 " + anchor.position);
    }

    public void Start()
    {
        Directory.CreateDirectory(_root);
        _manifest = TryLoadManifest();
        _status = "ready";
        Entry.Report("模块已就绪；仅允许在 " + (_manifest?.TargetScene ?? "Home_Day_001_Modify") + " 执行替换/隐藏。");
    }

    private Scene TargetScene => SceneManager.GetSceneByName(_manifest?.TargetScene ?? "Home_Day_001_Modify");
    private bool InTargetScene => TargetScene.IsValid() && TargetScene.isLoaded;
    private int _diagnosticFrames;

    private void EnsureTargetScene()
    {
        if (!InTargetScene) throw new InvalidOperationException("目标场景尚未加载: " + (_manifest?.TargetScene ?? "Home_Day_001_Modify") + "；当前活动场景=" + SceneManager.GetActiveScene().name);
    }

    public void Update()
    {
        if (!InTargetScene)
        {
            if (_loading) FailLoad(new InvalidOperationException("已离开目标场景，取消加载"));
            if (_activeMap != null) { UnityEngine.Object.Destroy(_activeMap); _activeMap = null; _shadowLighting.Dispose(); _mapMaterials.Dispose(); _status = "left_target_scene"; }
            if (_disabledTerrain.Count > 0 || _hiddenNonHumans.Count > 0) RestoreTerrain();
            return;
        }
        if (_diagnosticFrames > 0 && --_diagnosticFrames == 0)
        {
            try { Inspect(); }
            catch (Exception ex) { Entry.Report("可见性诊断失败: " + ex.Message); }
        }
        if (!_loading) return;
        try
        {
            if (_bundleLoad != null && _bundleLoad.isDone)
            {
                _stagedBundle = _bundleLoad.assetBundle;
                _bundleLoad = null;
                if (_stagedBundle == null) throw new InvalidOperationException("AssetBundle 加载结果为空");
                if (_manifest == null || string.IsNullOrWhiteSpace(_manifest.MapPrefab))
                    throw new InvalidOperationException("地图清单未配置 map_prefab");
                _prefabLoad = _stagedBundle.LoadAssetAsync(_manifest.MapPrefab);
            }
            if (_prefabLoad != null && _prefabLoad.isDone)
            {
                var request = _prefabLoad;
                _prefabLoad = null;
                _stagedPrefab = request.asset?.TryCast<GameObject>();
                if (_stagedPrefab == null) throw new InvalidOperationException("地图 prefab 不存在: " + _manifest?.MapPrefab);
                ActivateStagedMap();
            }
        }
        catch (Exception ex)
        {
            FailLoad(ex);
        }
    }

    public void BeginLoad()
    {
        if (_loading) throw new InvalidOperationException("地图正在加载");
        _manifest = TryLoadManifest() ?? throw new InvalidOperationException("缺少 UserData/MapHotUpdate/manifest.json");
        EnsureTargetScene();
        if (string.IsNullOrWhiteSpace(_manifest.PackageFile)) throw new InvalidOperationException("地图清单未配置 package_file");
        var packagePath = Path.IsPathRooted(_manifest.PackageFile) ? _manifest.PackageFile : Path.Combine(_root, _manifest.PackageFile);
        if (!File.Exists(packagePath)) throw new FileNotFoundException("地图包不存在", packagePath);
        if (!string.IsNullOrWhiteSpace(_manifest.PackageSha256)) VerifySha256(packagePath, _manifest.PackageSha256);
        CaptureHumanNpcs(_manifest.NpcParent);
        _loading = true;
        _status = "staging";
        _lastError = "";
        try
        {
            _bundleLoad = AssetBundle.LoadFromFileAsync(packagePath);
            if (_bundleLoad == null) throw new InvalidOperationException("地图包加载请求创建失败");
        }
        catch (Exception ex)
        {
            FailLoad(ex);
            throw;
        }
        MelonLogger.Msg($"[MapHotUpdate] 开始后台准备地图 {_manifest.MapId} v{_manifest.Version}");
    }

    public void Rollback()
    {
        if (_loading) { CleanupStaging(); _status = "rollback_loading"; return; }
        if (_activeMap != null) { UnityEngine.Object.Destroy(_activeMap); _activeMap = null; _shadowLighting.Dispose(); _mapMaterials.Dispose(); }
        RestoreTerrain();
        _status = "rolled_back";
        MelonLogger.Msg("[MapHotUpdate] 已回退并卸载当前地图");
    }

    private void ActivateStagedMap()
    {
        if (_stagedPrefab == null) throw new InvalidOperationException("没有待激活地图");
        var instance = UnityEngine.Object.Instantiate(_stagedPrefab);
        instance.name = $"MapRuntime_{_manifest!.MapId}_{_manifest.Version}";
        instance.SetActive(false);
        SceneManager.MoveGameObjectToScene(instance, TargetScene);
        var previous = _activeMap;
        var snapshots = _npcs.Select(n => n.Save()).ToList();
        try
        {
            instance.SetActive(true);
            MigrateVisibleHumans(instance.transform);
            _activeMap = instance;
            // Resolve camera and material compatibility before hiding the original world.
            RepairRendering();
            DisableConfiguredTerrain(_manifest.BlockedTerrainNames);
            HideNonHumanNpcs();
            var visible = instance.GetComponentsInChildren<Renderer>(false).Count(r => r.enabled);
            CleanupStaging();
            _status = "active";
            _diagnosticFrames = 2;
            if (previous != null) UnityEngine.Object.Destroy(previous);
            Entry.Report($"地图已加载：{instance.name}；启用渲染器={visible}，NPC迁移={_migrated}，旧地形匹配={_terrainMatches}。玩家位置未改变。");
            if (_terrainMatches == 0) Entry.Report("未匹配到旧地形！原场景仍显示，请执行 ~map inspect 检查真实地形名称。");
        }
        catch
        {
            foreach (var snapshot in snapshots) snapshot.Restore();
            _activeMap = previous;
            _shadowLighting.Dispose();
            if (previous != null)
            {
                try { RepairRendering(); }
                catch (Exception restoreError) { Entry.Report("恢复上张地图光照失败: " + restoreError.Message); }
            }
            UnityEngine.Object.Destroy(instance);
            throw;
        }
    }

    private void MigrateVisibleHumans(Transform mapRoot)
    {
        _migrated = 0;
        foreach (var npc in _npcs)
        {
            if (!npc.Root || !npc.Root.gameObject.activeInHierarchy) continue; // 隐藏 NPC 保留原状态，不分配目标点。
            var anchorName = FindAnchorName(npc);
            if (string.IsNullOrWhiteSpace(anchorName)) continue;
            var anchor = FindDeep(mapRoot, anchorName);
            if (anchor == null) throw new InvalidOperationException($"NPC {npc.Key} 的目标锚点不存在: {anchorName}");
            var target = anchor;
            npc.Root.SetPositionAndRotation(target.position, target.rotation);
            _migrated++;
        }
    }

    private string? FindAnchorName(NpcRecord npc)
    {
        if (_manifest == null) return null;
        return NpcIdentity.FindAnchor(npc.Key, npc.Prefab, _manifest.AnchorByNpcId, _manifest.AnchorByPrefab);
    }

    private void CaptureHumanNpcs(string parentName)
    {
        _npcs.Clear();
        var parent = Resources.FindObjectsOfTypeAll<GameObject>().FirstOrDefault(o => o.scene.IsValid() && o.scene.name == (_manifest?.TargetScene ?? "Home_Day_001_Modify") && o.name == parentName);
        if (parent == null) { _status = "npc_parent_waiting"; MelonLogger.Warning("[MapHotUpdate] 未找到 NPC 父对象: " + parentName); return; }
        // IL2CPP 的 Transform 枚举器返回 Il2CppSystem.Object；直接使用
        // `foreach (Transform child in parent.transform)` 会在部分版本中触发
        // InvalidCastException。通过 childCount/GetChild 访问原生 Transform。
        for (int i = 0; i < parent.transform.childCount; i++)
        {
            Transform child;
            try { child = parent.transform.GetChild(i); }
            catch (Exception ex)
            {
                MelonLogger.Warning($"[MapHotUpdate] 读取 NPC 子对象 {i} 失败: {ex.Message}");
                continue;
            }
            if (!child) continue;
            var go = child.gameObject;
            if (!go || !IsHumanNpc(go)) continue;
            var prefab = NormalizePrefab(go.name);
            _npcs.Add(new NpcRecord(child, StableKey(go, prefab), prefab));
        }
        MelonLogger.Msg($"[MapHotUpdate] 从 {parentName} 登记人形 NPC：{_npcs.Count}，已排除物品/道具");
    }

    private bool IsHumanNpc(GameObject go)
    {
        var prefab = NormalizePrefab(go.name);
        if (_manifest?.HumanNpcPrefabs.Contains(prefab, StringComparer.Ordinal) == true) return true;
        return go.GetComponentsInChildren<Animator>(true).Any(a => a.isHuman);
    }

    private static string StableKey(GameObject go, string prefab)
    {
        // Prefer an explicit numeric suffix or an NPC_ prefab name; runtime components can still be mapped by prefab.
        var clean = go.name.Replace("(Clone)", "", StringComparison.Ordinal).Trim();
        return clean.Length == 0 ? prefab : clean;
    }

    private string NormalizePrefab(string name) => NpcIdentity.Normalize(name,
        (_manifest?.HumanNpcPrefabs ?? new List<string>()).Concat(_manifest?.AnchorByPrefab.Keys.AsEnumerable() ?? Enumerable.Empty<string>()));

    private void DisableConfiguredTerrain(List<string>? names)
    {
        _terrainMatches = 0;
        if (names == null || names.Count == 0) return;
        var objects = Resources.FindObjectsOfTypeAll<GameObject>();
        var npcParent = objects.FirstOrDefault(o => o.scene.IsValid() && o.scene.name == (_manifest?.TargetScene ?? "Home_Day_001_Modify") && o.name == (_manifest?.NpcParent ?? DefaultNpcParent));
        foreach (var go in objects)
        {
            if (!go.scene.IsValid() || go.scene.name != (_manifest?.TargetScene ?? "Home_Day_001_Modify") || !names.Any(n => MatchesObject(go.transform, n))) continue;
            if ((_activeMap != null && (go == _activeMap || _activeMap.transform.IsChildOf(go.transform) || go.transform.IsChildOf(_activeMap.transform))) ||
                (npcParent != null && (go == npcParent || npcParent.transform.IsChildOf(go.transform) || go.transform.IsChildOf(npcParent.transform))) ||
                mod.TipMsgCore.i.players.Values.Any(p => p && (p == go.transform || p.IsChildOf(go.transform) || go.transform.IsChildOf(p))))
            {
                MelonLogger.Warning("[MapHotUpdate] 拒绝禁用含NPC/玩家/新地图的节点: " + go.name);
                continue;
            }
            _terrainMatches++;
            if (!_disabledTerrain.Any(s => s.Object == go)) _disabledTerrain.Add((go, go.activeSelf));
            go.SetActive(false);
            MelonLogger.Msg("[MapHotUpdate] 禁用旧地形对象: " + go.name);
        }
    }

    public void HideConfigured()
    {
        if (_loading) throw new InvalidOperationException("地图正在加载，请等待完成后再隐藏");
        _manifest = MapManifest.Load(Path.Combine(_root, "manifest.json"));
        EnsureTargetScene();
        DisableConfiguredTerrain(_manifest.BlockedTerrainNames);
        HideNonHumanNpcs();
        Entry.Report($"已隐藏旧场景：匹配={_terrainMatches}，非人物NPC隐藏={_hiddenNonHumans.Count}");
    }

    private readonly List<(GameObject Object, bool Active)> _hiddenNonHumans = new();

    private void HideNonHumanNpcs()
    {
        var parent = Resources.FindObjectsOfTypeAll<GameObject>().FirstOrDefault(o => o.scene.IsValid() && o.scene.name == (_manifest?.TargetScene ?? "Home_Day_001_Modify") && o.name == (_manifest?.NpcParent ?? DefaultNpcParent));
        if (parent == null) return;
        for (var i = 0; i < parent.transform.childCount; i++)
        {
            var child = parent.transform.GetChild(i).gameObject;
            if (IsHumanNpc(child)) continue;
            if (!_hiddenNonHumans.Any(s => s.Object == child)) _hiddenNonHumans.Add((child, child.activeSelf));
            child.SetActive(false);
            MelonLogger.Msg("[MapHotUpdate] 隐藏非人物NPC: " + child.name);
        }
    }

    private static bool MatchesObject(Transform target, string nameOrPath)
    {
        if (string.IsNullOrWhiteSpace(nameOrPath)) return false;
        if (!nameOrPath.Contains('/')) return target.name == nameOrPath;
        var parts = nameOrPath.Split('/');
        Transform? current = target;
        for (var i = parts.Length - 1; i >= 0; i--)
        {
            if (current == null || current.name != parts[i]) return false;
            current = current.parent;
        }
        return true;
    }

    private void RestoreTerrain()
    {
        foreach (var saved in _disabledTerrain) if (saved.Object) saved.Object.SetActive(saved.Active);
        _disabledTerrain.Clear();
        foreach (var saved in _hiddenNonHumans) if (saved.Object) saved.Object.SetActive(saved.Active);
        _hiddenNonHumans.Clear();
    }

    private MapManifest? TryLoadManifest()
    {
        var path = Path.Combine(_root, "manifest.json");
        try { return File.Exists(path) ? MapManifest.Load(path) : null; }
        catch (Exception ex) { _lastError = ex.Message; MelonLogger.Warning("[MapHotUpdate] 清单读取失败: " + ex.Message); return null; }
    }

    private static void VerifySha256(string path, string expected)
    {
        using var stream = File.OpenRead(path);
        var actual = Convert.ToHexString(SHA256.Create().ComputeHash(stream));
        if (!actual.Equals(expected.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"地图包 SHA-256 校验失败，期望 {expected}，实际 {actual}");
    }

    private void FailLoad(Exception ex)
    {
        _lastError = ex.Message; _status = "failed"; MelonLogger.Error("[MapHotUpdate] 地图导入失败: " + ex);
        Entry.Report("地图导入失败: " + ex.Message);
        CleanupStaging();
    }

    private void CleanupStaging(bool clearLoading = true)
    {
        if (_stagedPrefab) _stagedPrefab = null;
        if (_stagedBundle != null) { _stagedBundle.Unload(false); _stagedBundle = null; }
        _bundleLoad = null; _prefabLoad = null;
        if (clearLoading) _loading = false;
    }

    private static Transform? FindDeep(Transform root, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var direct = root.Find(path); if (direct) return direct;
        foreach (var child in root.GetComponentsInChildren<Transform>(true)) if (child.name == path) return child;
        return null;
    }

    public void Dispose()
    {
        CleanupStaging();
        _shadowLighting.Dispose(); _mapMaterials.Dispose();
        if (_activeMap != null) { UnityEngine.Object.Destroy(_activeMap); _activeMap = null; _shadowLighting.Dispose(); _mapMaterials.Dispose(); }
        RestoreTerrain();
        _npcs.Clear();
    }

    private sealed class NpcRecord
    {
        public readonly Transform Root; public readonly string Key; public readonly string Prefab;
        public NpcRecord(Transform root, string key, string prefab) { Root = root; Key = key; Prefab = prefab; }
        public NpcSnapshot Save() => new(Root, Root.position, Root.rotation, Root.gameObject.activeSelf);
    }
    private readonly struct NpcSnapshot
    {
        private readonly Transform _root; private readonly Vector3 _position; private readonly Quaternion _rotation; private readonly bool _active;
        public NpcSnapshot(Transform root, Vector3 position, Quaternion rotation, bool active) { _root = root; _position = position; _rotation = rotation; _active = active; }
        public void Restore() { if (!_root) return; _root.SetPositionAndRotation(_position, _rotation); _root.gameObject.SetActive(_active); }
    }
}
