using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static partial class TerraceHarbor
{
    internal const string StreetsScenePath = Assets + "/TerraceHarborStreets.unity";
    static readonly string StreetsOutput = Path.GetFullPath(Path.Combine(Output, "../terrace-harbor-streets"));
    const float GateZ = -122f, CrossingHalf = 1.65f;
    const float RoadY = .203f, PlazaY = -.028f, ParkY = .226f;
    const float ParkLaneEdge = -73.32f, PlazaLaneEdge = -62.35f;
    const float PlazaRampEnd = -58.65f;

    public static void BuildStreets()
    {
        try
        {
            var scene = EditorSceneManager.OpenScene(Assets + "/TerraceHarborDetail.unity");
            var camera = Camera.main;
            var eye = camera.transform.position;
            var aim = eye + camera.transform.forward * 100;
            Directory.CreateDirectory(StreetsOutput);
            meshIndex = 12000;
            var root = Group("Sakura streetscape · plaza and garden entrance", null, Vector3.zero);
            var steel = Mat("Sakura street · charcoal steel", "394445", .22f);
            var cypress = Mat("Sakura street · oiled cypress", "99684D", .15f);
            var stone = Mat("Sakura street · warm gray stone", "A49C90");
            var plum = Mat("Sakura street · plum enamel", "673B52", .19f);
            BuildGateCrossing(root, steel, stone);
            RepositionPlazaBench();
            BuildPlazaSeating(root, steel, cypress, stone, plum);
            BuildGardenArrival(root, steel, cypress, stone, plum);

            AssetDatabase.SaveAssets();
            if (!EditorSceneManager.SaveScene(scene, StreetsScenePath)) throw new IOException("Could not save the new streetscape scene");
            Shot(camera, "street-entry", eye, aim, destination: StreetsOutput);
            Shot(camera, "garden-crossing", P(-46,-109,8.2f), P(-75.3f,-123.1f,1.7f), destination: StreetsOutput);
            Shot(camera, "plaza-terrace", P(-59,-108.2f,2.8f), P(-38.7f,-117.8f,3.5f), destination: StreetsOutput);
            Debug.Log("SAKURA_STREETS_BUILD_OK");
            EditorApplication.Exit(0);
        }
        catch (Exception error)
        {
            Debug.LogException(error);
            EditorApplication.Exit(2);
        }
    }

    static void BuildGateCrossing(Transform parent, Material steel, Material stone)
    {
        var crossing = Group("Garden crossing and curb transitions", parent, Vector3.zero);
        var paint = Mat("Sakura street · warm white traffic paint", "E7E0CC");
        var tactile = Mat("Sakura street · ochre tactile paving", "B58B4B");
        var dome = Mat("Sakura street · ochre tactile dots", "C7A056");
        var gutter = Mat("Sakura street · gutter casting", "292F31", .2f);
        var road = GameObject.Find("Native Road_01 · branch and uptown junctions");
        var nativeCollider = road.GetComponent<MeshCollider>();
        Physics.SyncTransforms();
        float OriginalRoadY(float x) => nativeCollider.Raycast(new Ray(P(x,GateZ,3),Vector3.down),out var hit,6) ? hit.point.y : PlazaY;
        var shoulderSamples = new[]{PlazaLaneEdge,-62.05f,-61.4f,-60.6f,-60.36f,-60.16f,PlazaRampEnd};
        var shoulderHeights = shoulderSamples.Select(OriginalRoadY).ToArray();
        var nativeAsphalt = new Material(road.GetComponent<Renderer>().sharedMaterial) { name="Sakura street · asphalt repair" };
        string asphaltPath = Assets + "/Materials/Sakura street asphalt repair.mat";
        var asphaltPatch = AssetDatabase.LoadAssetAtPath<Material>(asphaltPath);
        if (!asphaltPatch)
        {
            asphaltPatch = nativeAsphalt;
            AssetDatabase.CreateAsset(asphaltPatch,asphaltPath);
        }
        else
        {
            EditorUtility.CopySerialized(nativeAsphalt,asphaltPatch);
            UnityEngine.Object.DestroyImmediate(nativeAsphalt);
        }
        // Locate the plain asphalt within the native cross-section and reuse its texture and UVs.
        var uv0 = NativeRoadUV(nativeCollider,-70.9f,GateZ-2);
        var uv1 = NativeRoadUV(nativeCollider,-69.7f,GateZ+2);
        CutCrossingBand(road);

        var carriageway = FlatGateStrip(crossing,"Reinstated asphalt at Sakura crossing",asphaltPatch,true,
            ParkLaneEdge,PlazaLaneEdge,RoadY,RoadY,GateZ-CrossingHalf,GateZ+CrossingHalf);
        var surface = carriageway.GetComponent<MeshFilter>().sharedMesh;
        surface.uv = surface.vertices.Select(v => new Vector2(
            Mathf.Lerp(uv0.x,uv1.x,Mathf.InverseLerp(ParkLaneEdge,PlazaLaneEdge,v.x)),
            Mathf.Lerp(uv0.y,uv1.y,Mathf.InverseLerp(GateZ-2,GateZ+2,v.z)))).ToArray();
        surface.RecalculateTangents();
        EditorUtility.SetDirty(surface);

        FlatGateStrip(crossing,"Park curb transition",stone,true,-74.81f,ParkLaneEdge,ParkY,RoadY,GateZ-CrossingHalf,GateZ+CrossingHalf);
        FlatGateStrip(crossing,"Garden entrance apron",stone,true,-77.99f,-74.81f,ParkY+.003f,ParkY+.003f,GateZ-2.45f,GateZ+2.45f);
        FlatGateStrip(crossing,"Plaza curb ramp",stone,true,PlazaLaneEdge,PlazaRampEnd,RoadY,PlazaY+.004f,GateZ-CrossingHalf,GateZ+CrossingHalf);
        float RampY(float x) => Mathf.Lerp(RoadY,PlazaY+.004f,Mathf.InverseLerp(PlazaLaneEdge,PlazaRampEnd,x));
        foreach (float side in new[]{-1f,1f})
        {
            var vertices = shoulderSamples.SelectMany((x,i) => new[]{P(x,GateZ+side*(CrossingHalf-.001f),RampY(x)),
                P(x,GateZ+side*(CrossingHalf+.90f),Mathf.Max(PlazaY+.006f,shoulderHeights[i]+.004f))}).ToArray();
            var indices = Enumerable.Range(0,shoulderSamples.Length-1).SelectMany(i=>{
                int v = i*2;
                return side>0 ? new[]{v,v+1,v+2,v+2,v+1,v+3} : new[]{v,v+2,v+1,v+2,v+3,v+1};
            }).ToArray();
            Shape(crossing,"Splayed ramp edge",vertices,indices,stone,true);
        }
        for (int i=0;i<14;i++)
        {
            float x = -72.96f+i*.782f;
            Box(crossing,"Zebra crossing · longitudinal bar",P(x,GateZ,RoadY+.004f),P(.395f,3.0f,.007f),paint);
        }
        TactileStrip(crossing,-74.1f,Mathf.Lerp(ParkY,RoadY,(-74.1f+74.81f)/(ParkLaneEdge+74.81f)),-.0154f,tactile,dome);
        TactileStrip(crossing,-61.84f,RampY(-61.84f),-.0614f,tactile,dome);
        CrossingSign(crossing,P(-76.1f,-125.5f,ParkY),0,steel,paint);
        CrossingSign(crossing,P(-59.15f,-117.9f,PlazaY),180,steel,paint);
        Drain(crossing,P(-72.98f,-126.1f,RoadY),steel,gutter);
        Drain(crossing,P(-62.48f,-117.0f,RoadY),steel,gutter);
        var lid = Group("Cast iron utility cover",crossing,P(-65.18f,-128.18f,RoadY));
        StreetCylinder(lid,"Ductile iron frame",P(0,0,.005f),.80f,.010f,steel);
        StreetCylinder(lid,"Recessed iron lid",P(0,0,.011f),.69f,.008f,gutter);
        for (int i=-3;i<=3;i++)
        {
            float offset = i*.082f;
            Box(lid,"Cast traction rib",P(0,offset,.017f),P(2*Mathf.Sqrt(.306f*.306f-offset*offset),.022f,.007f),steel);
        }
    }

    static Vector2 NativeRoadUV(MeshCollider road, float x, float z)
    {
        if (!road.Raycast(new Ray(P(x,z,2),Vector3.down),out var hit,3)) throw new InvalidOperationException("Missing native asphalt UV");
        return hit.textureCoord;
    }

    static void CutCrossingBand(GameObject road)
    {
        var native = road.GetComponent<MeshFilter>().sharedMesh;
        var points = native.vertices.Select(road.transform.TransformPoint).ToArray();
        var uv = native.uv;
        var indices = native.triangles;
        var kept = new List<RoadVertex>();
        for (int i=0;i<indices.Length;i+=3)
        {
            var triangle = new List<RoadVertex>(3);
            for (int j=0;j<3;j++) triangle.Add(new RoadVertex(points[indices[i+j]],uv[indices[i+j]]));
            AppendRoadTriangles(kept,ClipRoad(triangle,v=>-78f-v.x,true));
            var approach = ClipRoad(triangle,v=>v.x+78f,true);
            KeepOutsideBand(kept,ClipRoad(approach,v=>PlazaLaneEdge-v.x,true),CrossingHalf);
            KeepOutsideBand(kept,ClipRoad(approach,v=>v.x-PlazaLaneEdge,true),CrossingHalf+.90f);
        }
        var rebuilt = Shape(road.transform.parent,road.name,kept.Select(v=>v.Position).ToArray(),
            Enumerable.Range(0,kept.Count).ToArray(),road.GetComponent<Renderer>().sharedMaterial,true);
        var mesh = rebuilt.GetComponent<MeshFilter>().sharedMesh;
        mesh.uv = kept.Select(v=>v.UV).ToArray();
        mesh.RecalculateTangents();
        EditorUtility.SetDirty(mesh);
        UnityEngine.Object.DestroyImmediate(road);
    }

    static void KeepOutsideBand(List<RoadVertex> kept,List<RoadVertex> polygon,float half)
    {
        AppendRoadTriangles(kept,ClipRoad(polygon,v=>v.z-(GateZ+half),true));
        AppendRoadTriangles(kept,ClipRoad(polygon,v=>(GateZ-half)-v.z,true));
    }

    static GameObject FlatGateStrip(Transform parent, string name, Material material, bool collider,
        float x0,float x1,float y0,float y1,float z0,float z1) =>
        Shape(parent,name,new[]{P(x0,z0,y0),P(x0,z1,y0),P(x1,z0,y1),P(x1,z1,y1)},new[]{0,1,2,2,1,3},material,collider);

    static GameObject StreetCylinder(Transform parent, string name, Vector3 center, float diameter, float height, Material material)
    {
        var item = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        item.name = name;
        item.transform.SetParent(parent,false);
        item.transform.localPosition = center;
        item.transform.localScale = new Vector3(diameter,height*.5f,diameter);
        item.GetComponent<Renderer>().sharedMaterial = material;
        UnityEngine.Object.DestroyImmediate(item.GetComponent<Collider>());
        return item;
    }

    static void Drain(Transform parent, Vector3 at, Material frame, Material slots)
    {
        var drain = Group("Storm drain with cast grate",parent,at);
        Box(drain,"Recess shadow",P(0,0,.006f),P(.43f,.74f,.012f),slots);
        foreach (float side in new[]{-1f,1f})
            Box(drain,"Flange",P(side*.213f,0,.013f),P(.035f,.77f,.012f),frame);
        for (int i=-5;i<=5;i++) Box(drain,"Cast grate bar",P(0,i*.067f,.013f),P(.42f,.024f,.014f),frame);
    }

    static void TactileStrip(Transform parent, float x, float y, float slope, Material tile, Material studs)
    {
        var plate = Group("Detectable warning strip",parent,P(x,GateZ,y+.009f));
        plate.localRotation = Quaternion.Euler(0,0,Mathf.Atan(slope)*Mathf.Rad2Deg);
        for (int slab=-2;slab<=2;slab++)
        {
            float z = slab*.594f;
            Box(plate,"Ochre warning tile",P(0,z,.005f),P(.54f,.58f,.014f),tile);
            for (int row=-1;row<=1;row++)
            for (int col=-2;col<=2;col++)
                StreetCylinder(plate,"Truncated dome",P(row*.157f,z+col*.099f,.015f),.036f,.010f,studs);
        }
    }

    static void CrossingSign(Transform parent, Vector3 at, float angle, Material steel, Material paint)
    {
        var sign = Group("Pedestrian crossing sign",parent,at,angle);
        StreetCylinder(sign,"Galvanized signpost",P(0,0,1.28f),.077f,2.56f,steel);
        var signBlue = Mat("Sakura street · crossing blue", "3A6184");
        Box(sign,"Rounded enamel panel",P(0,-.044f,2.26f),P(.57f,.048f,.57f),signBlue);
        Shape(sign,"White triangle",new[]{P(0,-.074f,2.48f),P(.239f,-.074f,2.06f),P(-.239f,-.074f,2.06f)},new[]{0,1,2},paint);
        Ellipse(sign,"Pedestrian head",P(.033f,-.085f,2.352f),P(.050f,.019f,.051f),steel);
        var hip = P(0,-.086f,2.236f);
        var neck = P(.025f,-.086f,2.314f);
        Beam(sign,"Pedestrian torso",hip,neck,.031f,steel);
        Beam(sign,"Pedestrian raised arm",neck,P(.085f,-.086f,2.252f),.022f,steel);
        Beam(sign,"Pedestrian rear arm",neck,P(-.055f,-.086f,2.255f),.022f,steel);
        Beam(sign,"Pedestrian front leg",hip,P(.064f,-.086f,2.143f),.026f,steel);
        Beam(sign,"Pedestrian rear leg",hip,P(-.071f,-.086f,2.156f),.026f,steel);
    }

    static void BuildPlazaSeating(Transform parent, Material steel, Material wood, Material stone, Material plum)
    {
        var terrace = Group("BLOOM plaza · café and cycle parking",parent,Vector3.zero);
        var lightCanvas = Mat("Sakura street · natural canvas", "E5D4AD");
        var roseCanvas = Mat("Sakura street · rose canvas", "A15761");
        var bronze = Mat("Sakura street · bicycle frames", "607B79", .24f);
        var rubber = Mat("Sakura street · tire rubber", "272625");
        var rim = Mat("Sakura street · wheel alloy", "B6B5AC", .4f);
        var leaves = Mat("Sakura street · sedge", "596E42");
        var paleLeaves = Mat("Sakura street · sedge tips", "869551");

        foreach (var at in new[]{P(-43.5f,-113.05f),P(-39.7f,-112.35f),P(-35.9f,-112.15f)})
        {
            var bay = Group("Café table and chairs",terrace,at+Vector3.up*PlazaY,at.x*6);
            StreetCylinder(bay,"Cast table foot",P(0,0,.036f),.43f,.071f,steel);
            StreetCylinder(bay,"Central table pedestal",P(0,0,.376f),.075f,.68f,steel);
            StreetCylinder(bay,"Round cypress table top",P(0,0,.725f),.83f,.045f,wood);
            foreach (float sign in new[]{-1f,1f})
            {
                var chair = Group("Café chair",bay,P(sign*.83f,.14f),sign*90);
                for (int i=-2;i<=2;i++) Box(chair,"Cypress seat slat",P(0,i*.078f,.435f),P(.40f,.065f,.038f),wood);
                foreach (float side in new[]{-1f,1f})
                {
                    Beam(chair,"Front leg",P(.167f*side,-.155f,.01f),P(.155f*side,-.137f,.424f),.032f,steel);
                    Beam(chair,"Back upright",P(.181f*side,.209f,.01f),P(.170f*side,.177f,.835f),.036f,steel);
                }
                Box(chair,"Cypress backrest",P(0,.170f,.748f),P(.393f,.05f,.107f),wood);
            }
            if (at.x < -41 || at.x > -38) CaféUmbrella(bay,steel,lightCanvas,roseCanvas,at.x < -41);
        }
        foreach (var at in new[]{P(-46.0f,-113.0f,PlazaY),P(-33.7f,-112.2f,PlazaY)})
            StreetPlanter(terrace,at,stone,leaves,paleLeaves);

        var cycle = Group("Cycle parking bay",terrace,P(-53.9f,-115.4f,PlazaY),0);
        for (int i=0;i<3;i++)
        {
            float x = (i-1)*.91f;
            var hoop = Group("Inverted U cycle rack",cycle,P(x,0));
            var profile = new[]{P(0,-.38f,.01f),P(0,-.38f,.61f),P(0,-.31f,.75f),P(0,-.18f,.81f),
                P(0,.18f,.81f),P(0,.31f,.75f),P(0,.38f,.61f),P(0,.38f,.01f)};
            for (int j=1;j<profile.Length;j++) Beam(hoop,"Formed steel tube",profile[j-1],profile[j],.047f,steel);
            foreach (float end in new[]{-.38f,.38f}) StreetCylinder(hoop,"Anchor plate",P(0,end,.015f),.115f,.026f,steel);
            if (i!=1) StreetBicycle(cycle,P(x+.27f,0),i==0?bronze:plum,steel,rim,rubber,wood);
        }
        StreetBin(terrace,P(-57.83f,-115.8f,PlazaY),steel,wood);
    }

    static void RepositionPlazaBench()
    {
        var bench = UnityEngine.Object.FindObjectsByType<Transform>(FindObjectsSortMode.None)
            .Where(t=>t.name.StartsWith("Bundle prop · Reuse_主城_长椅",StringComparison.Ordinal))
            .SingleOrDefault(t=>t.GetComponentsInChildren<Renderer>().Any(r=>(r.bounds.center-P(-59,-124,.4f)).sqrMagnitude<1.45f));
        if (bench) bench.position += P(0,-2.35f);
    }

    static void CaféUmbrella(Transform parent, Material steel, Material canvas, Material trimCanvas, bool striped)
    {
        StreetCylinder(parent,"Umbrella mast",P(0,0,1.264f),.049f,2.528f,steel);
        const int panels = 8;
        for (int i=0;i<panels;i++)
        {
            float a = 2*Mathf.PI*(i+.5f)/panels;
            float b = a+2*Mathf.PI/panels;
            var tip = P(0,0,2.61f);
            var first = P(Mathf.Cos(a)*1.36f,Mathf.Sin(a)*1.36f,2.17f);
            var second = P(Mathf.Cos(b)*1.36f,Mathf.Sin(b)*1.36f,2.17f);
            var fabric = striped && i%2==0 ? trimCanvas : canvas;
            Shape(parent,"Umbrella canvas gore",new[]{tip,first,second,tip,first,second},new[]{0,2,1,3,4,5},fabric);
            Beam(parent,"Umbrella rib",tip-Vector3.up*.018f,first-Vector3.up*.018f,.021f,steel);
            var hemFirst = first-Vector3.up*.13f;
            var hemSecond = second-Vector3.up*.13f;
            Shape(parent,"Umbrella valance",new[]{first,second,hemFirst,hemSecond,first,second,hemFirst,hemSecond},
                new[]{0,1,2,2,1,3,4,6,5,6,7,5},striped?trimCanvas:canvas);
        }
        StreetCylinder(parent,"Umbrella finial",P(0,0,2.62f),.087f,.045f,steel);
    }

    static void StreetBicycle(Transform parent, Vector3 at, Material frame, Material steel, Material rim, Material tire, Material saddle)
    {
        var bike = Group("Parked city bicycle",parent,at);
        const float tireRadius = .341f;
        foreach (float wheel in new[]{-.52f,.52f})
        {
            var center = P(0,wheel,tireRadius+.012f);
            var vertices = new List<Vector3>();
            var faces = new List<int>();
            const int segments=28, section=6;
            for (int i=0;i<segments;i++)
            for (int j=0;j<section;j++)
            {
                float a=i*(2*Mathf.PI/segments), b=j*(2*Mathf.PI/section);
                float r=tireRadius-.017f+Mathf.Cos(b)*.019f;
                vertices.Add(center+P(.019f*Mathf.Sin(b),r*Mathf.Cos(a),r*Mathf.Sin(a)));
                int v=i*section+j, next=i*section+(j+1)%section;
                int outer=((i+1)%segments)*section+j, diagonal=((i+1)%segments)*section+(j+1)%section;
                faces.AddRange(new[]{v,next,outer,next,diagonal,outer});
            }
            Shape(bike,"Pneumatic tire",vertices.ToArray(),faces.ToArray(),tire);
            for (int i=0;i<16;i++)
            {
                float a = i*Mathf.PI/8;
                float b = (i+1)*Mathf.PI/8;
                var perimeter = center+P(0,.301f*Mathf.Cos(a),.301f*Mathf.Sin(a));
                var next = center+P(0,.301f*Mathf.Cos(b),.301f*Mathf.Sin(b));
                Beam(bike,"Alloy rim",perimeter,next,.017f,rim);
                if (i%2==0) Beam(bike,"Tension spoke",center,perimeter,.006f,rim);
            }
            Box(bike,"Hub",center,P(.123f,.034f,.034f),steel);
        }
        var rear=P(0,-.52f,.353f); var front=P(0,.52f,.353f);
        var crank=P(0,-.064f,.368f); var seat=P(0,-.235f,.769f);
        var head=P(0,.333f,.766f);
        foreach (var member in new[]{(rear,seat),(rear,crank),(seat,crank),(seat,head),(head,crank),(head,front)})
            Beam(bike,"Brazed frame tube",member.Item1,member.Item2,.033f,frame);
        Beam(bike,"Seat post",seat,P(0,-.278f,.865f),.025f,steel);
        Ellipse(bike,"Leather saddle",P(0,-.27f,.875f),P(.155f,.219f,.046f),saddle);
        Beam(bike,"Quill stem",head,P(0,.289f,.943f),.027f,steel);
        Beam(bike,"Swept handlebar",P(-.235f,.288f,.943f),P(.235f,.288f,.943f),.025f,rim);
        foreach (float side in new[]{-1f,1f})
        {
            Box(bike,"Rubber grip",P(side*.216f,.288f,.943f),P(.106f,.030f,.031f),tire);
            Box(bike,"Pedal",P(side*.106f,-.064f+side*.115f,.368f),P(.088f,.082f,.029f),steel);
        }
    }

    static void StreetPlanter(Transform parent, Vector3 at, Material stone, Material green, Material pale)
    {
        var bed = Group("Sedge planter",parent,at);
        var soil = Mat("Sakura street · mulch", "5A483D");
        Box(bed,"Stone planter block",P(0,0,.22f),P(1.5f,.67f,.44f),stone);
        Box(bed,"Recessed mulch",P(0,0,.443f),P(1.35f,.52f,.019f),soil);
        var random = new System.Random(713);
        var vertices = new List<Vector3>();
        var faces = new List<int>();
        var highlights = new List<int>();
        for (int i=0;i<64;i++)
        {
            float x = ((float)random.NextDouble()-.5f)*1.26f;
            float z = ((float)random.NextDouble()-.5f)*.44f;
            float a = (float)random.NextDouble()*Mathf.PI*2;
            float h = .17f+(float)random.NextDouble()*.27f;
            var vertical = Vector3.up*h;
            var lean = P(Mathf.Cos(a)*.16f,Mathf.Sin(a)*.16f);
            var side = P(lean.z*.10f,-lean.x*.10f);
            var foot = P(x,z,.448f);
            int k=vertices.Count;
            var left = foot+vertical*.67f+lean*.42f+side;
            var right = foot+vertical*.67f+lean*.42f-side;
            var tip = foot+vertical+lean;
            vertices.AddRange(new[]{foot,left,right,tip,foot,left,right,tip});
            var target = i%3==0?highlights:faces;
            target.AddRange(new[]{k,k+1,k+2,k+1,k+3,k+2,k+4,k+6,k+5,k+5,k+6,k+7});
        }
        foreach (var foliage in new[]{("Sedge blades",faces,green),("Sedge highlights",highlights,pale)})
        {
            var renderer = Shape(bed,foliage.Item1,vertices.ToArray(),foliage.Item2.ToArray(),foliage.Item3).GetComponent<MeshRenderer>();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }
    }

    static void StreetBin(Transform parent,Vector3 at,Material steel,Material wood)
    {
        var bin = Group("Slatted litter bin",parent,at);
        StreetCylinder(bin,"Metal inner liner",P(0,0,.37f),.39f,.73f,steel);
        for (int i=0;i<16;i++)
        {
            float theta=i*Mathf.PI/8;
            var slat=Box(bin,"Timber bin slat",P(.208f*Mathf.Sin(theta),.208f*Mathf.Cos(theta),.365f),P(.063f,.029f,.66f),wood);
            slat.transform.localRotation=Quaternion.Euler(0,theta*Mathf.Rad2Deg,0);
        }
        StreetCylinder(bin,"Rounded bin cap",P(0,0,.737f),.45f,.075f,steel);
        var inlay=Mat("Sakura street · dark recess", "242729");
        Box(bin,"Dark waste opening",P(0,0,.778f),P(.244f,.120f,.010f),inlay);
    }

    static void BuildGardenArrival(Transform parent, Material steel, Material wood, Material stone, Material plum)
    {
        var arrival = Group("Harbor Gardens · gate and wayfinding",parent,Vector3.zero);
        var sign = Group("Harbor Gardens visitor map",arrival,P(-76.87f,-118.55f,ParkY),-98);
        var cream = Mat("Sakura street · wayfinding paper", "E8DFC8");
        var route = Mat("Sakura street · map path", "70897C");
        var parkGreen = Mat("Sakura street · map park", "A7AF83");
        var salmon = Mat("Sakura street · map pin", "BB6670");
        foreach (float x in new[]{-.41f,.41f})
        {
            Box(sign,"Map post",P(x,0,1.0f),P(.062f,.08f,2f),steel);
            Box(sign,"Map post shoe",P(x,0,.035f),P(.18f,.17f,.07f),steel);
        }
        Box(sign,"Enamel map case",P(0,0,1.47f),P(1.28f,.12f,1.33f),plum);
        Box(sign,"Printed map face",P(0,-.066f,1.39f),P(1.15f,.015f,.79f),cream);
        Sign(sign,"HARBOR GARDENS",P(0,-.077f,1.985f),.11f);
        Sign(sign,"SAKURA WALK  /  MAIN STAIR",P(0,-.076f,.91f),.067f);
        Box(sign,"Garden map area",P(.092f,-.078f,1.41f),P(.81f,.006f,.563f),parkGreen);
        var points = new[]{P(-.36f,-.087f,1.17f),P(-.14f,-.087f,1.17f),P(-.14f,-.087f,1.47f),P(.126f,-.087f,1.47f),P(.126f,-.087f,1.62f),P(.33f,-.087f,1.62f)};
        for (int i=1;i<points.Length;i++) Beam(sign,"Printed path segment",points[i-1],points[i],.022f,route);
        Ellipse(sign,"You are here dot",points[0]-Vector3.forward*.011f,P(.091f,.010f,.091f),salmon);
        for (int i=0;i<6;i++) Ellipse(sign,"Blossom map marker",P(.24f+.125f*(i%2),-.084f,1.23f+(i/2)*.104f),P(.057f,.010f,.057f),salmon);

        StreetBin(arrival,P(-76.85f,-125.55f,ParkY),steel,wood);
        var small = Group("Upper garden direction marker",arrival,P(-96.35f,-120.05f,4.4f),-78);
        Box(small,"Wayfinder stake",P(0,0,.76f),P(.059f,.078f,1.52f),steel);
        Box(small,"Sakura walk enamel blade",P(.265f,0,1.415f),P(.91f,.055f,.206f),plum);
        Sign(small,"SAKURA WALK  >",P(.24f,-.037f,1.424f),.09f);
        var leaves=Mat("Sakura street · sedge", "596E42");
        var pale=Mat("Sakura street · sedge tips", "869551");
        StreetPlanter(arrival,P(-95.23f,-119.90f,4.4f),stone,leaves,pale);
        StreetPlanter(arrival,P(-96.82f,-124.12f,4.4f),stone,leaves,pale);
    }

    public static void ProbeStreets()
    {
        EditorSceneManager.OpenScene(Assets + "/TerraceHarborDetail.unity");
        Physics.SyncTransforms();
        foreach (var z in new[]{-113f,-118f,-122f,-126f,-133f,-142f})
        {
            var samples = Enumerable.Range(0,61).Select(i=>-83f+i*.5f).Select(x=>
            {
                if (!Physics.Raycast(P(x,z,12),Vector3.down,out var hit,15)) return $"{x:F1}=none";
                return $"{x:F1}={hit.collider.name.Replace("Native Road_01 · branch and uptown junctions","road").Replace("Home_BackGround_Floor","floor").Replace("Park entrance and verge","verge")}@{hit.point.y:F3}";
            });
            Debug.Log($"STREETS PROFILE z={z}: {string.Join(" ",samples)}");
        }
        var shops=GameObject.Find("Original BLOOM and adjoining shop row");
        foreach (var r in shops.GetComponentsInChildren<MeshRenderer>().Where(r=>r.bounds.size.y>4 && r.bounds.max.x>-60))
            Debug.Log($"STREETS FACADE {r.name}: {r.bounds.min.ToString("F2")} .. {r.bounds.max.ToString("F2")}");
        Debug.Log($"STREETS CAMERA {Camera.main.transform.position} forward {Camera.main.transform.forward}");
        Directory.CreateDirectory(StreetsOutput);
        Shot(Camera.main,"site-plan",P(-67,-124,64),P(-67,-124,0), true, StreetsOutput, 26);
        EditorApplication.Exit(0);
    }
}
