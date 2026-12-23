using System.Linq;
using UnityEditor;
using UnityEngine;

public static partial class TerraceHarbor
{
    static void ComposeReferenceFront()
    {
        Transform front = Group("Reference composition · shopfronts and Sakura slope", null, Vector3.zero);
        Transform park = Group("Sakura slope · across the double-yellow street", front, Vector3.zero);
        var soil = Mat("Park limestone wall", "8D9090");
        var path = Mat("Charcoal path stone", "636B70");
        var lawn = Mat("Sakura slope lawn", "6E9E4C");
        var planter = Mat("Weathered planter", "715249");
        var parkBase = new[]{P(-74.76f,-99),P(-88,-95),P(-108,-101),P(-129,-117),P(-135,-141),P(-123,-159),P(-112,-167),P(-96,-167),P(-83,-163.1f),P(-74.76f,-163.1f)};
        Terrace(park,"Park entrance and verge",parkBase,.226f,-3.7f,Mat("Park granite setts","9D9C90"));
        Terrace(park,"Rose garden upper lawn",new[]{P(-95,-103),P(-108,-106),P(-122,-117),P(-128,-136),P(-119,-150),P(-99,-157),P(-90,-153),P(-89,-139),P(-91,-130),P(-91.3f,-125),P(-91.3f,-119),P(-88,-117)},4.4f,.20f,lawn);
        Terrace(park,"Seaward slope garden",new[]{P(-107,-106),P(-121,-112),P(-130,-126),P(-132,-141),P(-125,-152),P(-119,-150),P(-128,-136),P(-122,-117)},2.12f,.20f,lawn);
        var grassWedges = new[]{P(-78,-108,.228f),P(-78,-118.7f,.228f),P(-89,-118.7f,4.4f),P(-92,-108,4.4f),P(-78,-125.3f,.228f),P(-91.3f,-125.3f,4.4f),P(-89,-139,4.4f),P(-78,-139,.228f),P(-90,-153,4.4f),P(-78,-153,.228f)};
        Shape(park,"Grass slopes framing stairs",grassWedges,new[]{0,1,2,0,2,3,4,6,5,4,7,6,7,8,6,7,9,8},lawn,true);
        Stair(park,"Sakura park main stair",P(-78,-122,.226f),5.1f,13.35f,4.174f,-90);
        Stair(park,"North garden stair",P(-81,-105.5f,.226f),4f,14.8f,4.174f,-90);
        Stair(park,"Seaward garden stair",P(-129.1f,-132,2.12f),3.1f,3.7f,2.28f,90);
        Box(park,"Upper landing",P(-93.08f,-122,4.326f),P(3.54f,5.1f,.18f),path).AddComponent<BoxCollider>();
        Box(park,"Sakura walk",P(-100.08f,-122,4.413f),P(12.65f,2.7f,.023f),path).AddComponent<BoxCollider>();
        Box(park,"Sakura walk",P(-106.5f,-132.7f,4.415f),P(2.7f,22.4f,.025f),path).AddComponent<BoxCollider>();
        foreach(float edge in new[]{-124.62f,-119.38f})
        {
            var lowerRail=P(-78,edge,1.19f);
            var upperRail=P(-91.35f,edge,5.36f);
            Beam(park,"Garden stair handrail",lowerRail,upperRail,.088f,trim);
            for(int i=0;i<=5;i++)
            {
                var head=Vector3.Lerp(lowerRail,upperRail,i/5f);
                Beam(park,"Handrail post",head-Vector3.up*1.04f,head,.075f,trim);
            }
        }
        Box(park,"Low seawall",P(-124,-135,2.55f),P(.4f,11,.86f),soil);
        ParkBillboard(park, P(-83.4f,-108.15f,.226f));
        Terrace(park,"North road and garden plaza connection",new[]{P(-75,-88),P(-60,-87),P(-37,-84),P(40,-83),P(54,-91),P(56,-101),P(54,-108),P(48,-99),P(-65,-99),P(-76,-108),P(-93,-104)},-.116f,-3.2f,lawn);
        Box(front,"Original block foundation",P(-10.5f,-147.2f,-1.91f),P(101.5f,91,3.6f),soil);
        Box(front,"West road foundation",P(-67.5f,-146.5f,-1.91f),P(15.4f,108,3.6f),soil);
        Box(front,"East road foundation",P(46.6f,-146.5f,-1.91f),P(14.4f,108,3.6f),soil);
        Box(front,"South road foundation",P(-10.6f,-198.2f,-1.91f),P(119,13.8f,3.6f),soil);
        Box(front,"Original plaza foundation",P(-5,-27,-1.93f),P(100,125,3.55f),soil);
        var donor = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/GameResourceCity/SakuraHarbor.prefab").transform.GetComponentsInChildren<Transform>(true);
        var cherry = donor.FirstOrDefault(t => t.name.StartsWith("Reuse_") && (t.name.Contains("樱花") || t.name.Contains("SakuraTree")));
        var green = donor.LastOrDefault(t=>t.name.StartsWith("Reuse_主城_大树_a_2"));
        var bench = donor.FirstOrDefault(t=>t.name.StartsWith("Reuse_主城_长椅"));
        foreach(var tree in new[]{P(-97,-112,12.1f),P(-109,-116,11.4f),P(-116,-124,10.5f),P(-94,-132,12.8f),P(-106,-140,11.8f),P(-117,-143,12.8f),P(-97,-149,10.8f)})
            PlaceDonor(cherry ? cherry : donor.FirstOrDefault(t=>t.name.StartsWith("Reuse_主城_大树") && t != green),park,P(tree.x,tree.z,4.4f),tree.y,tree.x*13);
        foreach(var tree in new[]{P(-58,-104.5f,7.1f),P(-14,-106,8.0f),P(-55,-138,10.2f),P(-80,-151,12.4f),P(-52,-159,13.0f),P(-57,-178,12.0f),P(7,-170,12.0f)})
            PlaceDonor(green,front,P(tree.x,tree.z,tree.x < -74 ? .226f : -.029f),tree.y,tree.x*7);
        foreach(var point in new[]{P(-62,-112,-.029f),P(-62,-130,-.029f),P(-62,-154,-.029f),P(-77,-111,.225f),P(-77,-135,.225f),P(-77,-153,.225f),P(-106,-128,4.4f)})
            StreetLamp(front,point,4.35f,point.x < -70 ? 0 : 180);
        foreach(var point in new[]{P(-59,-115,-.029f),P(-59,-124,-.029f),P(-99,-128,4.4f),P(-103,-144,4.4f),P(-80,-150,.226f)})
            PlaceDonor(bench,front,point,1.15f,-90);
        var flowerpot = donor.FirstOrDefault(t => t.name.StartsWith("Reuse_主城_木花盆_02"));
        for (int i=0;i<5;i++)
        {
            var at = P(-53+i*10.85f,-105.0f,-.028f);
            if(flowerpot) PlaceDonor(flowerpot,front,at,.73f,0);
            else Box(front,"Shopfront planter",at+Vector3.up*.24f,P(3.5f,1.1f,.48f),planter);
        }
        Box(front,"Red shopfront kiosk",P(-50.9f,-121,1.14f),P(1.1f,1.0f,2.35f),Mat("Kiosk lacquer","A83844"));
        Box(front,"Kiosk inset",P(-50.9f,-120.47f,1.49f),P(.58f,.075f,1.03f),glassLight);
        Box(front,"Kiosk cap",P(-50.9f,-121,2.34f),P(1.24f,1.13f,.14f),ivory);
        SetShopPaving();
        ComposeSkyline(Group("Rear streets and skyline",front,Vector3.zero));
    }

    static void ParkBillboard(Transform park, Vector3 position)
    {
        var frame=Group("Sakura festival billboard",park,position,-136);
        var pink=Mat("Festival blush","BF648D");
        var ink=Mat("Festival mulberry","64304C");
        var blush=Mat("Festival pale blossom","FFC5D0");
        var petal=Mat("Festival petal","F58BAB");
        foreach(float x in new[]{-4.65f,4.65f})
            Box(frame,"Steel stanchion",P(x,0,1.62f),P(.19f,.27f,3.24f),trim);
        Box(frame,"Framed sign",P(0,0,4.63f),P(11.05f,.35f,4.25f),ink);
        Box(frame,"Painted panel",P(0,-.197f,4.63f),P(10.72f,.055f,3.94f),pink);
        Box(frame,"Lettering field",P(-1.1f,-.24f,4.6f),P(7.8f,.038f,2.04f),ink);
        Sign(frame,"SAKURA FESTIVAL",P(-1.1f,-.28f,4.89f),1.07f);
        Sign(frame,"H A R B O R   G A R D E N S",P(-1.1f,-.28f,4.2f),.36f);
        foreach(var point in new[]{P(3.91f,-.25f,5.52f),P(4.5f,-.25f,3.84f),P(-4.42f,-.25f,5.91f),P(-4.72f,-.25f,3.25f)})
        {
            for(int i=0;i<5;i++)
            {
                float angle=i*Mathf.PI*2/5;
                Ellipse(frame,"Painted petal",point+P(Mathf.Cos(angle)*.43f,0,Mathf.Sin(angle)*.43f),P(.57f,.047f,.61f),i%2==0?blush:petal);
            }
            Ellipse(frame,"Flower centre",point+P(0,-.03f,0),P(.24f,.07f,.24f),ivory);
        }
    }

    static void Ellipse(Transform parent, string name, Vector3 at, Vector3 scale, Material material)
    {
        var item=GameObject.CreatePrimitive(PrimitiveType.Sphere);
        item.name=name;
        item.transform.SetParent(parent,false);
        item.transform.localPosition=at;
        item.transform.localScale=scale;
        item.GetComponent<MeshRenderer>().sharedMaterial=material;
        Object.DestroyImmediate(item.GetComponent<Collider>());
    }

    static void SetShopPaving()
    {
        var shopRoot = GameObject.Find("Original BLOOM and adjoining shop row");
        var floors = shopRoot.GetComponentsInChildren<MeshRenderer>().Where(r=>r.name=="Home_BackGround_Floor").ToArray();
        if (floors.Length == 0) return;
        for (int i=1;i<floors.Length;i++) Object.DestroyImmediate(floors[i].gameObject);
        var floor = floors[0];
        var original = floor.GetComponent<MeshFilter>().sharedMesh;
        var mesh = Object.Instantiate(original);
        mesh.name = "Original shop paving with meter UVs";
        mesh.uv = mesh.vertices.Select(vertex => {
            var p = floor.transform.TransformPoint(vertex);
            return new Vector2(p.x*.48f,p.z*.48f);
        }).ToArray();
        string path = Assets + "/Meshes/ShopPaving.asset";
        var saved = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (saved)
        {
            EditorUtility.CopySerialized(mesh,saved);
            EditorUtility.SetDirty(saved);
            Object.DestroyImmediate(mesh);
        }
        else
        {
            AssetDatabase.CreateAsset(mesh,path);
            saved = mesh;
        }
        floor.GetComponent<MeshFilter>().sharedMesh = saved;
        floor.GetComponent<MeshCollider>().sharedMesh = saved;
        const int resolution=128;
        var texturePath=Assets+"/Materials/ShopPaving.asset";
        var tex=AssetDatabase.LoadAssetAtPath<Texture2D>(texturePath);
        if (!tex)
        {
            tex=new Texture2D(resolution,resolution,TextureFormat.RGB24,true) { name="Staggered granite setts", wrapMode=TextureWrapMode.Repeat };
            var pixels=new Color32[resolution*resolution];
            var random=new System.Random(49);
            for (int z=0;z<resolution;z++) for (int x=0;x<resolution;x++)
            {
                int row=z/32, col=(x+row%2*21)%128/32;
                int variation=(col*17+row*29+col*row*11)%21;
                int value = z%32==0 || (x+row%2*21)%32==0 ? 102 : 147+variation+random.Next(-7,8);
                pixels[z*resolution+x]=new Color32((byte)(value+4),(byte)(value+3),(byte)value,255);
            }
            tex.SetPixels32(pixels);
            tex.Apply(true);
            AssetDatabase.CreateAsset(tex,texturePath);
        }
        var mat=Mat("Shopfront granite setts","FFFFFF",.07f);
        mat.mainTexture=tex;
        floor.sharedMaterial=mat;
    }

    static void ComposeSkyline(Transform root)
    {
        var dusty = Mat("City sandstone","B39D8B");
        var haze = Mat("City chalk render","B9C5C9");
        var slate = Mat("City glazed blue","58768C",.32f);
        Terrace(root,"Rear urban block",new[]{P(37,-166),P(51,-165),P(69,-179),P(71,-218),P(56,-234),P(24,-237),P(-55,-231),P(-59,-212),P(-57,-172)},-.04f,-4.0f,pavers);
        var blocks = new[]{
            new Vector4(7,-169,15,38), new Vector4(31,-178,11,31), new Vector4(-28,-158,13,27),
            new Vector4(-10,-186,13,43), new Vector4(30,-212,20,51), new Vector4(3,-217,13,58),
            new Vector4(-37,-218,12,65), new Vector4(-44,-186,10,21), new Vector4(48,-227,14,41),
            new Vector4(-55,-224,7,31), new Vector4(-29,-202,16,18)
        };
        for (int i=0;i<blocks.Length;i++)
        {
            var spec=blocks[i];
            var building=Group($"Skyline {i+1:D2}",root,P(spec.x,spec.y),i%3==0?-6:0);
            float w=spec.z, d=10+i%4*1.75f, h=spec.w;
            var wall=i%3==0?dusty:haze;
            Box(building,"Main mass",P(0,0,h*.5f),P(w,d,h),wall);
            Box(building,"Service penthouse",P(w*.14f,d*.08f,h+1.2f),P(w*.45f,d*.64f,2.4f),wall);
            if(i==2 || i==6) Box(building,"Vertical glazing",P(-w*.26f,d*.5f+.055f,h*.55f),P(w*.28f,.12f,h*.74f),slate);
            float bay=w/(i%3+3);
            for (float level=4+i%2;level<h-1.3f;level+=3.1f)
            {
                if(i==4 || i==6) Box(building,"Ribbon window",P(0,d/2+.065f,level),P(w*.92f,.11f,1.75f),slate);
                else for (float x=-w/2+bay*.5f;x<w/2;x+=bay)
                    Box(building,"Street-facing glazing",P(x,d/2+.035f,level),P(bay*.72f,.08f,1.42f+ .25f*(i%2)),slate);
                if (i%3==2)
                    Box(building,"Wraparound ribbon window",P(-w/2-.035f,0,level),P(.08f,d*.85f,1.7f),slate);
            }
        }
    }
}
