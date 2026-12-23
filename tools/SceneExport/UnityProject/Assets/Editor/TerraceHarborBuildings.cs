using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

public static partial class TerraceHarbor
{
    static void FinishDistrict()
    {
        var buildings = Group("New buildings · individually authored", district, Vector3.zero);
        Market(Group("01 · Copper market hall", buildings, P(-17,24,1.04f), -15));
        Library(Group("02 · Crescent reading room", buildings, P(22,40,1.04f), 33));
        Workshop(Group("03 · Clay studio", buildings, P(-23,47,1.04f), -34));
        Hotel(Group("04 · Stepped harbor inn", buildings, P(5,59,2.68f), 17));
        Lookout(Group("05 · Harbor belvedere", buildings, P(52,41,1.14f), 15));
        Beacon(Group("06 · Signal house", buildings, P(-38,71,2.2f), -23));
        PlantCourts(Group("Coastal gardens and Bundle furniture", district, Vector3.zero));
    }

    static void Beam(Transform parent, string name, Vector3 a, Vector3 b, float width, Material mat)
    {
        var direction = b - a;
        var beam = Box(parent, name, (a + b) * .5f, new Vector3(width, direction.magnitude, width), mat);
        beam.transform.localRotation = Quaternion.FromToRotation(Vector3.up, direction.normalized);
    }

    static void Panel(Transform parent, float x, float y, float z, float width, float height, Material mat)
    {
        Box(parent, "Recessed frame", P(x,z,y), P(width+.18f,.21f,height+.18f), trim);
        Box(parent, "Glazing", P(x,z-.13f,y), P(width,.085f,height), mat);
        Box(parent, "Central mullion", P(x,z-.19f,y), P(.064f,.060f,height), trim);
        Box(parent, "Transom", P(x,z-.19f,y + height*.24f), P(width,.060f,.062f), trim);
    }

    static void Sign(Transform parent, string text, Vector3 at, float size)
    {
        var label = Group("Sign · " + text, parent, at).gameObject.AddComponent<TextMesh>();
        label.text = text;
        label.anchor = TextAnchor.MiddleCenter;
        label.alignment = TextAlignment.Center;
        label.fontSize = 64;
        label.characterSize = size * .16f;
        label.color = ColorHex("F4E7D6");
    }

    static void Market(Transform root)
    {
        Box(root, "Covered arcade podium", P(0,0,.13f), P(18,12,.26f), curb);
        Box(root, "Market volume", P(0,1,2.75f), P(15,9.4f,5.5f), ivory);
        Box(root, "Timber arcade lintel", P(0,-5.1f,3.85f), P(16.3f,2.8f,.48f), timber);
        for (int i = -3; i <= 3; i++)
        {
            float x = i * 2.2f;
            Box(root, "Arcade column", P(x,-6.1f,2), P(.19f,.22f,3.6f), trim);
            Panel(root, x, 2, -3.75f, 1.76f, 2.86f, i % 2 == 0 ? glassLight : glass);
        }
        // Three east-facing clerestories, each set back and cut at a different pitch.
        for (int i = 0; i < 3; i++)
        {
            float x = -5.05f + i * 5.05f;
            float height = 6.6f + .55f * i;
            Box(root, "High clerestory", P(x+2.16f,1,height-.57f), P(.16f,9.65f,1.24f+.33f*i), glassLight);
            var roof = Box(root, "Folded copper roof", P(x,1,(height+5.52f)/2), P(5.28f,10.8f,.22f), copper);
            roof.transform.localRotation = Quaternion.Euler(0,0,Mathf.Atan2(height - 5.52f,5.02f)*Mathf.Rad2Deg);
            for (int seam = 0; seam <= 5; seam++)
                Beam(root,"Standing seam",P(x-2.51f,-4.25f+seam*2.07f,5.68f),P(x+2.51f,-4.25f+seam*2.07f,height+.16f),.06f,copper);
            for (int j=0;j<5;j++) Box(root,"Clerestory glazing bar",P(x+2.27f,-3.5f+j*2.2f,height-.66f),P(.13f,.06f,1.4f+.33f*i),trim);
        }
        Box(root,"Market signboard",P(0,-6.55f,3.9f),P(5,.09f,.67f),trim);
        Sign(root,"COPPER MARKET",P(0,-6.62f,3.9f),.46f);
    }

    static void Library(Transform root)
    {
        var ring = new Vector3[17];
        for (int i=0;i<ring.Length;i++)
        {
            float a = Mathf.Lerp(-56,56,i / 16f)*Mathf.Deg2Rad;
            ring[i] = P(8.3f*Mathf.Sin(a), 2.6f-8.3f*Mathf.Cos(a));
        }
        var outline = ring.Concat(new[] { P(6.7f,3.2f), P(3.2f,6.4f), P(-3.7f,6.4f), P(-7.2f,3.6f) }).ToArray();
        Terrace(root, "Curved canopy", outline, 6.3f, 5.94f, copper);
        Terrace(root, "Reading room podium", outline, .28f, 0, curb);
        for (int k=1;k<outline.Length+1;k++)
        {
            var a=outline[k-1]; var b=outline[k%outline.Length];
            var center=(a+b)*.5f;
            float angle=-Mathf.Atan2(b.z-a.z,b.x-a.x)*Mathf.Rad2Deg;
            var bay=Group("Radial bay",root,center,angle);
            float length=Vector3.Distance(a,b);
            Box(bay,"Glazed facade",P(0,0,3.13f),P(length+.02f,.16f,5.74f),k%5==0?glassLight:glass);
            Box(bay,"Face column",P(length/2,-.09f,3.13f),P(.10f,.17f,5.74f),trim);
            Box(bay,"Sunshade band",P(0,-.05f,3.02f),P(length+.024f,.5f,.25f),ivory);
            Box(bay,"Metal coping",P(0,0,5.94f),P(length+.03f,.38f,.16f),ivory);
        }
        Box(root,"Entrance alcove",P(0,-6.13f,1.69f),P(2.63f,1.3f,2.9f),trim);
        Box(root,"Entry glazing",P(0,-6.83f,1.63f),P(2.33f,.10f,2.4f),glassLight);
        Sign(root,"READING ROOM",P(0,-6.85f,2.93f),.33f);
    }

    static void Workshop(Transform root)
    {
        Box(root,"Brick studio",P(0,0,2.18f),P(10,7.6f,4.36f),brick);
        Box(root,"Loading porch",P(0,-4.65f,.10f),P(10.65f,2.2f,.20f),curb);
        for(int i=0;i<3;i++)
        {
            float x=-3.3f+i*3.3f;
            Panel(root,x,2.05f,-3.85f,2.45f,3.05f,i==1?glassLight:glass);
            Box(root,"Sandstone lintel",P(x,-3.98f,3.71f),P(2.68f,.29f,.26f),ivory);
        }
        foreach (float s in new[]{-1f,1f})
        {
            var roof=Box(root,"Clay gabled roof",P(0,s*2.11f,5.27f),P(10.8f,4.74f,.20f),clay);
            roof.transform.localRotation=Quaternion.Euler(s*24f,0,0);
            for (int i=-5;i<=5;i++) Beam(root,"Roof tile rib", P(i*.96f,0,6.35f),P(i*.96f,s*4.29f,4.47f),.055f,brick);
        }
        foreach(float x in new[]{-5.01f,5.01f}) Shape(root,"Brick gable",new[]{P(x,-3.8f,4.36f),P(x,3.8f,4.36f),P(x,0,6.25f)}, x>0?new[]{0,2,1}:new[]{0,1,2},brick);
        Box(root,"Kiln stack",P(-3.2f,1.9f,5.6f),P(.78f,.9f,2.95f),brick);
        Box(root,"Studio signboard",P(0,-4.04f,4.2f),P(4.6f,.16f,.54f),trim);
        Sign(root,"CLAY STUDIO",P(0,-4.14f,4.2f),.38f);
    }

    static void Hotel(Transform root)
    {
        for (int level=0;level<4;level++)
        {
            float width=15.4f-level*2.05f, depth=11.25f-level*1.6f;
            float x=level*.83f, z=level*.78f, floor=level*3.12f;
            Box(root,"Setback volume",P(x,z,floor+1.56f),P(width,depth,3.12f),level==0?teal:ivory);
            Box(root,"Wraparound limestone slab",P(x,z-.44f,floor+3.02f),P(width+.34f,depth+1.48f,.26f),curb);
            for (float bay=-width/2+1.13f;bay<width/2-.78f;bay += 2.03f)
                Panel(root,x+bay,floor+1.67f,z-depth/2-.05f,1.48f,2.04f,level==0?glassLight:glass);
            for (float side=-depth/2+1.2f;side<depth/2-.6f;side+=2.09f)
                Box(root,"Side window",P(x+width/2+.08f,z+side,floor+1.67f),P(.12f,1.49f,1.98f),glass);
            if(level==3) continue;
            float railZ=z-depth/2-.97f;
            Beam(root,"Balcony rail",P(x-width/2,railZ,floor+4.02f),P(x+width/2,railZ,floor+4.02f),.061f,trim);
            for(float pole=-width/2;pole<=width/2+.01f;pole+=width/8)
                Beam(root,"Balcony rail post",P(x+pole,railZ,floor+3.14f),P(x+pole,railZ,floor+4.02f),.049f,trim);
        }
        Box(root,"Inn signboard",P(0,-6.04f,2.81f),P(4.6f,.16f,.52f),trim);
        Sign(root,"HARBOR INN",P(0,-6.14f,2.81f),.35f);
    }

    static void Lookout(Transform root)
    {
        var outline=new[]{P(-4.2f,-4),P(4.7f,-4.3f),P(5.1f,2.3f),P(1,4.7f),P(-4.9f,2.5f)};
        Terrace(root,"Belvedere public deck",outline,.32f,0,timber);
        var roof=outline.Select((p,i) => P(p.x*1.12f,p.z*1.12f,4.1f+i*.37f)).ToArray();
        for(int i=0;i<roof.Length;i++)
        {
            Box(root,"Tapered pavilion column",P(outline[i].x*.92f,outline[i].z*.92f,roof[i].y/2),P(.24f,.24f,roof[i].y),trim);
            Beam(root,"Perimeter canopy edge",roof[i],roof[(i+1)%roof.Length],.16f,copper);
            Beam(root,"Roof rib",roof[i],P(-.9f,0,5.4f),.12f,timber);
        }
        Shape(root,"Folded pavilion canopy",roof.Concat(new[]{P(-.9f,0,5.4f)}).ToArray(),new[]{0,5,1,1,5,2,2,5,3,3,5,4,4,5,0,0,1,5,1,2,5,2,3,5,3,4,5,4,0,5},copper);
    }

    static void Beacon(Transform root)
    {
        Box(root,"Signal house limestone plinth",P(0,0,.37f),P(5.7f,6.2f,.74f),curb);
        Box(root,"Signal flagstone tower",P(0,.75f,4.35f),P(3.86f,3.78f,8.7f),ivory);
        Panel(root,0,5.78f,-1.19f,1.07f,3.25f,glass);
        Panel(root,0,1.73f,-1.19f,1.18f,2.42f,glassLight);
        Box(root,"View gallery cap",P(0,.75f,8.52f),P(4.73f,4.78f,.43f),curb);
        Box(root,"Glazed lantern",P(0,.75f,9.86f),P(3.68f,3.68f,2.28f),glassLight);
        for(int i=0;i<4;i++) Box(root,"Lantern corner upright",P(i%2==0?-1.87f:1.87f,i<2?-1.12f:2.62f,9.84f),P(.13f,.13f,2.29f),trim);
        Shape(root,"Copper lantern roof",new[]{P(-2.34f,-1.57f,11.08f),P(2.34f,-1.57f,11.08f),P(2.34f,3.07f,11.08f),P(-2.34f,3.07f,11.08f),P(0,.75f,12.68f)},new[]{0,4,1,1,4,2,2,4,3,3,4,0},copper);
    }

    static void PlantCourts(Transform group)
    {
        var donor = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/GameResourceCity/SakuraHarbor.prefab").transform;
        var parts = donor.GetComponentsInChildren<Transform>(true);
        var cherry = parts.FirstOrDefault(t => t.name.StartsWith("Reuse_") && (t.name.Contains("樱花") || t.name.Contains("SakuraTree")));
        var tree=parts.FirstOrDefault(t=>t.name.StartsWith("Reuse_主城_大树"));
        var bench=parts.FirstOrDefault(t=>t.name.StartsWith("Reuse_主城_长椅"));
        if(!tree || !bench) Debug.LogWarning("Some original streetscape donors were not found");
        foreach(var site in new[]{P(-13,50,2.68f),P(-4,53,2.68f),P(11,50,2.68f),P(23,55,2.68f),P(-12,65,2.68f),P(12,64,2.68f),P(-22,60,2.68f),P(18,34,1.04f),P(-11,35,1.04f)}) PlaceDonor(cherry?cherry:tree,group,site,site.x%2==0?5.6f:4.3f,site.x*11);
        foreach(var site in new[]{P(-10,40,1.04f),P(0,43,1.04f),P(8,40,1.04f),P(21,55,2.68f),P(53,48,1.14f),P(-26,31,1.04f)}) PlaceDonor(bench,group,site,1.06f,site.x*3);
        foreach(var site in new[]{P(-5,-8,.025f),P(3,13,.025f),P(30,27,-.1f),P(49,36,1.14f),P(-29,59,-.1f)}) StreetLamp(group,site,3.9f,0);
        // Open-air planting beds define the garden route without enclosing it.
        for(int i=0;i<3;i++)
        {
            var bed=Group("Garden island",group,P(-9+i*8,43+i%2*2,1.04f),-12+i*15);
            Terrace(bed,"Limestone planter",new[]{P(-2.7f,-1.1f),P(2.3f,-1.3f),P(2.9f,.3f),P(1.2f,1.42f),P(-2.5f,1.2f)},.36f,0,garden);
            for(int j=0;j<5;j++)
            {
                var shrub=GameObject.CreatePrimitive(PrimitiveType.Sphere);
                shrub.name="Low flowering shrub";
                shrub.transform.SetParent(bed,false);
                shrub.transform.localPosition=P(-1.9f+j*.9f,.28f*(j%2),.45f);
                shrub.transform.localScale=P(1.12f,.92f,.48f+j%2*.15f);
                UnityEngine.Object.DestroyImmediate(shrub.GetComponent<Collider>());
                shrub.GetComponent<Renderer>().sharedMaterial=(j+i)%3==0?Mat("Dusty rose flowers","C5859C"):garden;
            }
        }
    }

    static void StreetLamp(Transform parent, Vector3 at, float height, float yaw)
    {
        var lamp = Group("Street lamp", parent, at, yaw);
        Box(lamp, "Foot", P(0,0,.09f),P(.31f,.29f,.18f),trim);
        Beam(lamp,"Post",P(0,0,.18f),P(0,0,height),.11f,trim);
        Beam(lamp,"Bent arm",P(0,0,height),P(.77f,0,height+.16f),.088f,trim);
        Box(lamp,"Fixture",P(.75f,0,height+.09f),P(.44f,.26f,.14f),trim);
        Box(lamp,"Lens",P(.75f,0,height),P(.39f,.22f,.05f),ivory);
    }
    static void PlaceDonor(Transform donor, Transform parent, Vector3 position, float height, float yaw)
    {
        if(!donor) return;
        var copy=UnityEngine.Object.Instantiate(donor.gameObject,parent).transform;
        copy.name="Bundle prop · "+donor.name;
        copy.localRotation=Quaternion.Euler(0,yaw,0);
        copy.localPosition=Vector3.zero;
        var renderers=copy.GetComponentsInChildren<Renderer>();
        if(renderers.Length==0) { UnityEngine.Object.DestroyImmediate(copy.gameObject); return; }
        Bounds bounds=renderers[0].bounds;
        foreach(var r in renderers) bounds.Encapsulate(r.bounds);
        copy.localScale*=height/Mathf.Max(.001f,bounds.size.y);
        bounds=renderers[0].bounds;
        foreach(var r in renderers) bounds.Encapsulate(r.bounds);
        copy.position+=parent.TransformPoint(position)-new Vector3(bounds.center.x,bounds.min.y,bounds.center.z);
    }
}
