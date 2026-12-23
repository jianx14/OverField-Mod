using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class TerraceHarborDelivery
{
    const string ScenePath = "Assets/TerraceHarbor/TerraceHarbor.unity";
    const string UptownScenePath = "Assets/TerraceHarbor/TerraceHarborUptown.unity";
    const string DetailScenePath = "Assets/TerraceHarbor/TerraceHarborDetail.unity";
    const string StreetsScenePath = "Assets/TerraceHarbor/TerraceHarborStreets.unity";
    static string PackagePath => Environment.GetEnvironmentVariable("TERRACE_HARBOR_PACKAGE");

    public static void Export() => Run(true, false);
    public static void VerifyImported() => Run(false, false);
    public static void ExportUptown() => Run(true, true);
    public static void VerifyImportedUptown() => Run(false, true);
    public static void ExportDetail() => Run(true, true, true);
    public static void VerifyImportedDetail() => Run(false, true, true);
    public static void ExportStreets() => Run(true, true, true, true);
    public static void VerifyImportedStreets() => Run(false, true, true, true);

    public static void VerifyStreetsRoutesInOpenScene()
    {
        Physics.SyncTransforms();
        CheckRoutes(true);
        CheckUptownRoutes();
        CheckDetailRoutes();
        CheckStreetsRoutes();
    }

    static void Run(bool export, bool uptown, bool detail = false, bool streets = false)
    {
        try
        {
            string scenePath = streets ? StreetsScenePath : detail ? DetailScenePath : uptown ? UptownScenePath : ScenePath;
            var scene = EditorSceneManager.OpenScene(scenePath);
            var objects = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Transform>(true)).ToArray();
            var renderers = objects.Select(t => t.GetComponent<Renderer>()).Where(r => r).ToArray();
            var meshFilters = objects.Select(t => t.GetComponent<MeshFilter>()).Where(filter => filter).ToArray();
            var materials = renderers.SelectMany(r => r.sharedMaterials).ToArray();
            int missingMeshes = meshFilters.Count(filter => !filter.sharedMesh);
            int missingSlots = materials.Count(material => !material);
            int missingScripts = objects.Sum(t => GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject));
            var badShaders = materials.Where(m => m && (!m.shader || !m.shader.isSupported || m.shader.name == "Hidden/InternalErrorShader"))
                .Select(m => m.name).Distinct().ToArray();
            var districtBuildings = GameObject.Find("New buildings · individually authored");
            var shops = GameObject.Find("Original BLOOM and adjoining shop row");
            var garden = GameObject.Find("Original garden plaza");
            var deps = AssetDatabase.GetDependencies(scenePath, true).Where(path => path.StartsWith("Assets/", StringComparison.Ordinal)).Distinct().ToArray();
            var missingDeps = deps.Where(path => !AssetDatabase.LoadMainAssetAtPath(path)).ToArray();
            Debug.Log($"TERRACE_AUDIT objects={objects.Length} renderers={renderers.Length} meshes={meshFilters.Length} colliders={objects.Count(t => t.GetComponent<Collider>())} uniqueMaterials={materials.Distinct().Count()} dependencies={deps.Length}");
            Debug.Log($"TERRACE_ASSETS missingMeshes={missingMeshes} missingMaterials={missingSlots} missingScripts={missingScripts} badShaders={string.Join(",",badShaders)} missingDependencies={string.Join(",",missingDeps)}");
            if (missingMeshes != 0 || missingSlots != 0 || missingScripts != 0 || badShaders.Length != 0 || missingDeps.Length != 0)
                throw new InvalidOperationException("Scene has missing or unsupported resources");
            if (!districtBuildings || districtBuildings.transform.childCount != 6 || !shops || !garden || !Camera.main)
                throw new InvalidOperationException("Scene structure is incomplete");
            Physics.SyncTransforms();
            CheckRoutes(streets);
            if (uptown) CheckUptownRoutes();
            if (detail) CheckDetailRoutes();
            if (streets) CheckStreetsRoutes();
            if (export)
            {
                if (string.IsNullOrWhiteSpace(PackagePath)) throw new InvalidOperationException("Set TERRACE_HARBOR_PACKAGE to the destination");
                AssetDatabase.ExportPackage(deps, PackagePath, ExportPackageOptions.Default);
                if (!File.Exists(PackagePath) || new FileInfo(PackagePath).Length == 0) throw new IOException("Package was not created");
                Debug.Log($"TERRACE_EXPORT_OK {new FileInfo(PackagePath).Length} bytes");
            }
            else Debug.Log("TERRACE_IMPORT_OK");
            EditorApplication.Exit(0);
        }
        catch (Exception error)
        {
            Debug.LogException(error);
            EditorApplication.Exit(2);
        }
    }

    static RaycastHit Down(float x, float z, float start = 20)
    {
        if (Physics.Raycast(new Vector3(x,start,z), Vector3.down, out var hit, 24)) return hit;
        throw new InvalidOperationException($"No surface at x={x:F3}, z={z:F3}");
    }

    static void CheckStreetsRoutes()
    {
        float largestStep = 0;
        int samples = 0;
        foreach (float z in new[]{-123.42f,-122f,-120.58f})
        {
            var previous = Down(-77.92f,z);
            for (int i=1;i<=424;i++)
            {
                float x = -77.92f+i*.05f;
                var hit = Down(x,z);
                bool existingVergeOverlap = hit.collider.name == "Park entrance and verge" && x < -74.69f;
                if (!existingVergeOverlap && hit.collider.name != "Garden entrance apron" && hit.collider.name != "Park curb transition" &&
                    hit.collider.name != "Reinstated asphalt at Sakura crossing" && hit.collider.name != "Plaza curb ramp" &&
                    hit.collider.name != "Home_BackGround_Floor")
                    throw new InvalidOperationException($"Sakura crossing intercepted by {hit.collider.name} at {hit.point.ToString("F3")}");
                largestStep = Mathf.Max(largestStep,Mathf.Abs(hit.point.y-previous.point.y));
                previous = hit;
                samples++;
            }
        }
        float largestLaneSeam = 0;
        foreach (float x in new[]{-73.15f,-71.5f,-68.5f,-64.5f,-62.55f})
        foreach (float z in new[]{-123.65f,-120.35f})
        {
            var first = Down(x,z-.012f);
            var second = Down(x,z+.012f);
            if (first.collider == second.collider) throw new InvalidOperationException($"Missing Sakura road seam at ({x}, {z})");
            largestLaneSeam = Mathf.Max(largestLaneSeam,Mathf.Abs(first.point.y-second.point.y));
        }
        if (largestStep > .023f || largestLaneSeam > .012f)
            throw new InvalidOperationException($"Sakura crossing is discontinuous. Step {largestStep:F4} m, road seam {largestLaneSeam:F4} m");
        var ramp = Down(-60f,-122);
        var approachGradient = 100*Mathf.Abs(ramp.normal.x/ramp.normal.y);
        if (ramp.collider.name != "Plaza curb ramp" || approachGradient > 6.3f)
            throw new InvalidOperationException($"Unexpected plaza ramp grade of {approachGradient:F2}%");
        var root = GameObject.Find("Sakura streetscape · plaza and garden entrance");
        var props = root ? root.GetComponentsInChildren<Transform>() : Array.Empty<Transform>();
        if (props.Count(p=>p.name=="Zebra crossing · longitudinal bar") != 14 ||
            props.Count(p=>p.name=="Detectable warning strip") != 2 ||
            props.Count(p=>p.name=="Parked city bicycle") != 2 || !GameObject.Find("Harbor Gardens visitor map"))
            throw new InvalidOperationException("Streetscape landmarks are incomplete");
        Debug.Log($"SAKURA_STREETS_AUDIT walkingSamples={samples} laneSeams=10 maxRoadSeam={largestLaneSeam:F4}m maxHeightChangePer50mm={largestStep:F4}m plazaRampGrade={approachGradient:F2}%");
    }

    static void CheckRoutes(bool streets)
    {
        const float seam = -73.1101f;
        for (int i=-4;i<=4;i++)
        {
            float z = -173 + i;
            var existing = Down(seam+.055f,z);
            var extension = Down(seam-.055f,z);
            float difference = Mathf.Abs(existing.point.y-extension.point.y);
            if (!existing.collider.name.StartsWith("Native Road_01") || extension.collider.name != "Bending double-yellow road" || difference > .025f)
                throw new InvalidOperationException($"Road seam sample at z={z:F2} is {existing.collider.name} to {extension.collider.name}, height difference {difference:F4} m");
        }
        foreach (float sign in new[]{-1f,1f})
        {
            var pavement = Down(seam-.11f,-173 + sign*7.05f);
            if (pavement.collider.name != "Pedestrian sidewalk") throw new InvalidOperationException("Missing sidewalk at junction mouth");
        }
        var main = GameObject.Find("Sakura park main stair").transform;
        var treads = new List<float>();
        foreach (Transform tread in main)
        {
            var hit = Down(tread.position.x,tread.position.z);
            if (hit.collider.transform != tread) throw new InvalidOperationException($"Main stair blocked by {hit.collider.name} at {hit.point}");
            treads.Add(hit.point.y);
        }
        var foot = Down(-77.8f,-122);
        var head = Down(-91.7f,-122);
        string expectedFoot = streets ? "Garden entrance apron" : "Park entrance and verge";
        if (foot.collider.name != expectedFoot || head.collider.name != "Upper landing" ||
            Mathf.Abs(treads[0]-foot.point.y) > .19f || Mathf.Abs(treads.Last()-head.point.y) > .025f)
            throw new InvalidOperationException($"Main stair landing mismatch: {foot.collider.name} {foot.point.y:F3} to {head.collider.name} {head.point.y:F3}");
        foreach (var point in new[]{new Vector2(-98,-122),new Vector2(-106.5f,-134)})
            if (Down(point.x,point.y).collider.name != "Sakura walk") throw new InvalidOperationException("Missing collider on upper garden path");
        Debug.Log($"TERRACE_ROUTES roadSamples=9 sidewalkSamples=2 mainStairTreads={treads.Count} foot={foot.point.y:F3} landing={head.point.y:F3} upperPathSamples=2");
    }

    static void CheckUptownRoutes()
    {
        var buildings = GameObject.Find("Uptown buildings");
        var road = GameObject.Find("Uptown main carriageway");
        if (!buildings || buildings.transform.childCount != 14 || !road)
            throw new InvalidOperationException("Uptown is missing its new road or building groups");
        var vertices = road.GetComponent<MeshFilter>().sharedMesh.vertices;
        int laneSamples = 0;
        float roadLength = 0;
        float maxGrade = 0;
        var previous = (vertices[0]+vertices[1])*.5f;
        for (int i = 0; i < vertices.Length; i += 2)
        {
            var center = (vertices[i]+vertices[i+1])*.5f;
            var delta = center-previous;
            float horizontal = new Vector2(delta.x,delta.z).magnitude;
            if (horizontal > .001f) maxGrade = Mathf.Max(maxGrade,Mathf.Abs(delta.y)/horizontal);
            roadLength += delta.magnitude;
            previous = center;
            if (i == 0 || i >= vertices.Length-2) continue;
            foreach (float lane in new[]{.06f,.27f,.5f,.73f,.94f})
            {
                var point = Vector3.Lerp(vertices[i],vertices[i+1],lane);
                var hit = Down(point.x,point.z);
                if (hit.collider.gameObject != road && hit.collider.name != "Station connector" && hit.collider.name != "Station turning court")
                    throw new InvalidOperationException($"Uptown lane obstructed by {hit.collider.name} at {hit.point}");
                if (Mathf.Abs(hit.point.y-point.y) > .06f)
                    throw new InvalidOperationException($"Uptown lane height mismatch at {point}");
                laneSamples++;
            }
        }
        foreach (float x in new[]{-72.7f,-70.3f,-67.67f,-65.3f,-62.7f})
        {
            CheckSeam(new Vector2(x,-190.45f), new Vector2(x,-190.55f), "Native Road_01", "Uptown T-junction deck");
            CheckSeam(new Vector2(x,-207.45f), new Vector2(x,-207.55f), "Uptown T-junction deck", "Uptown main carriageway");
        }
        CheckSeam(new Vector2(-57.95f,-197.8f), new Vector2(-58.05f,-197.8f), "Native Road_01", "Uptown T-junction deck");
        // The connector begins within the main carriageway. Sample its exclusive section here.
        var connectorSamples = new[]{new Vector2(-50,-312.5f),new Vector2(-43,-311.3f),new Vector2(-32,-308.3f)};
        foreach (var sample in connectorSamples)
        {
            var hit = Down(sample.x,sample.y);
            if (hit.collider.name != "Station connector")
                throw new InvalidOperationException($"Station connector is covered by {hit.collider.name} at {hit.point}");
        }
        Debug.Log($"UPTOWN_ROUTES mainLength={roadLength:F1} laneSamples={laneSamples} seamPairs=11 connectorSamples=3 maxGrade={maxGrade:P1} buildings={buildings.transform.childCount}");
    }

    static void CheckSeam(Vector2 a, Vector2 b, string left, string right)
    {
        var one = Down(a.x,a.y);
        var two = Down(b.x,b.y);
        if (!one.collider.name.StartsWith(left) || !two.collider.name.StartsWith(right) || Mathf.Abs(one.point.y-two.point.y) > .028f)
            throw new InvalidOperationException($"Uptown seam at {a} to {b}: {one.collider.name} {one.point.y:F3} to {two.collider.name} {two.point.y:F3}");
    }

    static void CheckDetailRoutes()
    {
        const float west = -73.1101f, east = -62.237f, crossingZ = -205.68f;
        int crossingSamples = 0;
        float maxRampGrade = 0;
        foreach (float z in new[]{crossingZ-.75f,crossingZ,crossingZ+.75f})
        {
            for (int i=0;i<11;i++)
            {
                var road = Down(Mathf.Lerp(west+.035f,east-.035f,i/10f),z);
                if (road.collider.name != "Uptown T-junction deck")
                    throw new InvalidOperationException($"Crossing overlaps the carriageway at {road.point}");
                crossingSamples++;
            }
            foreach (float side in new[]{-1f,1f})
            {
                float edge = side<0 ? west : east;
                var road = Down(edge-side*.035f,z);
                var toe = Down(edge+side*.035f,z);
                var top = Down(edge+side*1.065f,z);
                var tactile = Down(edge+side*1.20f,z);
                float grade = Mathf.Abs(top.point.y-toe.point.y)/1.03f;
                if (toe.collider.name != "Flush crossing ramp" || top.collider.name != toe.collider.name ||
                    tactile.collider.name != "Tactile warning panel" || Mathf.Abs(road.point.y-toe.point.y)>.012f ||
                    Mathf.Abs(top.point.y-tactile.point.y)>.012f || grade>.04f)
                    throw new InvalidOperationException($"Crossing ramp blocked or uneven at {toe.point}; landing={tactile.collider.name}");
                maxRampGrade = Mathf.Max(maxRampGrade,grade);
                crossingSamples += 3;
            }
        }
        int marketSamples = CheckPavedApproach("Market approach walk");
        int workshopSamples = CheckPavedApproach("Workshop approach walk");
        var stationSurfaces = new[]{"Station turning court","Station entrance paving","Paved building lot"};
        var stationSamples = new[]{-382.46f,-382.56f,-383.7f,-384.91f,-385.1f,-385.6f,-385.32f};
        var expected = new[]{0,1,1,1,2,2,2};
        for (int i=0;i<stationSamples.Length;i++)
        {
            var surface = Down(-75,stationSamples[i]);
            if (surface.collider.name != stationSurfaces[expected[i]] || Mathf.Abs(surface.point.y-4.242f)>.012f)
                throw new InvalidOperationException($"Station entrance path obstructed at {surface.point} by {surface.collider.name}");
        }
        var tracks = GameObject.Find("Retained harbor railway · inset in granite setts");
        var rails = tracks.transform.Cast<Transform>().Where(t=>t.name=="Retained running rail").ToArray();
        if (rails.Length != 2 || tracks.GetComponentsInChildren<Collider>().Length != 0 ||
            rails.Any(t=>t.GetComponent<Renderer>().bounds.max.x >= -80.1f))
            throw new InvalidOperationException("Historic rails extend into the station turning court");
        Debug.Log($"TERRACE_DETAIL_ROUTES crossingSamples={crossingSamples} maxRampGrade={maxRampGrade:P1} marketSamples={marketSamples} workshopSamples={workshopSamples} stationSamples={stationSamples.Length} rails={rails.Length}");
    }

    static int CheckPavedApproach(string name)
    {
        var approach = GameObject.Find(name);
        var vertices = approach.GetComponent<MeshFilter>().sharedMesh.vertices;
        int count = 0;
        for (int i=2;i<vertices.Length-4;i+=2)
        {
            var center = approach.transform.TransformPoint((vertices[i]+vertices[i+1])*.5f);
            var surface = Down(center.x,center.z);
            if (surface.collider.gameObject != approach || Mathf.Abs(center.y-surface.point.y)>.005f)
                throw new InvalidOperationException($"{name} obstructed at {surface.point} by {surface.collider.name}");
            count++;
        }
        return count;
    }
}
