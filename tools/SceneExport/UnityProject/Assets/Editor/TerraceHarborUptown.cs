using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static partial class TerraceHarbor
{
    const string UptownRoot = "Uptown · main street extension";
    const float UptownCutZ = -190.5f;
    const float UptownCutX = -58f;
    const float UptownStartX = -67.67355f;
    const float UptownDeck = .2029f;
    const float UptownHalfRoad = 5.43655f;
    const float UptownLeadZ = -207.5f;

    static readonly Vector3[] UptownGuide = {
        P(UptownStartX, UptownLeadZ, UptownDeck), P(UptownStartX,-222,UptownDeck),
        P(-66,-243,.62f), P(-57,-268,1.4f), P(-54,-292,2.64f),
        P(-59,-314,3.58f), P(-73,-338,4.1f), P(-77,-357,4.22f), P(-73,-375,4.22f)
    };

    static Material uptownAsphalt, uptownWalk, uptownStone, uptownGlazing, uptownGold, uptownLawn;

    public static void BuildUptown()
    {
        try
        {
            var scene = EditorSceneManager.OpenScene(Assets + "/TerraceHarbor.unity");
            var oldSkyline = GameObject.Find("Rear streets and skyline");
            var road = GameObject.Find("Native Road_01 · branch opening only");
            if (!oldSkyline || !road || !Camera.main) throw new InvalidOperationException("Base scene is missing its road, skyline or camera");
            var output = Path.GetFullPath(Path.Combine(Output, "../terrace-harbor-uptown"));
            Directory.CreateDirectory(output);
            meshIndex = 700;
            Palette();
            uptownAsphalt = Mat("Uptown road surface","343433");
            uptownWalk = Mat("Uptown pale setts","AFABA1");
            uptownStone = Mat("Uptown sandstone","C9BDA7");
            uptownGlazing = Mat("Uptown glazing","557084",.32f);
            uptownGold = Mat("Uptown road paint","C1A048");
            uptownLawn = Mat("Uptown grass banks","758D58");

            var root = Group(UptownRoot, null, Vector3.zero);
            ReplaceFarCorner(road, road.transform.parent);
            UnityEngine.Object.DestroyImmediate(oldSkyline);
            BuildUptownLand(root);
            BuildUptownRoads(root);
            BuildUptownBlocks(root);

            var camera = Camera.main;
            var eye = camera.transform.position;
            var aim = eye + camera.transform.forward * 100;
            AssetDatabase.SaveAssets();
            if (!EditorSceneManager.SaveScene(scene, Assets + "/TerraceHarborUptown.unity"))
                throw new IOException("Could not save extended scene");
            Shot(camera, "street-entry", eye, aim, destination: output);
            Shot(camera, "uptown-street", P(-68,-185,8.6f), P(-65,-272,8.6f), destination: output);
            Shot(camera, "uptown-overview", P(-187,-129,143), P(-41,-269,6), destination: output);
            Shot(camera, "uptown-plan", P(-52,-260,370), P(-52,-260), true, output, 143);
            Debug.Log("UPTOWN_BUILD_OK");
            EditorApplication.Exit(0);
        }
        catch (Exception error)
        {
            Debug.LogException(error);
            EditorApplication.Exit(2);
        }
    }

    // Preserve the original UVs and remove only the far corner needed for the new junction.
    static void ReplaceFarCorner(GameObject original, Transform parent)
    {
        var mesh = original.GetComponent<MeshFilter>().sharedMesh;
        var source = mesh.vertices.Select(original.transform.TransformPoint).ToArray();
        var uv = mesh.uv;
        var indices = mesh.triangles;
        var retained = new List<RoadVertex>();
        for (int i = 0; i < indices.Length; i += 3)
        {
            var polygon = new List<RoadVertex>();
            for (int j = 0; j < 3; j++)
            {
                int index = indices[i+j];
                polygon.Add(new RoadVertex(source[index], uv[index]));
            }
            if (polygon.All(v => v.Position.x >= UptownCutX || v.Position.z >= UptownCutZ) &&
                (polygon.All(v => v.Position.x >= UptownCutX) || polygon.All(v => v.Position.z >= UptownCutZ)))
            {
                retained.AddRange(polygon);
                continue;
            }
            AppendRoadTriangles(retained, ClipRoad(polygon, v => v.z - UptownCutZ, true));
            var farSide = ClipRoad(polygon, v => v.z - UptownCutZ, false);
            AppendRoadTriangles(retained, ClipRoad(farSide, v => v.x - UptownCutX, true));
        }
        var replacement = Shape(parent, "Native Road_01 · branch and uptown junctions", retained.Select(v => v.Position).ToArray(),
            Enumerable.Range(0,retained.Count).ToArray(), original.GetComponent<MeshRenderer>().sharedMaterial, true);
        var clippedMesh = replacement.GetComponent<MeshFilter>().sharedMesh;
        clippedMesh.uv = retained.Select(v => v.UV).ToArray();
        clippedMesh.RecalculateTangents();
        EditorUtility.SetDirty(clippedMesh);
        UnityEngine.Object.DestroyImmediate(original);
    }

    static void AppendRoadTriangles(List<RoadVertex> target, List<RoadVertex> polygon)
    {
        for (int i = 2; i < polygon.Count; i++)
        {
            var a = polygon[0]; var b = polygon[i-1]; var c = polygon[i];
            if (Vector3.Cross(b.Position-a.Position,c.Position-a.Position).sqrMagnitude < 1e-10f) continue;
            target.Add(a); target.Add(b); target.Add(c);
        }
    }

    static void BuildUptownLand(Transform root)
    {
        var land = Group("Coast, city blocks and pocket parks",root,Vector3.zero);
        Terrace(land, "Uptown shoreline", new[] {P(-76,-192),P(-105,-214),P(-117,-241),P(-112,-263),P(-117,-292),P(-128,-319),
            P(-139,-352),P(-138,-377),P(-122,-394),P(-81,-404),P(-31,-401),P(16,-385),P(48,-352),P(60,-305),P(72,-253),P(58,-218),P(42,-203),P(-55,-203)}, -.12f,-3.5f,uptownLawn);
        Terrace(land, "Town blocks behind BLOOM", new[] {P(-57.8f,-170),P(-11,-174),P(22,-163),P(46,-169),P(51,-190),
            P(51,-202.4f),P(-56.5f,-202.4f),P(-56.5f,-193)}, -.04f,-.13f,uptownWalk);
        Terrace(land, "West quay promenade", new[]{P(-87,-212),P(-99,-216),P(-111,-240),P(-108,-257),P(-102,-265),P(-96,-252),P(-84,-228)},.13f,-.32f,uptownWalk);
        Terrace(land, "South station forecourt", new[]{P(-90,-374),P(-79,-370),P(-66,-371),P(-53,-372),P(-48,-388),P(-66,-397),P(-90,-394),P(-98,-383)},4.207f,-.11f,uptownWalk);
        Terrace(land, "Ridge park", new[]{P(-63,-355),P(-45,-343),P(-22,-347),P(-14,-367),P(-25,-383),P(-50,-381)},3.7f,-.08f,uptownLawn);
    }

    static void FlatPolygon(Transform root, string name, Material surface, bool collider, params Vector3[] outline)
    {
        Shape(root, name, outline, Triangulate(outline), surface, collider);
    }

    static void BuildUptownRoads(Transform root)
    {
        var street = Group("Extended main street and side streets",root,Vector3.zero);
        float west = UptownStartX-UptownHalfRoad, east = UptownStartX+UptownHalfRoad;
        const float nearCross = -192.7f, farCross = -202.98f;
        Vector3 Deck(float x, float z) => P(x,z,UptownDeck);
        FlatPolygon(street,"Uptown T-junction deck",uptownAsphalt,true,Deck(west,UptownCutZ),Deck(east,UptownCutZ),
            Deck(east,nearCross),Deck(UptownCutX,nearCross),Deck(UptownCutX,farCross),Deck(east,farCross),Deck(east,UptownLeadZ),Deck(west,UptownLeadZ));
        void WalkCorner(float xMin, float xMax, float zNear, float zFar)
        {
            FlatPolygon(street,"Junction sidewalk",uptownWalk,true,P(xMin,zNear,.228f),P(xMax,zNear,.228f),P(xMax,zFar,.228f),P(xMin,zFar,.228f));
        }
        WalkCorner(west-1.78f,west,UptownCutZ,UptownLeadZ);
        WalkCorner(east,east+1.85f,UptownCutZ,nearCross);
        WalkCorner(east,UptownCutX,farCross,UptownLeadZ);
        for (int i = 0; i < 9; i++)
        {
            float x = west + .58f + i*1.19f;
            Box(street,"Junction crossing stripe",P(x,-205.7f,UptownDeck+.011f),P(.43f,1.25f,.016f),ivory);
        }
        foreach (float offset in new[]{-.145f,.145f})
        {
            Paint(street,new[]{Deck(UptownStartX,UptownCutZ),Deck(UptownStartX,nearCross+.4f)},offset);
            Paint(street,new[]{Deck(UptownStartX,-206.65f),Deck(UptownStartX,UptownLeadZ)},offset);
        }

        // Keep the initial tangent straight so both halves of the seam share the same cross section.
        var path = Curve(UptownGuide);
        path[1].x=path[0].x;
        Strip(street,"Uptown main carriageway",path,-UptownHalfRoad,UptownHalfRoad,0,uptownAsphalt,true);
        foreach (float offset in new[]{-.145f,.145f}) Paint(street,path,offset);
        foreach (float sign in new[]{1f,-1f})
        {
            float a=UptownHalfRoad*sign, b=(UptownHalfRoad+.23f)*sign, c=(UptownHalfRoad+1.78f)*sign;
            var sections = sign > 0 ? new[]{path} : new[]{path.Take(50).ToArray(),path.Skip(51).ToArray()};
            foreach (var sidewalk in sections)
            {
                Strip(street,"Uptown curb",sidewalk,Mathf.Min(a,b),Mathf.Max(a,b),.09f,uptownStone);
                Strip(street,"Uptown sidewalk",sidewalk,Mathf.Min(b,c),Mathf.Max(b,c),.077f,uptownWalk,true);
                UptownSlope(street,sidewalk,c,sign);
            }
        }
        var cross = Curve(new[]{P(33,-200,.23f),P(21,-217,.21f),P(10,-231,.32f),P(-2,-246,.52f),P(-14,-265,1),P(-20,-286,1.9f),P(-24,-306,2.65f),P(-37,-326,3.8f)});
        Strip(street,"Market back street",cross,-3.4f,3.4f,0,uptownAsphalt,true);
        var backWalk = cross.Skip(4).ToArray();
        Strip(street,"Market back street sidewalk",backWalk,-4.85f,-3.4f,.08f,uptownWalk,true);
        var innerWalk = new[]{backWalk.Take(54).ToArray(),backWalk.Skip(58).ToArray()};
        foreach (var section in innerWalk)
            Strip(street,"Market back street sidewalk",section,3.4f,4.85f,.08f,uptownWalk,true);
        var link = Curve(new[]{P(-57.8f,-312.25f,3.455f),P(-49,-312.5f,3.445f),P(-38,-310,3.22f),P(-24,-305.8f,2.66f)});
        Strip(street,"Station connector",link,-2.55f,2.55f,0,uptownAsphalt,true);
        Box(street,"Station turning court",P(-74,-378,4.225f),P(12,9,.033f),uptownAsphalt).AddComponent<BoxCollider>();
        foreach (int i in new[]{14,22,31,42,49,58,65,73})
        {
            var at = path[i];
            var right = Right(path,i);
            StreetLamp(street, at+right*(UptownHalfRoad+1.4f),4.7f,0);
            if(i!=49) StreetLamp(street, at-right*(UptownHalfRoad+1.4f),4.7f,180);
        }
    }

    static void UptownSlope(Transform street, Vector3[] sidewalk, float c, float sign)
    {
            float outer = (UptownHalfRoad+7.25f)*sign;
            var slope = sidewalk.SelectMany((point,i) => new[]{point+Right(sidewalk,i)*c+Vector3.up*.077f,
                new Vector3(point.x+Right(sidewalk,i).x*outer,-.115f,point.z+Right(sidewalk,i).z*outer)}).ToArray();
            var tris = new List<int>();
            for (int i=0;i<sidewalk.Length-1;i++)
            {
                int v=i*2;
                tris.AddRange(sign > 0 ? new[]{v,v+2,v+1,v+1,v+2,v+3} : new[]{v,v+1,v+2,v+1,v+3,v+2});
            }
            Shape(street,"Street embankment",slope,tris.ToArray(),uptownLawn,true);
    }

    static void Paint(Transform street, Vector3[] path, float offset)
    {
        Strip(street,"Uptown double yellow",path,offset-.044f,offset+.044f,.014f,uptownGold);
    }
}
