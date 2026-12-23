using System;
using System.Collections.Generic;
using Il2CppYooAsset;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace MapHotUpdateModule;

internal sealed class MapLayoutRuntime : IDisposable
{
    private readonly MapLayout _layout;
    private readonly Dictionary<(string? Package, string Key), AssetHandle> _handles = new();

    public MapLayoutRuntime(MapLayout layout) => _layout = layout;

    public void StartPrefabLoads()
    {
        foreach (var row in _layout.Objects)
        {
            var source = row.Source;
            if (source.IsScene || _handles.ContainsKey(source.PrefabLocation)) continue;
            var package = source.PackageName == null ? YooAssets._defaultPackage : YooAssets.TryGetPackage(source.PackageName);
            if (package == null || package.InitializeStatus != EOperationStatus.Succeed)
                throw new InvalidOperationException("原版资源包未就绪: " + source.Description);
            if (!package.CheckLocationValid(source.Key!) ||
                !string.Equals(package.GetAssetInfo(source.Key!).AssetPath, source.Key, StringComparison.Ordinal))
                throw new InvalidOperationException("原版资源包中不存在 prefab 地址: " + source.Description);
            if (package.IsNeedDownloadFromRemote(source.Key!))
                throw new InvalidOperationException("原版 prefab 或其依赖未下载到本机: " + source.Description);
            var handle = package.LoadAssetAsync<GameObject>(source.Key!, 0);
            if (handle == null) throw new InvalidOperationException("无法读取原版 prefab: " + source.Description);
            _handles.Add(source.PrefabLocation, handle);
        }
    }

    public bool IsReady()
    {
        var ready = true;
        foreach (var (location, handle) in _handles)
        {
            if (!handle.IsDone) { ready = false; continue; }
            if (handle.Status != EOperationStatus.Succeed || handle.AssetObject?.TryCast<GameObject>() == null)
                throw new InvalidOperationException($"原版资源不是可用的 GameObject prefab: {location.Key}。{handle.LastError}");
        }
        return ready;
    }

    // The caller owns this inactive root and destroys it on any failure.
    public void Populate(GameObject root, Scene scene, GameObject? previousMap)
    {
        var sceneRoots = scene.GetRootGameObjects();
        var sceneSources = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        foreach (var row in _layout.Objects)
        {
            var source = row.Source;
            GameObject original;
            if (source.IsScene)
            {
                var id = string.Join('\0', source.Path!);
                if (!sceneSources.TryGetValue(id, out var existing))
                {
                    existing = ResolveSource(sceneRoots, source, root, previousMap);
                    sceneSources.Add(id, existing);
                }
                original = existing;
            }
            else original = _handles[source.PrefabLocation].AssetObject.Cast<GameObject>();

            var instance = Object.Instantiate(original, root.transform, false);
            instance.name = row.InstanceName;
            instance.transform.SetLocalPositionAndRotation(ToVector(row.Position), ToRotation(row.Rotation));
            instance.transform.localScale = ToVector(row.Scale);
            instance.SetActive(true);
            PrepareScenery(instance, row);
        }

        var anchorNodes = new Dictionary<string, Transform>(StringComparer.Ordinal);
        foreach (var anchor in _layout.Anchors ?? Array.Empty<LayoutAnchor>())
        {
            var parent = root.transform;
            var path = "";
            foreach (var segment in anchor.Name.Split('/'))
            {
                path = path.Length == 0 ? segment : path + "/" + segment;
                if (!anchorNodes.TryGetValue(path, out var child))
                {
                    child = new GameObject(segment).transform;
                    child.SetParent(parent, false);
                    anchorNodes.Add(path, child);
                }
                parent = child;
            }
            parent.SetPositionAndRotation(ToVector(anchor.Position), ToRotation(anchor.Rotation));
        }
    }

    private static GameObject ResolveSource(IEnumerable<GameObject> roots, LayoutSource source,
        GameObject staging, GameObject? previousMap)
    {
        var path = source.Path!;
        Transform? match = null;
        foreach (var candidate in roots)
        {
            if (candidate == null || candidate == staging || candidate == previousMap || candidate.name != path[0]) continue;
            if (match != null) throw new InvalidOperationException("原版场景根对象重名: " + source.Description);
            match = candidate.transform;
        }
        for (var segment = 1; match != null && segment < path.Length; segment++)
        {
            Transform? child = null;
            for (var i = 0; i < match.childCount; i++)
            {
                var candidate = match.GetChild(i);
                if (candidate.name != path[segment]) continue;
                if (child != null) throw new InvalidOperationException("原版场景子对象重名: " + source.Description);
                child = candidate;
            }
            match = child;
        }
        return match != null ? match.gameObject : throw new InvalidOperationException("原版花园对象不存在: " + source.Description);
    }

    private static void PrepareScenery(GameObject instance, LayoutObject row)
    {
        // Instantiate below an inactive root so scripts cannot run before components are filtered.
        // Keep native geometry, LOD and static collisions, with no cameras, scripts, trigger volumes or rigid bodies.
        var components = instance.GetComponentsInChildren<Component>(true);
        for (var i = components.Length - 1; i >= 0; i--)
        {
            var component = components[i];
            if (component == null || component.TryCast<Transform>() != null || component.TryCast<MeshFilter>() != null ||
                component.TryCast<Renderer>() != null || component.TryCast<LODGroup>() != null) continue;
            var collider = component.TryCast<Collider>();
            if (collider != null && !collider.isTrigger) continue;
            Object.DestroyImmediate(component);
        }

        var hasGeometry = false;
        foreach (var renderer in instance.GetComponentsInChildren<Renderer>(true))
        {
            renderer.lightmapIndex = -1;
            renderer.realtimeLightmapIndex = -1;
            if (renderer.enabled && renderer.shadowCastingMode != ShadowCastingMode.ShadowsOnly &&
                IsActiveInPlacement(renderer.transform, instance.transform, highestLodOnly: false) &&
                (renderer.TryCast<SkinnedMeshRenderer>()?.sharedMesh != null || renderer.GetComponent<MeshFilter>()?.sharedMesh != null))
                hasGeometry = true;
        }
        if (!hasGeometry) throw new InvalidOperationException("原版对象缺少可见的网格: " + row.Source.Description);

        if (row.MeshColliders) AddMeshColliders(instance, row.Source.Description);
    }

    private static void AddMeshColliders(GameObject instance, string source)
    {
        foreach (var original in instance.GetComponentsInChildren<Collider>(true))
            if (original.enabled && IsActiveInPlacement(original.transform, instance.transform, highestLodOnly: false)) return;

        var generated = 0;
        foreach (var filter in instance.GetComponentsInChildren<MeshFilter>(true))
        {
            var renderer = filter.GetComponent<MeshRenderer>();
            if (filter.sharedMesh == null || renderer == null || !renderer.enabled || renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly ||
                !IsActiveInPlacement(filter.transform, instance.transform, highestLodOnly: true)) continue;
            var collider = filter.gameObject.AddComponent<MeshCollider>();
            collider.sharedMesh = filter.sharedMesh;
            generated++;
        }
        if (generated == 0) throw new InvalidOperationException("找不到可生成碰撞的地景网格: " + source);
    }

    private static bool IsActiveInPlacement(Transform node, Transform root, bool highestLodOnly)
    {
        for (var current = node; current != root; current = current.parent)
        {
            if (!current.gameObject.activeSelf) return false;
            var name = current.name;
            if (highestLodOnly && name.Length == 4 && name.StartsWith("LOD", StringComparison.OrdinalIgnoreCase) &&
                name[3] >= '1' && name[3] <= '9') return false;
        }
        return true;
    }

    private static Vector3 ToVector(LayoutVector value) => new(value.X, value.Y, value.Z);
    private static Quaternion ToRotation(LayoutRotation value) => new(value.X, value.Y, value.Z, value.W);

    public void Dispose()
    {
        foreach (var handle in _handles.Values)
        {
            try { handle.Release(); }
            catch (Exception ex) { MelonLogger.Warning("[MapHotUpdate] 释放原版 prefab 引用失败: " + ex.Message); }
        }
        _handles.Clear();
    }
}
