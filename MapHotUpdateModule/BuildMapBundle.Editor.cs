#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace MapHotUpdateModule.Editor
{

public static class BuildMapBundle
{
    private const string PrefabPath = "Assets/MapHotUpdate/CityMap.prefab";
    private const string BundleName = "test_map_c_city";
    private const string OutputDirectory = "MapHotUpdateBuild";

    [MenuItem("Tools/Map Hot Update/Build City Map Bundle")]
    public static void Build()
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        if (prefab == null)
            throw new FileNotFoundException("找不到地图 Prefab", PrefabPath);

        Directory.CreateDirectory(OutputDirectory);
        var build = new AssetBundleBuild
        {
            assetBundleName = BundleName,
            assetNames = new[] { PrefabPath }
        };
        var manifest = BuildPipeline.BuildAssetBundles(
            OutputDirectory,
            new[] { build },
            BuildAssetBundleOptions.ChunkBasedCompression,
            BuildTarget.StandaloneWindows64);
        if (manifest == null) throw new BuildFailedException("地图 AssetBundle 构建失败");

        Debug.Log($"MAP_BUNDLE={Path.GetFullPath(Path.Combine(OutputDirectory, BundleName))}");
        Debug.Log($"MAP_PREFAB_KEY={PrefabPath.ToLowerInvariant()}");
        Debug.Log("下一步：把 bundle 文件复制到 UserData/MapHotUpdate，并在 manifest.json 中填写 package_file 和 map_prefab。");
    }
}
}
#endif
