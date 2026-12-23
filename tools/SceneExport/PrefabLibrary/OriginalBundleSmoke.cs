using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

// Copy into Assets/Editor in a disposable project using the game's Unity version.
public static class OriginalBundleSmoke
{
    [Serializable]
    private sealed class Request
    {
        public string[] Files;
        public string AssetPath;
        public Vector3 ExpectedMeshSize;
        public Vector3 Position;
        public Quaternion Rotation;
        public Vector3 Scale;
    }

    public static void Run()
    {
        var args = Environment.GetCommandLineArgs();
        var requestIndex = Array.IndexOf(args, "-originalBundleRequest");
        if (requestIndex < 0 || requestIndex + 1 == args.Length)
            throw new ArgumentException("Missing -originalBundleRequest <file>.");

        var request = JsonUtility.FromJson<Request>(File.ReadAllText(args[requestIndex + 1]));
        if (request == null || request.Files == null || request.Files.Length == 0 || string.IsNullOrWhiteSpace(request.AssetPath))
            throw new InvalidDataException("The request must specify an asset path and at least one Bundle.");
        var bundles = new List<AssetBundle>();
        var staging = new GameObject("OriginalBundleSmoke");
        staging.SetActive(false);
        try
        {
            foreach (var file in request.Files)
            {
                var bundle = AssetBundle.LoadFromFile(file);
                if (bundle == null) throw new InvalidDataException("Unity could not open Bundle: " + file);
                bundles.Add(bundle);
            }

            var sourceBundle = bundles.SingleOrDefault(bundle => !bundle.isStreamedSceneAssetBundle &&
                bundle.GetAllAssetNames().Contains(request.AssetPath, StringComparer.OrdinalIgnoreCase));
            if (sourceBundle == null) throw new InvalidDataException("Bundle directory does not contain expected prefab: " + request.AssetPath);
            var source = sourceBundle.LoadAsset<GameObject>(request.AssetPath);
            if (source == null) throw new InvalidDataException("Unity could not load native prefab: " + request.AssetPath);

            var placement = Object.Instantiate(source, staging.transform, false);
            placement.transform.SetLocalPositionAndRotation(request.Position, request.Rotation);
            placement.transform.localScale = request.Scale;
            var expected = Matrix4x4.TRS(request.Position, request.Rotation, request.Scale);
            var actual = placement.transform.localToWorldMatrix;
            for (var i = 0; i < 16; i++)
                if (Mathf.Abs(expected[i] - actual[i]) > 1e-4f) throw new InvalidDataException("Native prefab world placement differs.");

            var mesh = placement.GetComponentsInChildren<MeshFilter>(true)
                .Select(filter => filter.sharedMesh)
                .SingleOrDefault(candidate => candidate != null &&
                    (candidate.bounds.size - request.ExpectedMeshSize).sqrMagnitude < 1e-8f);
            if (mesh == null) throw new InvalidDataException("The native prefab's mesh or dependency is missing.");
            Debug.Log($"ORIGINAL_BUNDLE_SMOKE_OK {request.AssetPath} mesh={mesh.name} size={mesh.bounds.size:F6} bundles={bundles.Count}");
        }
        finally
        {
            Object.DestroyImmediate(staging);
            for (var i = bundles.Count - 1; i >= 0; i--) bundles[i].Unload(true);
        }
    }
}
