using UnityEngine;

namespace ArcadeModule;

internal static class ScratchCardPoster
{
    private const int Width = 320, Height = 415;

    internal static Texture2D Create()
    {
        var pixels = new Color32[Width * Height];
        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            float nx = (x - 160f) / 160f, ny = (y - 223f) / 188f;
            float light = Clamp(1f - (nx * nx + ny * ny) * .59f);
            float ray = MathF.Pow(.5f + .5f * MathF.Cos(11f * MathF.Atan2(ny, nx) + .4f), 6f);
            float ribbon = MathF.Exp(-Square((y - (105f + .0039f * Square(x - 177f))) / 9f));
            float grain = Noise(x, y) * 4f;
            pixels[y * Width + x] = Rgb(20 + 52 * light + 9 * ray * light + 25 * ribbon + grain,
                10 + 15 * light + 3 * ray * light + 7 * ribbon + grain,
                43 + 67 * light + 18 * ray * light + 27 * ribbon + grain);
        }

        Orbit(pixels, 160, 211, 147, 107, .19f, 23, 185, .55f);
        Orbit(pixels, 160, 205, 151, 111, -.24f, 172, 336, .38f);
        Spark(pixels, 55, 287, 14, .90f); Spark(pixels, 250, 317, 16, 1f);
        Spark(pixels, 91, 334, 7, .62f); Spark(pixels, 190, 349, 5, .58f);
        Spark(pixels, 31, 155, 9, .72f); Spark(pixels, 280, 246, 6, .67f);
        Spark(pixels, 240, 112, 15, 1f); Spark(pixels, 105, 91, 8, .82f);
        Spark(pixels, 68, 132, 5, .63f); Spark(pixels, 281, 176, 10, .83f);
        Spark(pixels, 190, 89, 5, .57f); Spark(pixels, 269, 145, 5, .72f);

        Ticket(pixels, 137, 253, .35f, 104, 49, false);
        Ticket(pixels, 170, 166, -.29f, 107, 51, false);
        Ticket(pixels, 159, 211, .135f, 119, 61, true);
        Spark(pixels, 87, 248, 10, .84f);
        Spark(pixels, 268, 279, 12, .95f);
        Spark(pixels, 222, 169, 7, .77f);

        // One upload follows the same native array path as the other generated Arcade posters.
        var texture = new Texture2D(Width, Height, TextureFormat.RGBA32, false)
        {
            name = "Arcade Scratch Card Poster",
            hideFlags = HideFlags.HideAndDontSave,
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp
        };
        texture.SetPixels32(pixels);
        texture.Apply();
        return texture;
    }

    private static void Ticket(Color32[] pixels, int centerX, int centerY, float angle, int halfWidth, int halfHeight, bool front)
    {
        float cos = MathF.Cos(angle), sin = MathF.Sin(angle);
        int reach = halfWidth + halfHeight + 12;
        for (int y = Math.Max(0, centerY - reach); y < Math.Min(Height, centerY + reach); y++)
        for (int x = Math.Max(0, centerX - reach); x < Math.Min(Width, centerX + reach); x++)
        {
            float dx = x - centerX, dy = y - centerY;
            float u = dx * cos + dy * sin, v = -dx * sin + dy * cos;
            float shadow = Clamp((6f - TicketEdge(u - 1f, v + 6f, halfWidth, halfHeight)) / 8f);
            if (shadow > 0) Blend(pixels, x, y, Rgb(12, 5, 29), .72f * shadow);

            float edge = TicketEdge(u, v, halfWidth, halfHeight);
            if (edge >= .5f) continue;
            float bevel = Clamp((v + halfHeight) / (2f * halfHeight));
            float paperShine = MathF.Exp(-Square((u + .85f * v + 26f) / 41f));
            float speckle = Noise(x + 119, y) * 6f;
            var gold = Rgb(213 + 38 * bevel + 11 * paperShine + speckle, 132 + 67 * bevel + 25 * paperShine + speckle,
                39 + 57 * bevel + 28 * paperShine + speckle);

            float inset = Math.Max(MathF.Abs(u) - (halfWidth - 9f), MathF.Abs(v) - (halfHeight - 8f));
            float seam = u - halfWidth + 31f;
            if (edge > -2.3f)
                gold = Rgb(106 + 131 * bevel, 44 + 123 * bevel, 26 + 55 * bevel);
            else if (MathF.Abs(inset) < .8f || MathF.Abs(seam) < 1.1f && MathF.Abs(v) < halfHeight - 11 && (int)(v + halfHeight) % 9 < 5)
                gold = Rgb(149, 74, 31);
            else if (front)
                gold = FrontTicket(u, v, speckle, gold);
            else if (u < 64 && MathF.Abs(v) < halfHeight - 13)
                gold = Rgb(223 + 18 * bevel + speckle, 134 + 52 * bevel + speckle, 41 + 40 * bevel + speckle);

            Blend(pixels, x, y, gold, Clamp(.5f - edge));
        }
    }

    private static float TicketEdge(float u, float v, int halfWidth, int halfHeight)
    {
        float roundedX = MathF.Abs(u) - (halfWidth - 5), roundedY = MathF.Abs(v) - (halfHeight - 5);
        float cornerX = Math.Max(roundedX, 0), cornerY = Math.Max(roundedY, 0);
        float edge = MathF.Sqrt(cornerX * cornerX + cornerY * cornerY) + Math.Min(Math.Max(roundedX, roundedY), 0) - 5f;
        float along = MathF.Abs(v) - 21f;
        float inward = halfWidth - MathF.Abs(u);
        // Mirrored semicircular cutouts give the gold rectangles a recognizable ticket silhouette.
        float cutout = 6.2f - MathF.Sqrt(inward * inward + Math.Min(v * v, along * along));
        return Math.Max(edge, cutout);
    }

    private static Color32 FrontTicket(float u, float v, float speckle, Color32 gold)
    {
        float foilEdge = Math.Max(MathF.Abs(u + 15f) - 72f, MathF.Abs(v - 1f) - 28f);
        if (foilEdge < 0)
        {
            if (foilEdge > -2f) return Rgb(87, 47, 69);
            if (foilEdge > -4f) return Rgb(255, 231, 158);
            float fold = .5f + .5f * MathF.Cos((u + v * 2.5f) * .087f);
            float gleam = MathF.Exp(-Square((u + v * 1.8f + 22f) / 23f));
            float grain = speckle * .85f;
            var foil = Rgb(155 + 42 * fold + 27 * gleam + grain, 142 + 53 * fold + 29 * gleam + grain,
                190 + 43 * fold + 12 * gleam + grain);
            float diamondX = MathF.Abs((u + 14f + 63f) % 42f - 21f);
            float diamond = diamondX / 10f + MathF.Abs(v - 1f) / 13f;
            if (MathF.Abs(u + 14f) < 55f && diamond < 1f)
                return diamond > .73f ? Rgb(239, 227, 252) : Rgb(122 + 24 * fold, 84 + 27 * fold, 144 + 31 * fold);
            return foil;
        }

        float seal = Square(u - 96f) + Square(v);
        if (seal < 13f * 13f)
        {
            if (seal > 10f * 10f) return Rgb(139, 66, 40);
            float star = MathF.Abs(u - 96f) / 7f + MathF.Abs(v) / 8f;
            return star < 1f ? Rgb(255, 241, 172) : Rgb(179, 97, 45);
        }
        if (MathF.Abs(v - 41f) < 1f && MathF.Abs(u + 14f) < 57f ||
            MathF.Abs(v + 41f) < 1f && MathF.Abs(u + 14f) < 57f)
            return Rgb(168, 91, 39);
        return gold;
    }

    private static void Orbit(Color32[] pixels, int centerX, int centerY, int radiusX, int radiusY, float turn, int start, int end, float opacity)
    {
        float cos = MathF.Cos(turn), sin = MathF.Sin(turn);
        for (int step = start * 2; step <= end * 2; step++)
        {
            float radians = step * (MathF.PI / 360f);
            float u = radiusX * MathF.Cos(radians), v = radiusY * MathF.Sin(radians);
            int x = (int)(centerX + u * cos - v * sin), y = (int)(centerY + u * sin + v * cos);
            float fade = MathF.Sin(MathF.PI * (step - start * 2) / ((end - start) * 2));
            Blend(pixels, x, y, Rgb(245, 171, 255), opacity * fade);
            Blend(pixels, x, y - 1, Rgb(184, 95, 225), opacity * fade * .42f);
        }
    }

    private static void Spark(Color32[] pixels, int cx, int cy, int size, float opacity)
    {
        for (int dy = -size; dy <= size; dy++)
        for (int dx = -size; dx <= size; dx++)
        {
            float x = MathF.Abs(dx) / size, y = MathF.Abs(dy) / size;
            float halo = Clamp(1f - 2f * (x * x + y * y));
            float cross = Clamp(1f - 1.65f * MathF.Sqrt(x * y) - Math.Max(x * 1.2f, y));
            Blend(pixels, cx + dx, cy + dy, Rgb(229, 101, 251), halo * halo * opacity * .29f);
            Blend(pixels, cx + dx, cy + dy, Rgb(255, 233, 163), cross * cross * opacity);
        }
    }

    private static void Blend(Color32[] pixels, int x, int y, Color32 color, float opacity)
    {
        if ((uint)x >= Width || (uint)y >= Height || opacity <= 0) return;
        int index = y * Width + x;
        var old = pixels[index];
        pixels[index] = Rgb(old.r + (color.r - old.r) * opacity, old.g + (color.g - old.g) * opacity,
            old.b + (color.b - old.b) * opacity);
    }

    private static float Noise(int x, int y) => ((x * 181 + y * 317 ^ x * y * 419) & 63) / 63f;
    private static float Square(float value) => value * value;
    private static float Clamp(float value) => Math.Clamp(value, 0f, 1f);
    private static Color32 Rgb(float r, float g, float b) => new(Channel(r), Channel(g), Channel(b), 255);
    private static byte Channel(float value) => (byte)Math.Clamp(value + .5f, 0f, 255f);
}
