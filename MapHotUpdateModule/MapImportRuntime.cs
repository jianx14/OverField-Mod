using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Il2CppInutan;
using MelonLoader;
using UnityEngine;
using UnityEngine.SceneManagement;
using CharacterMotor = Il2CppKinematicCharacterController.KinematicCharacterMotor;

namespace MapHotUpdateModule;

internal sealed class MapImportRuntime : IDisposable
{
    private const string DefaultNpcParent = "-------------------------------------------NPC(Clone)";
    private readonly string _root = Path.Combine(Path.GetDirectoryName(Application.dataPath)!, "UserData", "MapHotUpdate");
    private int _migrated;
    private int _terrainMatches;
    private readonly List<(GameObject Object, bool Active)> _disabledTerrain = new();
    private readonly List<NpcRecord> _npcs = new();
    private readonly Dictionary<int, NpcSnapshot> _originalNpcs = new();
    private MapRenderMaterials _mapMaterials = new();
    private readonly MapShadowLighting _shadowLighting = new();
    private MapManifest? _manifest;
    private MapManifest? _pendingManifest;
    private Task<Exception?>? _packageCheck;
    private CancellationTokenSource? _hashCancellation;
    private string? _packagePath;
    private GameObject? _activeMap;
    private AssetBundle? _stagedBundle;
    private GameObject? _stagedPrefab;
    private AssetBundleCreateRequest? _bundleLoad;
    private AssetBundleRequest? _prefabLoad;
    private MapLayoutRuntime? _stagedLayout;
    private MapLayoutRuntime? _activeLayout;
    private bool _loading;
    private bool _autoAttempted;
    private bool _drainingBundle;
    private float _activationDeadline;
    private PlayerSpawnSnapshot? _positionBeforeFirstSpawn;
    private bool _restorePlayerRotation;
    private Scene _garden;
    private string _status = "waiting_for_garden";
    private string _lastError = "";

    public string Status => $"status={_status}, npcs={_npcs.Count}, migrated={_migrated}, terrain_matches={_terrainMatches}, active_map={(_activeMap != null ? _activeMap.name : "none")}, config={Path.Combine(_root, "manifest.json")}, error={_lastError}";

    public void Inspect()
    {
        var text = new StringBuilder().AppendLine(Status);
        text.AppendLine("active_scene=" + SceneManager.GetActiveScene().name + ", target_loaded=" + InTargetScene);
        text.AppendLine("render_pipeline=" + MapRenderMaterials.PipelineDescription);
        var renderers = _activeMap != null ? _activeMap.GetComponentsInChildren<Renderer>(true).ToArray() : Array.Empty<Renderer>();
        var enabled = renderers.Where(r => r.enabled && r.gameObject.activeInHierarchy).ToArray();
        var tips = mod.TipMsgCore.i;
        if (tips != null && tips.players.TryGetValue(tips.mainplayername ?? "", out var player) && player)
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
        RepairActiveMapRendering();
    }

    private void RepairActiveMapRendering(Camera? camera = null)
    {
        if (_activeMap == null) throw new InvalidOperationException("尚未加载城市模型，请先执行 ~map replace");
        if (_manifest!.UsesLayout)
        {
            _diagnosticFrames = 2;
            return;
        }
        camera ??= FindGameCamera();
        if (camera == null) throw new InvalidOperationException("没有找到渲染到屏幕的游戏相机");
        var sceneLayers = Resources.FindObjectsOfTypeAll<MeshRenderer>()
            .Where(r => r.gameObject.scene == _garden && !r.transform.IsChildOf(_activeMap.transform)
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
        _mapMaterials.Repair(_activeMap, _manifest!.CompatibilitySurfaces);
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
        var motor = mod.TipMsgCore.i?.mainplayer;
        if (motor == null) throw new InvalidOperationException("本地玩家未就绪");
        MoveToSpawn(motor, anchor!, _manifest.UsesLayout);
        _diagnosticFrames = 2;
        Entry.Report("已前往地图出生点 " + anchor!.position);
    }

    private static void MoveToSpawn(CharacterMotor motor, Transform spawn, bool applyRotation)
    {
        if (applyRotation) motor.SetPositionAndRotation(spawn.position + Vector3.up, spawn.rotation, true);
        else motor.SetPosition(spawn.position + Vector3.up);
    }

    public void Start()
    {
        Directory.CreateDirectory(_root);
    }

    private static Scene TargetScene
    {
        get
        {
            var scene = SceneManager.GetActiveScene();
            return scene.IsValid() && scene.isLoaded && scene.name == MapManifest.GardenScene ? scene : default;
        }
    }

    private static bool InTargetScene => TargetScene.IsValid();
    private int _diagnosticFrames;

    private static Camera? FindGameCamera()
    {
        var camera = Camera.main;
        return IsGameCamera(camera) ? camera : Camera.allCameras.FirstOrDefault(IsGameCamera);
    }

    private static bool IsGameCamera(Camera? camera) => camera != null && camera.isActiveAndEnabled &&
        camera.targetTexture == null && camera.cullingMask != 0 && camera.cameraType == CameraType.Game;

    private void TrackGarden(Scene scene)
    {
        if (_garden == scene) return;
        ReleaseGarden();
        _garden = scene;
        _autoAttempted = false;
        _lastError = "";
        _status = scene.IsValid() ? "waiting_for_garden_ready" : "waiting_for_garden";
    }

    private void EnsureTargetScene()
    {
        var scene = TargetScene;
        TrackGarden(scene);
        if (!scene.IsValid())
            throw new InvalidOperationException("请先进入花园 " + MapManifest.GardenScene + "；当前活动场景=" + SceneManager.GetActiveScene().name);
    }

    public void Update()
    {
        var scene = TargetScene;
        TrackGarden(scene);
        if (!scene.IsValid()) return;
        if (!_autoAttempted && !_drainingBundle && IHomeSystem.sys != null && FindGameCamera() != null)
        {
            _autoAttempted = true;
            try { PrepareLoad(); }
            catch (Exception ex) { FailLoad(ex); }
        }
        if (_diagnosticFrames > 0 && --_diagnosticFrames == 0)
        {
            try { Inspect(); }
            catch (Exception ex) { Entry.Report("可见性诊断失败: " + ex.Message); }
        }
        if (!_loading) return;
        try
        {
            if (_packageCheck != null)
            {
                if (!_packageCheck.IsCompleted) return;
                var error = _packageCheck.GetAwaiter().GetResult();
                _packageCheck = null;
                if (error != null) throw error;
                StartPackageLoad();
            }
            if (_bundleLoad != null && _bundleLoad.isDone)
            {
                _stagedBundle = _bundleLoad.assetBundle;
                _bundleLoad = null;
                if (_stagedBundle == null) throw new InvalidOperationException("AssetBundle 加载结果为空");
                _prefabLoad = _stagedBundle.LoadAssetAsync(_pendingManifest!.MapPrefab);
                if (_prefabLoad == null) throw new InvalidOperationException("地图 prefab 加载请求创建失败");
            }
            if (_prefabLoad != null && _prefabLoad.isDone)
            {
                var request = _prefabLoad;
                _prefabLoad = null;
                _stagedPrefab = request.asset?.TryCast<GameObject>();
                if (_stagedPrefab == null) throw new InvalidOperationException("地图 prefab 不存在: " + _pendingManifest?.MapPrefab);
                _activationDeadline = Time.realtimeSinceStartup + 30f;
            }
            if (_stagedLayout != null && !_stagedLayout.IsReady())
            {
                if (Time.realtimeSinceStartup >= _activationDeadline) throw new InvalidOperationException("原版 prefab 加载超时");
                return;
            }
            if (_stagedPrefab != null || _stagedLayout != null)
            {
                var camera = FindGameCamera();
                if (IHomeSystem.sys == null || camera == null ||
                    (_pendingManifest!.SpawnOnLoad && mod.TipMsgCore.i?.mainplayer == null))
                {
                    _status = "waiting_for_activation";
                    if (Time.realtimeSinceStartup >= _activationDeadline)
                        throw new InvalidOperationException("花园、游戏相机或本地玩家未就绪，请在花园内执行 ~map replace 重试");
                    return;
                }
                ActivateStagedMap(camera);
            }
        }
        catch (Exception ex)
        {
            FailLoad(ex);
        }
    }

    public void BeginLoad()
    {
        EnsureTargetScene();
        if (_loading || _drainingBundle) throw new InvalidOperationException("地图正在加载或清理，请稍后重试");
        _autoAttempted = true;
        try { PrepareLoad(); }
        catch (Exception ex)
        {
            RecordLoadFailure(ex);
            throw;
        }
    }

    private void PrepareLoad()
    {
        var manifest = MapManifest.Load(Path.Combine(_root, "manifest.json"));
        if (!manifest.UsesLayout && string.IsNullOrWhiteSpace(manifest.PackageFile)) throw new InvalidOperationException("地图清单未配置 package_file 或 layout_file");
        if (!manifest.UsesLayout && string.IsNullOrWhiteSpace(manifest.MapPrefab)) throw new InvalidOperationException("地图清单未配置 map_prefab");
        var file = manifest.UsesLayout ? manifest.LayoutFile : manifest.PackageFile;
        var packagePath = Path.IsPathRooted(file) ? file : Path.Combine(_root, file);
        if (!File.Exists(packagePath)) throw new FileNotFoundException("地图文件不存在: " + packagePath);
        _pendingManifest = manifest;
        _packagePath = packagePath;
        _loading = true;
        _lastError = "";
        _status = "verifying";
        if (string.IsNullOrWhiteSpace(manifest.PackageSha256)) StartPackageLoad();
        else
        {
            _hashCancellation = new CancellationTokenSource();
            var token = _hashCancellation.Token;
            _packageCheck = Task.Run(() => CheckPackage(packagePath, manifest.PackageSha256, token));
        }
        MelonLogger.Msg($"[MapHotUpdate] 开始后台准备花园地图 {manifest.MapId} v{manifest.Version}");
    }

    private void StartPackageLoad()
    {
        if (_pendingManifest!.UsesLayout)
        {
            _stagedLayout = new MapLayoutRuntime(MapLayout.Load(_packagePath!));
            _stagedLayout.StartPrefabLoads();
            _activationDeadline = Time.realtimeSinceStartup + 30f;
        }
        else
        {
            _bundleLoad = AssetBundle.LoadFromFileAsync(_packagePath!);
            if (_bundleLoad == null) throw new InvalidOperationException("地图包加载请求创建失败");
        }
        _status = "staging";
    }

    public void Rollback()
    {
        TrackGarden(TargetScene);
        if (!_garden.IsValid()) return;
        _autoAttempted = true;
        var position = _positionBeforeFirstSpawn;
        var restoreRotation = _restorePlayerRotation;
        ReleaseGarden();
        RestorePlayerPosition(position, restoreRotation);
        _lastError = "";
        _status = "rolled_back";
        Entry.Report("已回退并恢复原花园。本次停留已暂停自动加载，可执行 ~map replace 重新加载");
    }

    private static void RestorePlayerPosition(PlayerSpawnSnapshot? snapshot, bool restoreRotation)
    {
        if (snapshot is not { } state) return;
        try
        {
            var current = mod.TipMsgCore.i?.mainplayer;
            if (current != null && current == state.Motor)
            {
                if (restoreRotation) current.SetPositionAndRotation(state.Position, state.Rotation, true);
                else current.SetPosition(state.Position);
            }
        }
        catch (Exception ex) { MelonLogger.Warning("[MapHotUpdate] 恢复玩家位置失败: " + ex.Message); }
    }

    private void ActivateStagedMap(Camera camera)
    {
        if (_stagedPrefab == null && _stagedLayout == null) throw new InvalidOperationException("没有待激活地图");
        var manifest = _pendingManifest!;
        var previous = _activeMap;
        var previousLayout = _activeLayout;
        var previousManifest = _manifest;
        var previousNpcs = _npcs.ToArray();
        var previousMaterials = _mapMaterials;
        var previousMigrated = _migrated;
        var previousTerrainMatches = _terrainMatches;
        var previousTerrain = _disabledTerrain.ToArray();
        var previousHidden = _hiddenNonHumans.ToArray();
        bool visibilityChanged = false;
        var movedNpcs = new Dictionary<int, NpcSnapshot>();
        PlayerSpawnSnapshot? previousPlayerPosition = null;
        GameObject? instance = null;
        GameObject? stagingRoot = new GameObject("MapRuntime_Staging");
        stagingRoot.SetActive(false);
        try
        {
            SceneManager.MoveGameObjectToScene(stagingRoot, _garden);
            if (_stagedLayout != null)
            {
                instance = stagingRoot;
                stagingRoot = null;
                _stagedLayout.Populate(instance, _garden, previous);
            }
            else
            {
                instance = UnityEngine.Object.Instantiate(_stagedPrefab!, stagingRoot.transform, false);
                instance.SetActive(false);
                instance.transform.SetParent(null, true);
                SceneManager.MoveGameObjectToScene(instance, _garden);
            }
            instance.name = $"MapRuntime_{manifest.MapId}_{manifest.Version}";
            var spawn = manifest.SpawnOnLoad ? FindDeep(instance.transform, manifest.PlayerSpawn) : null;
            if (manifest.SpawnOnLoad && spawn == null)
                throw new InvalidOperationException("地图缺少玩家出生点: " + manifest.PlayerSpawn);
            _manifest = manifest;
            _mapMaterials = new MapRenderMaterials();
            _activeMap = instance;
            CaptureHumanNpcs(manifest.NpcParent);
            instance.SetActive(true);
            MigrateVisibleHumans(instance.transform, movedNpcs);
            // Resolve material compatibility before hiding the original world.
            if (!manifest.UsesLayout) RepairActiveMapRendering(camera);
            visibilityChanged = true;
            RestoreVisibility(_disabledTerrain);
            RestoreVisibility(_hiddenNonHumans);
            DisableConfiguredTerrain(manifest.BlockedTerrainNames, previousMap: previous);
            if (ShouldHideNonHumans(manifest)) HideNonHumanNpcs();
            if (spawn != null)
            {
                var motor = mod.TipMsgCore.i?.mainplayer;
                if (motor == null) throw new InvalidOperationException("本地玩家未就绪");
                previousPlayerPosition = new PlayerSpawnSnapshot(motor, motor.transform.position, motor.transform.rotation);
                MoveToSpawn(motor, spawn, manifest.UsesLayout);
            }
            var visible = instance.GetComponentsInChildren<Renderer>(false).Count(r => r.enabled);
            if (manifest.UsesLayout) _shadowLighting.Dispose();
            _activeLayout = _stagedLayout;
            _stagedLayout = null;
            CleanupStaging(keepAssets: true);
            foreach (var moved in movedNpcs) _originalNpcs.TryAdd(moved.Key, moved.Value);
            _status = "active";
            _diagnosticFrames = 2;
            DestroyMap(previous);
            previousLayout?.Dispose();
            previousMaterials.Dispose();
            _positionBeforeFirstSpawn ??= previousPlayerPosition;
            _restorePlayerRotation |= manifest.UsesLayout && previousPlayerPosition != null;
            var spawnMessage = spawn != null ? $"已前往出生点 {spawn.position}。" : "玩家位置未改变。";
            Entry.Report($"地图已加载：{instance.name}；启用渲染器={visible}，NPC迁移={_migrated}，旧地形匹配={_terrainMatches}。{spawnMessage}");
            if (_terrainMatches == 0 && (!manifest.UsesLayout || manifest.BlockedTerrainNames.Count > 0))
                Entry.Report("未匹配到旧地形！原场景仍显示，请执行 ~map inspect 检查真实地形名称。");
        }
        catch
        {
            foreach (var snapshot in movedNpcs.Values) snapshot.Restore();
            if (visibilityChanged)
            {
                RestoreVisibility(_disabledTerrain);
                RestoreVisibility(_hiddenNonHumans);
                ReapplyVisibility(_disabledTerrain, previousTerrain);
                ReapplyVisibility(_hiddenNonHumans, previousHidden);
            }
            RestorePlayerPosition(previousPlayerPosition, manifest.UsesLayout);
            _activeMap = previous;
            _manifest = previousManifest;
            _npcs.Clear();
            _npcs.AddRange(previousNpcs);
            _migrated = previousMigrated;
            _terrainMatches = previousTerrainMatches;
            if (!ReferenceEquals(_mapMaterials, previousMaterials))
            {
                _mapMaterials.Dispose();
                _mapMaterials = previousMaterials;
                _shadowLighting.Dispose();
                if (previous != null && previousManifest?.UsesLayout != true)
                {
                    try { RepairActiveMapRendering(); }
                    catch (Exception restoreError) { Entry.Report("恢复上张地图光照失败: " + restoreError.Message); }
                }
            }
            DestroyMap(instance);
            throw;
        }
        finally { if (stagingRoot != null) UnityEngine.Object.Destroy(stagingRoot); }
    }

    private void MigrateVisibleHumans(Transform mapRoot, Dictionary<int, NpcSnapshot> movedNpcs)
    {
        _migrated = 0;
        foreach (var npc in _npcs)
        {
            if (!npc.Root || !npc.Root.gameObject.activeInHierarchy) continue; // 隐藏 NPC 保留原状态，不分配目标点。
            var anchorName = FindAnchorName(npc);
            if (string.IsNullOrWhiteSpace(anchorName)) continue;
            var anchor = FindDeep(mapRoot, anchorName);
            if (anchor == null) throw new InvalidOperationException($"NPC {npc.Key} 的目标锚点不存在: {anchorName}");
            movedNpcs.TryAdd(npc.Root.GetInstanceID(), npc.Save());
            npc.Root.SetPositionAndRotation(anchor.position, anchor.rotation);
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
        var parent = Resources.FindObjectsOfTypeAll<GameObject>().FirstOrDefault(o => o.scene == _garden && o.name == parentName);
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

    private void DisableConfiguredTerrain(List<string>? names, GameObject? previousMap = null)
    {
        _terrainMatches = 0;
        if (names == null || names.Count == 0) return;
        var objects = Resources.FindObjectsOfTypeAll<GameObject>();
        var npcParent = objects.FirstOrDefault(o => o.scene == _garden && o.name == (_manifest?.NpcParent ?? DefaultNpcParent));
        var tips = mod.TipMsgCore.i;
        foreach (var go in objects)
        {
            if (go.scene != _garden || !names.Any(n => MatchesObject(go.transform, n))) continue;
            if ((previousMap != null && (go == previousMap || go.transform.IsChildOf(previousMap.transform))) ||
                (_activeMap != null && (go == _activeMap || _activeMap.transform.IsChildOf(go.transform) || go.transform.IsChildOf(_activeMap.transform))) ||
                (npcParent != null && (go == npcParent || npcParent.transform.IsChildOf(go.transform) || go.transform.IsChildOf(npcParent.transform))) ||
                tips?.players.Values.Any(p => p && (p == go.transform || p.IsChildOf(go.transform) || go.transform.IsChildOf(p))) == true)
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
        EnsureTargetScene();
        if (_loading) throw new InvalidOperationException("地图正在加载，请等待完成后再隐藏");
        var previousManifest = _manifest;
        _manifest = MapManifest.Load(Path.Combine(_root, "manifest.json"));
        try
        {
            DisableConfiguredTerrain(_manifest.BlockedTerrainNames);
            if (ShouldHideNonHumans(_manifest)) HideNonHumanNpcs();
        }
        finally { _manifest = previousManifest; }
        Entry.Report($"已隐藏旧场景：匹配={_terrainMatches}，非人物NPC隐藏={_hiddenNonHumans.Count}");
    }

    private readonly List<(GameObject Object, bool Active)> _hiddenNonHumans = new();

    private static bool ShouldHideNonHumans(MapManifest manifest) => manifest.HideNonHumanNpcs ?? !manifest.UsesLayout;

    private void HideNonHumanNpcs()
    {
        var parent = Resources.FindObjectsOfTypeAll<GameObject>().FirstOrDefault(o => o.scene == _garden && o.name == (_manifest?.NpcParent ?? DefaultNpcParent));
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
        if (nameOrPath.StartsWith("/", StringComparison.Ordinal))
            return target.parent == null && target.name == nameOrPath.Substring(1);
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

    private static void RestoreVisibility(List<(GameObject Object, bool Active)> states)
    {
        // Undo changes in reverse order.
        for (var i = states.Count - 1; i >= 0; i--)
        {
            var saved = states[i];
            if (saved.Object) saved.Object.SetActive(saved.Active);
        }
        states.Clear();
    }

    private static void ReapplyVisibility(List<(GameObject Object, bool Active)> states,
        (GameObject Object, bool Active)[] previous)
    {
        foreach (var saved in previous)
        {
            if (!saved.Object) continue;
            states.Add(saved);
            saved.Object.SetActive(false);
        }
    }

    private static Exception? CheckPackage(string path, string expected, CancellationToken cancellation)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[128 * 1024];
            int count;
            while (!cancellation.IsCancellationRequested && (count = stream.Read(buffer, 0, buffer.Length)) != 0)
                hash.AppendData(buffer, 0, count);
            cancellation.ThrowIfCancellationRequested();
            var actual = Convert.ToHexString(hash.GetHashAndReset());
            return actual.Equals(expected.Trim(), StringComparison.OrdinalIgnoreCase) ? null :
                new InvalidDataException($"地图包 SHA-256 校验失败，期望 {expected}，实际 {actual}");
        }
        catch (Exception ex) { return ex; }
    }

    private void RecordLoadFailure(Exception ex)
    {
        CleanupStaging();
        _lastError = ex.Message;
        _status = "failed";
        MelonLogger.Warning("[MapHotUpdate] 地图导入失败: " + ex);
    }

    private void FailLoad(Exception ex)
    {
        RecordLoadFailure(ex);
        Entry.Report("地图导入失败: " + ex.Message);
    }

    private void CleanupStaging(bool keepAssets = false)
    {
        _stagedLayout?.Dispose();
        _stagedLayout = null;
        var bundle = _stagedBundle;
        var bundleLoad = _bundleLoad;
        var prefabLoad = _prefabLoad;
        _stagedPrefab = null;
        _stagedBundle = null;
        _bundleLoad = null;
        _prefabLoad = null;
        _hashCancellation?.Cancel();
        _hashCancellation?.Dispose();
        _hashCancellation = null;
        _packageCheck = null;
        _pendingManifest = null;
        _packagePath = null;
        _loading = false;
        if (bundleLoad != null || prefabLoad != null)
        {
            // Unity does not expose cancellation for these requests. Drain on the main thread,
            // even after module unload, without letting an obsolete result activate a map.
            _drainingBundle = true;
            MelonCoroutines.Start(DrainBundle(bundle, bundleLoad, prefabLoad));
        }
        else if (bundle != null) bundle.Unload(!keepAssets);
    }

    private IEnumerator DrainBundle(AssetBundle? bundle, AssetBundleCreateRequest? bundleLoad, AssetBundleRequest? prefabLoad)
    {
        try
        {
            if (bundleLoad != null)
            {
                while (!bundleLoad.isDone) yield return null;
                bundle = bundleLoad.assetBundle;
            }
            if (prefabLoad != null)
                while (!prefabLoad.isDone) yield return null;
            if (bundle != null) bundle.Unload(true);
        }
        finally { _drainingBundle = false; }
    }

    private static Transform? FindDeep(Transform root, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var direct = root.Find(path); if (direct) return direct;
        foreach (var child in root.GetComponentsInChildren<Transform>(true)) if (child.name == path) return child;
        return null;
    }

    private static void DestroyMap(GameObject? map)
    {
        if (map == null) return;
        map.SetActive(false);
        UnityEngine.Object.Destroy(map);
    }

    private void ReleaseGarden()
    {
        CleanupStaging();
        _shadowLighting.Dispose();
        DestroyMap(_activeMap);
        _activeMap = null;
        _activeLayout?.Dispose();
        _activeLayout = null;
        _mapMaterials.Dispose();
        foreach (var snapshot in _originalNpcs.Values) snapshot.Restore();
        _originalNpcs.Clear();
        RestoreVisibility(_disabledTerrain);
        RestoreVisibility(_hiddenNonHumans);
        _npcs.Clear();
        _manifest = null;
        _positionBeforeFirstSpawn = null;
        _restorePlayerRotation = false;
        _diagnosticFrames = _migrated = _terrainMatches = 0;
    }

    public void Dispose() => ReleaseGarden();

    private readonly record struct PlayerSpawnSnapshot(CharacterMotor Motor, Vector3 Position, Quaternion Rotation);

    private sealed class NpcRecord
    {
        public readonly Transform Root; public readonly string Key; public readonly string Prefab;
        public NpcRecord(Transform root, string key, string prefab) { Root = root; Key = key; Prefab = prefab; }
        public NpcSnapshot Save() => new(Root, Root.position, Root.rotation);
    }
    private readonly struct NpcSnapshot
    {
        private readonly Transform _root; private readonly Vector3 _position; private readonly Quaternion _rotation;
        public NpcSnapshot(Transform root, Vector3 position, Quaternion rotation) { _root = root; _position = position; _rotation = rotation; }
        public void Restore() { if (_root) _root.SetPositionAndRotation(_position, _rotation); }
    }
}
