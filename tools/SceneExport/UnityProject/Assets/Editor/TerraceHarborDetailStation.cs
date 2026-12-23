using UnityEngine;

public static partial class TerraceHarbor
{
    sealed class SouthStationPalette
    {
        public readonly Material Iron = Mat("Detail station painted iron", "213D40", .28f);
        public readonly Material Zinc = Mat("Detail station rolled zinc", "4B686A", .28f);
        public readonly Material Brass = Mat("Detail station weathered brass", "A98550", .42f);
        public readonly Material Cream = Mat("Detail station enamel ivory", "F2E5C7", .18f);
        public readonly Material Ink = Mat("Detail station clock hands", "272826");
        public readonly Material Stone = Mat("Detail station dressed limestone", "C8BCA2");
        public readonly Material Brick = Mat("Detail station brick headers", "82473C");
        public readonly Material Clinker = Mat("Detail station clinker headers", "AA6650");
        public readonly Material Glass = Mat("Detail station door glazing", "56747C", .42f);
        public readonly Material Wood = Mat("Detail station slatted oak", "996747", .21f);
        public readonly Material Setts = Mat("Detail station basalt setts", "706E65");
        public readonly Material PaleSetts = Mat("Detail station mixed granite setts", "908A7B");
        public readonly Material Recess = Mat("Detail station rail grooves", "4B4740");
        public readonly Material Steel = Mat("Detail station worn rail heads", "AFA9A0", .46f);
    }

    static void DetailSouthStation(Transform details, Transform station)
    {
        var palette = new SouthStationPalette();
        var root = Group("South Station · clock, canopy and harbor railway", details, Vector3.zero);
        var facade = Group("Station architecture", root, Vector3.zero);
        facade.SetPositionAndRotation(station.position, station.rotation);
        DetailSouthStationClock(facade, palette);
        DetailSouthStationCanopy(facade, palette);
        DetailSouthStationEntrance(facade, palette);
        DetailSouthStationForecourt(root, palette);
    }

    static void DetailSouthStationClock(Transform facade, SouthStationPalette palette)
    {
        // The clock case covers the upper north window and its projecting sill.
        var clock = Group("North dial · 10:10", facade, P(9.35f, 3.02f, 13.59f));
        Box(clock, "Clock case limestone surround", Vector3.zero, P(4.04f, .28f, 3.04f), palette.Stone);
        Box(clock, "Head drip molding", P(0, .015f, 1.55f), P(4.24f, .35f, .13f), palette.Stone);
        Box(clock, "Sill drip molding", P(0, .04f, -1.55f), P(4.20f, .30f, .16f), palette.Stone);
        SouthStationDisc(clock, "Cast clock bezel", P(0, .196f), 2.51f, .19f, palette.Iron);
        SouthStationDisc(clock, "Brass chapter ring", P(0, .297f), 2.33f, .045f, palette.Brass);
        SouthStationDisc(clock, "Porcelain dial", P(0, .329f), 2.18f, .028f, palette.Cream);
        for (int hour = 0; hour < 12; hour++)
        {
            var direction = SouthStationClockDirection(hour * 30f);
            bool quarter = hour % 3 == 0;
            Beam(clock, "Hour index", P(0, .352f) + (quarter ? .83f : .91f) * direction,
                P(0, .352f) + 1.018f * direction, quarter ? .067f : .035f, palette.Ink);
        }
        var hourHand = SouthStationClockDirection(305f);
        var minuteHand = SouthStationClockDirection(60f);
        Beam(clock, "Hour hand", P(0, .402f) - .14f * hourHand, P(0, .402f) + .63f * hourHand, .102f, palette.Ink);
        Beam(clock, "Minute hand", P(0, .445f) - .19f * minuteHand, P(0, .445f) + .91f * minuteHand, .058f, palette.Ink);
        SouthStationDisc(clock, "Clock hand hub", P(0, .485f), .18f, .09f, palette.Brass);

        Box(facade, "Tower cap edging", P(9.35f, -.25f, 15.58f), P(5.27f, 6.37f, .19f), palette.Iron);
        Box(facade, "Recessed metal coping", P(9.35f, -.25f, 15.73f), P(4.87f, 5.97f, .15f), palette.Zinc);
    }

    static Vector3 SouthStationClockDirection(float degrees)
    {
        float angle = degrees * Mathf.Deg2Rad;
        return new Vector3(-Mathf.Sin(angle), Mathf.Cos(angle), 0);
    }

    static void SouthStationDisc(Transform parent, string name, Vector3 center, float diameter, float depth, Material material)
    {
        var disc = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        disc.name = name;
        disc.transform.SetParent(parent, false);
        disc.transform.localPosition = center;
        disc.transform.localRotation = Quaternion.Euler(90f, 0, 0);
        disc.transform.localScale = new Vector3(diameter, depth * .5f, diameter);
        disc.GetComponent<Renderer>().sharedMaterial = material;
        UnityEngine.Object.DestroyImmediate(disc.GetComponent<Collider>());
    }

    static void DetailSouthStationCanopy(Transform facade, SouthStationPalette palette)
    {
        var canopy = Group("Covered station entrance", facade, Vector3.zero);
        Box(canopy, "Painted canopy fascia", P(-1f, 6.174f, 3.961f), P(19.12f, .127f, .32f), palette.Iron);
        Box(canopy, "Rolled drip edge", P(-1f, 6.227f, 4.118f), P(19.19f, .095f, .06f), palette.Zinc);
        Box(canopy, "Inset fascia rule", P(-1f, 6.245f, 3.874f), P(18.8f, .02f, .042f), palette.Brass);
        Box(canopy, "Soffit lining", P(-1f, 5.198f, 3.858f), P(18.94f, 1.789f, .066f), palette.Wood);
        for (int n = 0; n <= 24; n++)
        {
            float x = -10.22f + .773f * n;
            Box(canopy, "Standing seam rib", P(x, 5.20f, 4.185f), P(.045f, 1.89f, .046f), palette.Zinc);
        }

        foreach (float x in new[] { -10.04f, -6.43f, -2.66f, 2.66f, 6.42f, 8.03f })
        {
            const float postZ = 5.87f;
            Box(canopy, "Sandstone post foot", P(x, postZ, .07f), P(.43f, .43f, .208f), palette.Stone);
            Box(canopy, "Riveted post shoe", P(x, postZ, .24f), P(.25f, .25f, .15f), palette.Iron);
            Box(canopy, "Iron canopy column", P(x, postZ, 1.99f), P(.137f, .145f, 3.49f), palette.Iron);
            Box(canopy, "Column capital", P(x, postZ, 3.71f), P(.23f, .24f, .19f), palette.Iron);
            Box(canopy, "Transverse canopy beam", P(x, 5.17f, 3.78f), P(.16f, 1.77f, .14f), palette.Iron);
            Beam(canopy, "Raking canopy bracket", P(x, postZ, 3.17f), P(x, 5.23f, 3.75f), .085f, palette.Iron);
        }

        Box(canopy, "Entrance paving apron", P(-1f, 5.60f, -.024f), P(19.10f, 1.59f, .035f), palette.Stone);
        for (int i = -4; i <= 4; i++)
            Box(canopy, "Textured threshold paver", P(i * .482f, 6.265f, -.003f), P(.468f, .235f, .012f), palette.PaleSetts);

        foreach (float x in new[] { -8.45f, -4.55f, 0f, 4.62f })
        {
            Box(canopy, "Lantern suspension", P(x, 5.17f, 3.68f), P(.055f, .055f, .32f), palette.Iron);
            Box(canopy, "Lantern roof", P(x, 5.17f, 3.51f), P(.34f, .29f, .086f), palette.Iron);
            Box(canopy, "Lantern glass", P(x, 5.17f, 3.35f), P(.229f, .188f, .25f), palette.Cream);
            Box(canopy, "Lantern base", P(x, 5.17f, 3.2f), P(.29f, .24f, .059f), palette.Iron);
        }
        SouthStationLabel(canopy, "TICKETS & PLATFORMS", P(0, 6.258f, 3.991f), .205f);
    }

    static void DetailSouthStationEntrance(Transform facade, SouthStationPalette palette)
    {
        var entrance = Group("Station entrance and upper sash windows", facade, Vector3.zero);
        Box(entrance, "Door surround", P(0, 4.453f, 1.31f), P(3.11f, .23f, 2.62f), palette.Stone);
        Box(entrance, "Double door frame", P(0, 4.596f, 1.288f), P(2.72f, .12f, 2.576f), palette.Iron);
        foreach (float x in new[] { -.66f, .66f })
        {
            Box(entrance, "Glazed entrance leaf", P(x, 4.663f, 1.55f), P(1.21f, .048f, 1.83f), palette.Glass);
            Box(entrance, "Door kick plate", P(x, 4.641f, .31f), P(1.18f, .056f, .26f), palette.Brass);
            Box(entrance, "Door cross rail", P(x, 4.704f, 1.18f), P(1.24f, .054f, .083f), palette.Iron);
        }
        foreach (float x in new[] { -.148f, .148f })
            Box(entrance, "Brass pull handle", P(x, 4.755f, 1.10f), P(.052f, .12f, .35f), palette.Brass);

        foreach (float x in new[] { -9.4f, -4.7f, 0f, 4.7f, 9.4f })
        {
            Box(entrance, "Upper sash mullion", P(x, 4.409f, 6.966f), P(.068f, .065f, 2.63f), palette.Iron);
            Box(entrance, "Upper sash transom", P(x, 4.41f, 7.46f), P(2.686f, .067f, .075f), palette.Iron);
            for (int part = -4; part <= 4; part++)
            {
                float offset = .37f * part;
                var header = Box(entrance, "Segmental brick lintel", P(x + offset, 4.36f, 8.759f - .117f * offset * offset),
                    P(.372f, .19f, .208f), part % 3 == 0 ? palette.Clinker : palette.Brick);
                header.transform.localRotation = Quaternion.Euler(0, 0, Mathf.Atan(-.234f * offset) * Mathf.Rad2Deg);
            }
        }

        Box(entrance, "Timetable frame", P(-4.64f, 4.51f, 1.64f), P(1.24f, .13f, 1.37f), palette.Iron);
        Box(entrance, "Timetable paper", P(-4.64f, 4.585f, 1.53f), P(1.095f, .053f, .97f), palette.Cream);
        SouthStationLabel(entrance, "DEPARTURES", P(-4.64f, 4.598f, 2.177f), .18f);
        for (int i = 0; i < 5; i++)
        {
            Box(entrance, "Timetable printed destination", P(-4.78f, 4.616f, 1.85f - i * .146f), P(.565f, .017f, .026f), palette.Zinc);
            Box(entrance, "Timetable printed time", P(-4.31f, 4.616f, 1.85f - i * .146f), P(.14f, .017f, .026f), palette.Zinc);
        }
    }

    static void DetailSouthStationForecourt(Transform root, SouthStationPalette palette)
    {
        const float courtY = 4.207f;
        // The old track runs across the west pedestrian square, with its east end west of x = -81.
        var track = Group("Retained harbor railway · inset in granite setts", root, P(-87.6f, -382.72f, courtY), 8f);
        Box(track, "Reused track bed", P(0, 0, .002f), P(12.66f, 1.98f, .014f), palette.Recess);
        for (int row = 0; row < 5; row++)
        {
            float z = (row - 2) * .393f;
            for (int sett = 0; sett < 18; sett++)
            {
                float x = -5.99f + .686f * sett + .305f * (row % 2);
                Box(track, "Inset granite sett", P(x, z, .009f), P(.66f, .365f, .009f),
                    (sett * 3 + row * 7) % 5 < 2 ? palette.PaleSetts : palette.Setts);
            }
        }
        // Two 72 mm heads with a 1,067 mm gauge between their inside edges.
        foreach (float side in new[] { -1f, 1f })
        {
            const float railOffset = .5695f;
            Box(track, "Flangeway shadow", P(0, side * (railOffset - .044f), .013f), P(12.61f, .175f, .01f), palette.Recess);
            Box(track, "Retained running rail", P(0, side * railOffset, .021f), P(12.54f, .072f, .009f), palette.Steel);
        }
        foreach (float end in new[] { -6.27f, 6.27f })
            Box(track, "Flush track end plate", P(end, 0, .014f), P(.12f, 1.98f, .015f), palette.Brass);

        var plaque = Group("Harbor railway interpretation", root, P(-94.6f, -384.26f, courtY), -12f);
        Box(plaque, "Plaque plinth", P(0, 0, .105f), P(1.96f, .39f, .21f), palette.Stone);
        Box(plaque, "Plaque stone pedestal", P(0, 0, .53f), P(1.74f, .29f, .67f), palette.Stone);
        Box(plaque, "Plaque enamel panel", P(0, .171f, .57f), P(1.70f, .052f, .49f), palette.Iron);
        SouthStationLabel(plaque, "OLD HARBOR LINE", P(0, .204f, .68f), .195f);
        SouthStationLabel(plaque, "Former quay freight route", P(0, .204f, .49f), .115f);

        var wayfinding = Group("Station forecourt directions", root, P(-64.34f, -384.45f, courtY));
        Box(wayfinding, "Wayfinding foot", P(0, 0, .10f), P(1.51f, .49f, .20f), palette.Stone);
        Box(wayfinding, "Wayfinding panel", P(0, 0, 1.2f), P(1.31f, .19f, 2.2f), palette.Iron);
        Box(wayfinding, "Route color strip", P(0, .107f, 1.97f), P(1.07f, .026f, .08f), palette.Brass);
        SouthStationLabel(wayfinding, "STATION", P(0, .127f, 1.793f), .21f);
        SouthStationLabel(wayfinding, "TICKETS   >", P(0, .127f, 1.33f), .154f);
        SouthStationLabel(wayfinding, "<   RIDGE PARK", P(0, .127f, 1.058f), .146f);

        SouthStationBench(root, P(-91.15f, -386.39f, courtY), 11f, palette);
        SouthStationBench(root, P(-85.87f, -378.81f, courtY), 180f, palette);
        SouthStationBench(root, P(-63.96f, -382.03f, courtY), 180f, palette);
        foreach (var at in new[] { P(-89.67f, -386.61f, courtY), P(-62.56f, -382.21f, courtY) })
        {
            Box(root, "Forecourt waste bin", at + Vector3.up * .395f, P(.39f, .35f, .79f), palette.Iron);
            Box(root, "Bin opening inset", at + P(0, .177f, .64f), P(.27f, .017f, .12f), palette.Ink);
            Box(root, "Bin lid", at + Vector3.up * .803f, P(.41f, .37f, .065f), palette.Zinc);
        }
    }

    static void SouthStationBench(Transform root, Vector3 at, float angle, SouthStationPalette palette)
    {
        var bench = Group("Slatted forecourt bench", root, at, angle);
        foreach (float x in new[] { -.75f, .75f })
        {
            Box(bench, "Iron bench leg", P(x, -.011f, .223f), P(.083f, .523f, .446f), palette.Iron);
            Beam(bench, "Seat back bracket", P(x, -.19f, .36f), P(x, -.286f, .92f), .078f, palette.Iron);
            Box(bench, "Iron armrest", P(x, -.003f, .654f), P(.086f, .47f, .05f), palette.Iron);
            Box(bench, "Armrest support", P(x, .18f, .54f), P(.064f, .076f, .24f), palette.Iron);
        }
        for (int i = 0; i < 4; i++)
        {
            Box(bench, "Oak seat slat", P(0, -.175f + i * .115f, .467f), P(1.98f, .099f, .064f), palette.Wood);
            Box(bench, "Oak back slat", P(0, -.236f - .015f * i, .578f + .09f * i), P(1.98f, .054f, .077f), palette.Wood);
        }
    }

    static void SouthStationLabel(Transform parent, string text, Vector3 at, float size)
    {
        // TextMesh reads from its local -Z side. The station fronts onto world +Z.
        Sign(Group("Face · " + text, parent, at, 180f), text, Vector3.zero, size);
    }
}
