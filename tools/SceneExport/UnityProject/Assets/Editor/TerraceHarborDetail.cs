using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static partial class TerraceHarbor
{
    public static void BuildDetail()
    {
        try
        {
            var scene = EditorSceneManager.OpenScene(Assets + "/TerraceHarborUptown.unity");
            var camera = Camera.main;
            var eye = camera.transform.position;
            var aim = eye + camera.transform.forward * 100;
            var output = Path.GetFullPath(Path.Combine(Output, "../terrace-harbor-detail"));
            Directory.CreateDirectory(output);
            meshIndex = 900;
            Palette();
            var details = Group("Harbor streetscape details", null, Vector3.zero);
            DetailMarketCrossing(details);
            var buildings = GameObject.Find("Uptown buildings").transform;
            DetailShopfront(buildings.Find("01 · Market Hall"), "Market hall", "Harbor Market shopfronts", 4.1f, 4, false);
            var workshop = buildings.Find("02 · Quay Workshops");
            DetailShopfront(workshop, "Brick workshop", "Quay Works shopfronts", 3.45f, 3, true);
            DetailWorkshopApproach(details, workshop);
            DetailSouthStation(details, buildings.Find("09 · South Station"));
            DetailStationSquare(details);
            var trees = GameObject.Find("Promenade trees and raised planters").transform;
            trees.Cast<Transform>().First(t => Mathf.Abs(t.position.z+225)<.01f).position = P(-85.7f,-221.5f,.127f);
            trees.Cast<Transform>().First(t => Mathf.Abs(t.position.z+376)<.01f).position = P(-88.2f,-375.5f,4.207f);

            AssetDatabase.SaveAssets();
            if (!EditorSceneManager.SaveScene(scene, Assets + "/TerraceHarborDetail.unity"))
                throw new IOException("Could not save detailed scene");
            Shot(camera, "street-entry", eye, aim, destination: output);
            Shot(camera, "market-crossing", P(-72,-192,4.2f), P(-59,-223,4.6f), destination: output);
            Shot(camera, "quay-workshops", P(-70,-223.5f,2.05f), P(-85,-233,4.1f), destination: output);
            Shot(camera, "south-station", P(-88,-358,12.1f), P(-78.5f,-387,9.8f), destination: output);
            Debug.Log("TERRACE_DETAIL_BUILD_OK");
            EditorApplication.Exit(0);
        }
        catch (Exception error)
        {
            Debug.LogException(error);
            EditorApplication.Exit(2);
        }
    }

    static void DetailMarketCrossing(Transform details)
    {
        var street = GameObject.Find("Extended main street and side streets").transform;
        foreach (Transform item in street.Cast<Transform>().Where(item => item.name == "Junction crossing stripe").ToArray())
            UnityEngine.Object.DestroyImmediate(item.gameObject);
        var crossing = Group("Market pedestrian crossing", details, Vector3.zero);
        var marking = Mat("Detail road paint", "D8D2B9");
        var stone = DetailSetts();
        var tactile = Mat("Detail ochre tactile paving", "BF9347");
        const float z = -205.68f;
        const float halfCrossing = 1.1f;
        float west = UptownStartX - UptownHalfRoad, east = UptownStartX + UptownHalfRoad;
        // Split the legacy flat sidewalks at the ramps. A ramp laid on top would retain the raised road edge.
        var cutSidewalks = street.Cast<Transform>().Where(item=>item.name == "Junction sidewalk").Where(item=>
            item.GetComponent<MeshFilter>().sharedMesh.bounds.min.z < z).ToArray();
        foreach(var item in cutSidewalks)
        {
            var bounds = item.GetComponent<MeshFilter>().sharedMesh.bounds;
            bool onWest = bounds.center.x < west;
            float edge = onWest ? west : east;
            float side = onWest ? -1 : 1;
            float outer = onWest ? bounds.min.x : bounds.max.x;
            var oldMaterial = item.GetComponent<Renderer>().sharedMaterial;
            void SidewalkPiece(float minZ, float maxZ, float insideEdge)
            {
                FlatPolygon(street,"Junction sidewalk",oldMaterial,true,P(insideEdge,minZ,.228f),P(insideEdge,maxZ,.228f),
                    P(outer,maxZ,.228f),P(outer,minZ,.228f));
            }
            SidewalkPiece(bounds.min.z,z-halfCrossing,edge);
            SidewalkPiece(z+halfCrossing,bounds.max.z,edge);
            SidewalkPiece(z-halfCrossing,z+halfCrossing,edge+side*1.7f);
            UnityEngine.Object.DestroyImmediate(item.gameObject);
        }
        for (int i = 0; i < 12; i++)
            Box(crossing, "Reflective crossing stripe", P(west+.47f+i*.90f,z,UptownDeck+.004f), P(.46f,2*halfCrossing,.007f), marking);
        const float rampLength = 1.1f, landingHeight = .232f;
        foreach (float side in new[]{-1f,1f})
        {
            float edge = side < 0 ? west : east;
            Vector3[] ramp = {P(edge,z-halfCrossing,UptownDeck+.004f),P(edge,z+halfCrossing,UptownDeck+.004f),
                P(edge+side*rampLength,z+halfCrossing,landingHeight),P(edge+side*rampLength,z-halfCrossing,landingHeight)};
            DetailPavedMesh(Shape(crossing,"Flush crossing ramp",ramp,Triangulate(ramp),stone,true));
            foreach(float flank in new[]{-1f,1f})
                Beam(crossing,"Ramp edge",P(edge,z+flank*halfCrossing,.219f),P(edge+side*rampLength,z+flank*halfCrossing,.222f),.019f,curb);
            Box(crossing, "Tactile warning panel", P(edge+side*1.40f,z,landingHeight-.019f), P(.60f,2.20f,.040f), tactile).AddComponent<BoxCollider>();
            for(int row=0;row<4;row++) for(int col=0;col<12;col++)
                Box(crossing,"Raised tactile stud",P(edge+side*(1.18f+row*.142f),z-.87f+col*.158f,landingHeight+.009f),P(.039f,.012f,.039f),tactile);
        }

        // Link the crossing to the market arcade without occupying the vehicle junction.
        var walk = Curve(new[]{P(-60.42f,z,.235f), P(-56.8f,-206.05f,.236f), P(-52.4f,-207.25f,.192f), P(-47.3f,-209.1f,.14f), P(-44.1f,-209.8f,.126f)});
        Strip(crossing,"Market approach walk", walk,-1.03f,1.03f,0,stone,true);
        DetailPavedMesh(crossing.Find("Market approach walk").gameObject);
        Box(crossing, "Wayfinding post",P(-59.7f,-207.2f,1.32f),P(.07f,.07f,2.2f),trim);
        Box(crossing,"Market direction panel",P(-59.7f,-207.1f,2.23f),P(2.4f,.07f,.34f),trim);
        Sign(Group("Market direction",crossing,P(-59.7f,-207.052f,2.23f),180),"<  HARBOR MARKET",Vector3.zero,.268f);
        Box(crossing,"Access cover",P(-69.6f,-201.2f,UptownDeck+.002f),P(.65f,.65f,.004f),granite);
        for(int n=0;n<6;n++)
            Box(crossing,"Access cover tread",P(-69.85f+n*.10f,-201.2f,UptownDeck+.004f),P(.024f,.51f,.0025f),trim);
    }

    static void DetailWorkshopApproach(Transform details, Transform workshop)
    {
        var road = Curve(UptownGuide);
        var target = workshop.TransformPoint(P(0,8.47f,.007f));
        int index = Enumerable.Range(8, 15).OrderBy(i=>(Vector3.Scale(road[i]-target,new Vector3(1,0,1))).sqrMagnitude).First();
        var at = road[index] + Right(road,index)*(UptownHalfRoad+1.68f) + Vector3.up*.083f;
        var path = Curve(new[]{at, Vector3.Lerp(at,target,.46f)+Vector3.forward*.36f,target});
        Strip(details,"Workshop approach walk",path,-.99f,.99f,0,DetailSetts(),true);
        DetailPavedMesh(details.Find("Workshop approach walk").gameObject);
    }

    static void DetailStationSquare(Transform details)
    {
        var court = GameObject.Find("South station forecourt");
        var filter = court.GetComponent<MeshFilter>();
        string meshPath = Assets+"/Meshes/Detail Station paving.asset";
        var pavedMesh = AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);
        if (!pavedMesh)
        {
            pavedMesh = UnityEngine.Object.Instantiate(filter.sharedMesh);
            pavedMesh.name = "Station plaza stone paving";
            AssetDatabase.CreateAsset(pavedMesh, meshPath);
        }
        filter.sharedMesh = pavedMesh;
        court.GetComponent<MeshRenderer>().sharedMaterial = DetailSetts();
        DetailPavedMesh(court);
        var path = Group("Station entrance approach", details, Vector3.zero);
        var paving = DetailSetts();
        var entry = new[]{P(-76.39f,-382.502f,4.244f),P(-73.61f,-382.502f,4.244f),
            P(-73.61f,-385.03f,4.244f),P(-76.39f,-385.03f,4.244f)};
        DetailPavedMesh(Shape(path,"Station entrance paving",entry,Triangulate(entry),paving,true));
        var iron = Mat("Detail station painted iron", "213D40", .28f);
        var quayEdge = new[]{P(-89.8f,-393.4f,4.205f),P(-97.35f,-383,4.205f),P(-89.92f,-374.53f,4.205f)};
        var railing = Group("Station quay edge railing", details, Vector3.zero);
        for(int i=1;i<quayEdge.Length;i++)
        {
            var start=quayEdge[i-1];
            var end=quayEdge[i];
            foreach(float height in new[]{.14f,1.00f})
                Beam(railing,"Quay handrail",start+Vector3.up*height,end+Vector3.up*height,.056f,iron);
            int pickets=Mathf.CeilToInt(Vector3.Distance(start,end)/.22f);
            for(int j=0;j<=pickets;j++)
            {
                if(i>1 && j==0) continue;
                var at=Vector3.Lerp(start,end,(float)j/pickets);
                bool post=j%9==0 || j==pickets;
                float height = post ? 1.06f : .88f;
                float width = post ? .064f : .025f;
                Box(railing,"Quay railing upright",at+Vector3.up*(post ? height/2 : .13f+height/2),P(width,width,height),iron);
            }
        }
    }

    static void DetailPavedMesh(GameObject paving)
    {
        var mesh = paving.GetComponent<MeshFilter>().sharedMesh;
        mesh.uv = mesh.vertices.Select(v=>new Vector2(v.x/1.92f,v.z/1.28f)).ToArray();
        mesh.RecalculateTangents();
        EditorUtility.SetDirty(mesh);
    }

    static Material DetailSetts()
    {
        string path = Assets + "/Materials/Detail stone paving texture.asset";
        var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        if (!texture)
        {
            const int size=256;
            texture = new Texture2D(size,size,TextureFormat.RGBA32,true) {name="Staggered granite paving slabs",anisoLevel=8};
            var colors = new Color32[size*size];
            var random = new System.Random(107);
            var stone = ColorHex("AEA69A");
            var mortar = ColorHex("8B8378");
            for(int row=0;row<4;row++)
            {
                var tones = Enumerable.Range(0,4).Select(_=>.88f+(float)random.NextDouble()*.20f).ToArray();
                for(int y=0;y<64;y++) for(int x=0;x<size;x++)
                {
                    int col = (x+(row%2)*32) % size;
                    float grain=.96f+(float)random.NextDouble()*.08f;
                    Color pixel=y<2 || col%64<2 ? mortar*grain : stone*(grain*tones[col/64]);
                    pixel.a=1;
                    colors[(row*64+y)*size+x]=pixel;
                }
            }
            texture.SetPixels32(colors);
            texture.Apply(true);
            AssetDatabase.CreateAsset(texture,path);
        }
        var material=Mat("Detail staggered granite paving", "FFFFFF");
        material.mainTexture=texture;
        EditorUtility.SetDirty(material);
        return material;
    }

    static void DetailShopfront(Transform lot, string wingName, string name, float story, int bays, bool workshop)
    {
        var wing = lot.Find(wingName);
        var mass = wing.Find("Facade mass");
        float width = mass.localScale.x, depth = mass.localScale.z, height = mass.localScale.y;
        float face = depth/2;
        var wall = mass.GetComponent<Renderer>().sharedMaterial;
        var masonry = DetailBrickMaterial(workshop);
        var shop = Group(name, wing, Vector3.zero);
        var frames = Mat(workshop ? "Detail workshop painted frames" : "Detail market painted frames",workshop ? "334B4B" : "334E42");
        var deepGlass = Mat("Detail clear display glass", "375759", .42f);
        var warmGlass = Mat("Detail lit display glass", "826A47", .25f);
        var plinth = Mat("Detail dressed stone", "B0A294");
        var brass = Mat("Detail storefront brass", "A38852", .33f);
        foreach (Transform part in wing.Cast<Transform>().Where(t=> (t.name == "Entrance doors" || t.name == "Window sill" || t.name == "Window glazing" || t.name == "Recessed opening") && t.localPosition.z > face && t.localPosition.y < story).ToArray())
            UnityEngine.Object.DestroyImmediate(part.gameObject);
        const float recess = .68f;
        mass.localScale = P(width,depth,height-story);
        mass.localPosition = P(0,0,(height+story)*.5f);
        Box(wing,"Set-back ground floor mass",P(0,-recess*.5f,story*.5f),P(width,depth-recess,story),wall);
        DetailWallFace(shop,masonry,P(-width/2,face+.003f,story),P(width/2,face+.003f,story),height-story);
        DetailWallFace(shop,masonry,P(width/2,-face-.003f),P(-width/2,-face-.003f),height);
        DetailWallFace(shop,masonry,P(width/2+.003f,face),P(width/2+.003f,-face),height);
        DetailWallFace(shop,masonry,P(-width/2-.003f,-face),P(-width/2-.003f,face),height);

        float bay = width/bays;
        for(int i=0;i<=bays;i++)
        {
            float x = -width*.5f+i*bay;
            Box(shop,"Masonry arcade pier",P(x,face-recess*.46f,story*.5f),P(.49f,recess+.09f,story),wall);
            Box(shop,"Pier base",P(x,face-.28f,.19f),P(.61f,.86f,.38f),plinth);
            Box(shop,"Pier impost",P(x,face-.26f,story-.49f),P(.63f,.84f,.16f),plinth);
        }
        string[] tenants = workshop ? new[]{"QUAY CYCLES","BOAT REPAIR","SAIL LOFT"} : new[]{"FISHMONGER","HARBOR BAKERY","GROCER","MARKET HALL"};
        Box(shop,"Stone belt course",P(0,face+.06f,story+.03f),P(width+.14f,.22f,.19f),plinth);
        for(int i=0;i<bays;i++)
        {
            float x = -width*.5f+(i+.5f)*bay;
            float clear = bay-.59f;
            float top = story-.86f;
            float reveal = face-recess+.063f;
            bool doubleDoor = i==bays-1;
            Box(shop,"Painted timber surround",P(x,reveal,top*.5f),P(clear,.16f,top),frames);
            float doorX = x+(doubleDoor ? 0 : clear*.33f);
            float doorWidth = doubleDoor ? 1.58f : .86f;
            Box(shop,"Glazed entrance",P(doorX,reveal+.089f,1.2f),P(doorWidth,.04f,2.36f),deepGlass);
            Box(shop,"Brass pull",P(doorX+doorWidth*.26f,reveal+.139f,1.07f),P(.036f,.055f,.27f),brass);
            if(doubleDoor)
                Box(shop,"Double door meeting rail",P(doorX,reveal+.125f,1.19f),P(.045f,.042f,2.36f),frames);
            float displayWidth = clear - (doubleDoor ? 2.03f : 1.13f);
            float displayX = x-(doubleDoor ? 0 : .51f);
            if (!doubleDoor)
            {
                Box(shop,"Display glazing",P(displayX,reveal+.09f,1.41f),P(displayWidth,.036f,1.65f),i%2==0 ? warmGlass : deepGlass);
                Box(shop,"Display stall rail",P(displayX,reveal+.125f,1.04f),P(displayWidth,.05f,.065f),frames);
                Box(shop,"Display stall mullion",P(displayX,reveal+.123f,1.42f),P(.067f,.045f,1.65f),frames);
                Box(shop,"Paneled bulkhead",P(displayX,reveal+.108f,.33f),P(displayWidth,.06f,.45f),frames);
            }
            if(top>2.64f)
                Box(shop,"Transom lights",P(x,reveal+.09f,(top+2.44f)*.5f),P(clear-.18f,.038f,top-2.54f),deepGlass);
            Box(shop,"Fascia",P(x,face-.10f,story-.62f),P(clear,.18f,.46f),frames);
            var sign = Group("Tenant lettering",shop,P(x,face+.006f,story-.61f),180);
            Sign(sign,tenants[i],Vector3.zero,.31f);
            if(!workshop)
            {
                var awning = Box(shop,"Striped canvas awning",P(x,face+.60f,story-.91f),P(clear,1.36f,.075f),frames);
                awning.transform.localRotation=Quaternion.Euler(12,0,0);
                for(int stripe=0;stripe<5;stripe++)
                    Box(awning.transform,"Canvas stripe",new Vector3(-.4f+stripe*.2f,.53f,0),new Vector3(.085f,.05f,.995f),ivory);
            }
        }
    }

    static void DetailWallFace(Transform root, Material brickMaterial, Vector3 a, Vector3 b, float height)
    {
        var up = Vector3.up*height;
        var panel = Shape(root,"Masonry panel",new[]{a,b,b+up,a+up},new[]{0,1,2,0,2,3},brickMaterial);
        var mesh = panel.GetComponent<MeshFilter>().sharedMesh;
        float u = Vector3.Distance(a,b)/.92f, v = height/.64f;
        mesh.uv = new[]{Vector2.zero,new Vector2(u,0),new Vector2(u,v),new Vector2(0,v)};
        mesh.RecalculateTangents();
        EditorUtility.SetDirty(mesh);
    }

    static Material DetailBrickMaterial(bool workshop)
    {
        string tag = workshop ? "Buff" : "Red";
        string path = Assets + $"/Materials/Detail {tag} brick texture.asset";
        var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        if (!texture)
        {
            const int size=256, course=32, length=64;
            texture = new Texture2D(size,size,TextureFormat.RGBA32,true) {name=$"{tag} brick bond",anisoLevel=8};
            var colors = new Color32[size*size];
            var random = new System.Random(workshop ? 42 : 19);
            var brickColor = ColorHex(workshop ? "A97456" : "975B4E");
            var mortar = ColorHex(workshop ? "B19B83" : "A08A7B");
            for(int row=0;row<8;row++)
            {
                var shades = Enumerable.Range(0,4).Select(_=>.83f+(float)random.NextDouble()*.31f).ToArray();
                for(int y=0;y<course;y++) for(int x=0;x<size;x++)
                {
                    int staggered = (x+(row%2)*length/2)%size;
                    float speckle = .91f+(float)random.NextDouble()*.18f;
                    var color = y<3 || staggered%length<3 ? mortar*speckle : brickColor*(speckle*shades[staggered/length]);
                    color.a=1;
                    colors[(row*course+y)*size+x] = color;
                }
            }
            texture.SetPixels32(colors);
            texture.Apply(true);
            AssetDatabase.CreateAsset(texture,path);
        }
        var material = Mat($"Detail {tag} brick bond","FFFFFF");
        material.mainTexture = texture;
        EditorUtility.SetDirty(material);
        return material;
    }
}
