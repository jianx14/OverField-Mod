using UnityEngine;

public static partial class TerraceHarbor
{
    static void BuildUptownBlocks(Transform root)
    {
        var blocks = Group("Uptown buildings",root,Vector3.zero);
        var russet = Mat("Uptown red brick","98594C");
        var buff = Mat("Uptown buff brick","AA765C");
        var linen = Mat("Uptown pale concrete","DAD5C7");
        var lead = Mat("Uptown zinc roof","536268");
        var aqua = Mat("Uptown glass spandrel","78949B",.25f);

        var corner = BlockLot(blocks,"01 · Market Hall",-43,-218,-12,23,18,.12f);
        Wing(corner,"Market hall",0,0,21,15,3,russet,4.1f,4);
        Wing(corner,"Side entrance",11,-2,7,10,1,buff,3.8f,2);
        Gable(corner,21.7f,15.7f,12.3f,3.2f,lead);
        Box(corner,"Market canopy",P(0,8.02f,3.48f),P(19.8f,2.6f,.25f),lead);
        UptownSign(corner,"HARBOR MARKET",P(0,7.76f,10.1f),.75f);

        var workshop = BlockLot(blocks,"02 · Quay Workshops",-88,-234,52,17,17,.25f);
        Wing(workshop,"Brick workshop",0,0,14,14,2,buff,3.45f,3);
        Gable(workshop,14.65f,14.55f,6.9f,2.4f,lead);
        Box(workshop,"Loading awning",P(0,7.55f,3.5f),P(12.7f,2.55f,.23f),lead);
        UptownSign(workshop,"QUAY WORKS",P(0,7.24f,5.98f),.56f);

        var library = BlockLot(blocks,"03 · Pier Library",-42,-250,-70,17,18,.72f);
        Wing(library,"Reading hall",1.5f,-1,13.5f,14.6f,3,linen,3.75f,4,true);
        Wing(library,"Entry pavilion",-6.2f,2,4.3f,11,1,uptownStone,3.65f,1,true);
        Box(library,"Floating roof",P(.6f,-.75f,11.59f),P(17,16,.43f),lead);

        var houses = BlockLot(blocks,"04 · Riverbend Apartments",-87,-270,62,24,17,1.3f);
        Wing(houses,"Corner apartments",-6.1f,0,11.2f,14,5,russet,3.14f,3);
        Wing(houses,"Courtyard apartments",5.5f,-1.9f,10.9f,12,4,buff,3.14f,3);
        for(int floor=1;floor<=4;floor++)
        {
            float y=floor*3.14f+.09f;
            Box(houses,"Cantilever balcony",P(-5.9f,7.32f,y),P(8.4f,1.3f,.21f),uptownStone);
            Box(houses,"Balcony railing",P(-5.9f,7.96f,y+.55f),P(8.48f,.12f,.82f),aqua);
        }

        var terraces = BlockLot(blocks,"05 · Stepside Hotel",-35,-289,-74,19,18,2.18f);
        Wing(terraces,"Hotel lobby and lower floors",0,0,16,15,4,linen,3.36f,4,true);
        Wing(terraces,"Upper hotel wing",-.9f,-2,12.4f,9.8f,4,uptownStone,3.19f,3);
        Box(terraces,"Roof terrace canopy",P(4,3.77f,14.7f),P(5.6f,3.3f,.22f),lead);
        Box(terraces,"Roof terrace planter",P(0,6.66f,13.81f),P(11.5f,.67f,.65f),uptownLawn);

        var office = BlockLot(blocks,"06 · Exchange Tower",-93,-309,38,19,18,2.76f);
        Wing(office,"Exchange podium",0,0,17,16,3,uptownStone,3.92f,4,true);
        Wing(office,"Exchange tower",.8f,-1.4f,11.2f,10.7f,9,linen,3.25f,4,true);
        Box(office,"Glazed lift core",P(4.8f,-3.4f,23.9f),P(6.4f,5.6f,24.3f),aqua);
        Box(office,"Roof crown",P(.8f,-1.1f,42.14f),P(9.4f,8.55f,1.15f),lead);

        var court = BlockLot(blocks,"07 · Civic Court",-24,-332,-15,20,14,3.55f);
        Wing(court,"Main civic wing",0,0,19,12,4,linen,3.7f,5);
        Box(court,"Ceremonial entrance canopy",P(0,6.5f,4.22f),P(10.2f,2.45f,.26f),uptownStone);
        for (int column=-2;column<=2;column++)
            Box(court,"Sandstone pier",P(column*2.1f,7.13f,2.14f),P(.43f,.46f,4.28f),uptownStone);

        var ridge = BlockLot(blocks,"08 · Ridgeline House",-105,-349,13,19,19,3.88f);
        Wing(ridge,"Lower limestone volume",0,0,17,16,6,uptownStone,3.63f,4);
        Wing(ridge,"Upper setback",-1.8f,-1.6f,11,11,6,linen,3.31f,3,true);
        Wing(ridge,"Roof pavilion",-3,-3,6.5f,6.2f,1,lead,2.34f,2,true);

        var station = BlockLot(blocks,"09 · South Station",-75,-390,0,26,10,4.24f);
        Wing(station,"Station hall",0,0,23.5f,8.6f,2,russet,4.5f,5);
        Gable(station,24.2f,9.45f,9,3.35f,lead);
        Wing(station,"Station clock tower",9.35f,-.25f,5.0f,6.1f,4,uptownStone,3.85f,1);
        Box(station,"Station canopy",P(-1,4.89f,4.03f),P(19,2.55f,.28f),lead);
        UptownSign(station,"SOUTH STATION",P(-2,4.58f,7.58f),.83f);

        var town = BlockLot(blocks,"10 · Brick Printworks",-21,-182,4,21,15,.04f);
        Wing(town,"Brick printworks",0,0,18,12.15f,4,russet,3.5f,5);
        Box(town,"Brick chimney",P(7.1f,-3.9f,9.2f),P(1.55f,1.65f,18.4f),buff);
        Box(town,"Parapet coping",P(0,6.04f,14.1f),P(18.28f,.38f,.4f),uptownStone);

        var residence = BlockLot(blocks,"11 · Atelier Lofts",16,-180,-9,23,15,.04f);
        Wing(residence,"Loft base",0,0,21,13.4f,3,buff,3.65f,5);
        Wing(residence,"Loft setback",4,-1.2f,11.9f,10.4f,4,linen,3.35f,3);

        var tower = BlockLot(blocks,"12 · Foundry Offices",-10,-230,5,22,16,.49f);
        Wing(tower,"Foundry offices podium",0,0,20,14,4,buff,3.45f,5);
        Wing(tower,"Vertical office tower",-1,-1,13.2f,11.1f,10,linen,3.25f,4,true);

        var glassTower = BlockLot(blocks,"13 · Basin House",31,-253,-14,23,18,.8f);
        Wing(glassTower,"Glazed office base",0,0,20,16,4,uptownStone,3.65f,5);
        Wing(glassTower,"Glazed middle block",1,-1.1f,14,13,7,aqua,3.48f,4,true);
        Wing(glassTower,"Crown setback",.5f,-.8f,10,10,4,linen,3.22f,3,true);

        var museum = BlockLot(blocks,"14 · Sandstone Museum",4,-289,-8,25,18,1.82f);
        Wing(museum,"Main gallery",-2,0,18,14,3,uptownStone,4.22f,4);
        Wing(museum,"Corner skylight wing",8,-2.2f,7.75f,12,4,linen,3.85f,2,true);
        Box(museum,"Gallery roof monitor",P(-2,-1,13.65f),P(15,4,1.75f),lead);

        AddUptownPlanting(root);
    }

    static void UptownSign(Transform building, string text, Vector3 position, float size)
    {
        Box(building,"Painted signboard",position-Vector3.forward*.055f,P(text.Length*size*.43f,.09f,size*1.15f),trim);
        var outward = Group("Street-facing sign",building,position,180);
        Sign(outward,text,Vector3.zero,size);
    }

    static Transform BlockLot(Transform root, string name, float x, float z, float rotation, float width, float depth, float deck)
    {
        var lot = Group(name,root,P(x,z,deck),rotation);
        const float ground = -.145f;
        Box(lot,"Paved building lot",P(0,0,(ground-deck)*.5f),P(width,depth,deck-ground),uptownWalk).AddComponent<BoxCollider>();
        return lot;
    }

    // Floors start above the highest solid volume already placed under a setback wing.
    static void Wing(Transform building, string name, float x, float z, float width, float depth, int floors, Material walls, float pitch, int bays, bool ribbons = false)
    {
        var wing = Group(name,building,P(x,z));
        float baseHeight = 0;
        foreach (Transform prior in building)
        {
            var mass = prior.Find("Facade mass");
            if (!mass) continue;
            float overlapX = (width+mass.localScale.x)/2-Mathf.Abs(prior.localPosition.x-x);
            float overlapZ = (depth+mass.localScale.z)/2-Mathf.Abs(prior.localPosition.z-z);
            if (overlapX > 1.25f && overlapZ > 1.25f && width+1.5f < mass.localScale.x && depth+1f < mass.localScale.z &&
                Mathf.Abs(prior.localPosition.x-x)+width/2 <= mass.localScale.x/2 &&
                Mathf.Abs(prior.localPosition.z-z)+depth/2 <= mass.localScale.z/2)
                baseHeight = Mathf.Max(baseHeight, mass.localPosition.y+mass.localScale.y*.5f);
        }
        float height = floors*pitch;
        Box(wing,"Facade mass",P(0,0,baseHeight+height/2),P(width,depth,height),walls);
        Box(wing,"Roof coping",P(0,0,baseHeight+height),P(width+.23f,depth+.23f,.26f),uptownStone);
        float bay=width/bays;
        for (int i=0;i<floors;i++)
        {
            float y=baseHeight+(i+.55f)*pitch;
            foreach (float face in new[]{-1f,1f})
            {
                if (ribbons)
                {
                    Box(wing,"Ribbon window",P(0,face*(depth/2+.052f),y),P(width*.86f,.105f,pitch*.59f),uptownGlazing);
                    for (int n=1;n<bays;n++)
                        Box(wing,"Ribbon mullion",P(-width*.5f+n*bay,face*(depth/2+.112f),y),P(.11f,.12f,pitch*.59f),trim);
                }
                else for(int n=0;n<bays;n++)
                {
                    float center=-width/2+(n+.5f)*bay;
                    Box(wing,"Recessed opening",P(center,face*(depth/2+.027f),y),P(bay*.69f,.05f,pitch*.7f),trim);
                    Box(wing,"Window glazing",P(center,face*(depth/2+.059f),y),P(bay*.57f,.065f,pitch*.58f),uptownGlazing);
                    Box(wing,"Window sill",P(center,face*(depth/2+.125f),y-pitch*.36f),P(bay*.77f,.28f,.12f),uptownStone);
                }
                float sideX=face*(width/2+.042f);
                Box(wing,"Side glazing",P(sideX,-depth*.23f,y),P(.11f,depth*.24f,pitch*.55f),uptownGlazing);
                Box(wing,"Side glazing",P(sideX,depth*.23f,y),P(.11f,depth*.24f,pitch*.55f),uptownGlazing);
            }
        }
        if (baseHeight == 0)
            Box(wing,"Entrance doors",P(0,depth/2+.105f,1.24f),P(Mathf.Min(width*.43f,2.7f),.16f,2.48f),trim);
    }

    static void Gable(Transform root, float width, float depth, float eave, float rise, Material material)
    {
        float x=width/2, z=depth/2;
        Shape(root,"Pitched roof",new[]{P(-x,-z,eave),P(0,-z,eave+rise),P(x,-z,eave),P(-x,z,eave),P(0,z,eave+rise),P(x,z,eave)},
            new[]{0,3,1,1,3,4,1,4,2,2,4,5,0,1,2,3,5,4},material);
    }

    static void AddUptownPlanting(Transform root)
    {
        var park = Group("Promenade trees and raised planters",root,Vector3.zero);
        Material trunk = Mat("Uptown tree bark","72604D");
        Material leaf = Mat("Uptown foliage","64874C");
        Material lightLeaf = Mat("Uptown sunlit foliage","789D55");
        foreach (var at in new[]{P(-80,-215,.1f),P(-81,-225,.18f),P(-79,-246,.72f),P(-79,-261,1.4f),P(-73,-281,2.1f),
            P(-67,-299,2.9f),P(-86,-328,3.9f),P(-91,-360,4.2f),P(-86,-376,4.24f),P(-64,-380,4.24f),
            P(-46,-355,3.7f),P(-38,-362,3.7f),P(-26,-369,3.7f),P(-41,-210,.05f),P(-39,-227,.18f),P(-22,-223,.28f),P(-18,-316,.08f)})
        {
            var tree = Group("Street tree",park,at);
            Box(tree,"Raised planter",P(0,0,.16f),P(2,2,.32f),uptownStone);
            Box(tree,"Tree trunk",P(0,0,1.71f),P(.19f,.17f,2.9f),trunk);
            for(int i=0;i<4;i++)
            {
                float angle=i*1.72f;
                var canopy=GameObject.CreatePrimitive(PrimitiveType.Sphere);
                canopy.name="Canopy";
                canopy.transform.SetParent(tree,false);
                canopy.transform.localPosition=P(Mathf.Cos(angle)*.73f,Mathf.Sin(angle)*.68f,3.1f+.48f*(i%2));
                canopy.transform.localScale=P(1.76f,1.82f,2.2f);
                canopy.GetComponent<Renderer>().sharedMaterial=i%2==0?leaf:lightLeaf;
                UnityEngine.Object.DestroyImmediate(canopy.GetComponent<Collider>());
            }
        }
    }
}
