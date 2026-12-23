// Records production IMGUI calls. This deliberately does not claim to be a Unity
// renderer, an operating-system mouse, or a client/server integration fixture.
namespace UnityEngine;

internal class Object
{
    public bool Destroyed { get; private set; }
    public static void Destroy(Object obj) => obj.Destroyed = true;
}
internal sealed class Sprite : Object { }
internal enum TextureFormat { RGBA32 }
internal enum HideFlags { HideAndDontSave }
internal enum TextureWrapMode { Clamp }
internal enum FilterMode { Bilinear }
internal enum ScaleMode { StretchToFill }
internal enum FontStyle { Normal, Bold }
internal enum TextAnchor { MiddleLeft, MiddleCenter, MiddleRight, UpperCenter }
internal enum TextClipping { Clip }
internal enum EventType { Repaint, MouseDown, MouseUp, Used, MouseDrag, ScrollWheel, KeyDown }
internal enum KeyCode { None, Escape }
internal sealed class Texture2D : Object
{
    public static readonly List<Texture2D> Created = new();
    private static Texture2D? _white;
    public static Texture2D whiteTexture => _white ??= new(1, 1, TextureFormat.RGBA32, false);
    public int width { get; }
    public int height { get; }
    public Color[] Pixels { get; }
    public HideFlags hideFlags;
    public TextureWrapMode wrapMode;
    public FilterMode filterMode;
    public Texture2D(int width, int height, TextureFormat format, bool mipmaps)
    {
        this.width = width; this.height = height; Pixels = new Color[width * height]; Created.Add(this);
    }
    public void SetPixel(int x, int y, Color color) => Pixels[y * width + x] = color;
    public void Apply(bool updateMipmaps, bool makeNoLongerReadable) { }
}
internal record struct Color(float r, float g, float b, float a = 1)
{
    public static Color white => new(1, 1, 1);
    public static Color Lerp(Color left, Color right, float amount)
    {
        amount = Mathf.Clamp01(amount);
        return new(left.r + (right.r-left.r)*amount, left.g + (right.g-left.g)*amount,
            left.b + (right.b-left.b)*amount, left.a + (right.a-left.a)*amount);
    }
}
internal record struct Vector2(float x, float y)
{
    public static float Distance(Vector2 left, Vector2 right) => MathF.Sqrt(MathF.Pow(left.x-right.x, 2) + MathF.Pow(left.y-right.y, 2));
    public static Vector2 Lerp(Vector2 left, Vector2 right, float amount) => new(left.x + (right.x-left.x)*amount, left.y + (right.y-left.y)*amount);
}
internal record struct Vector3(float x, float y, float z);
internal record struct Quaternion
{
    public static Quaternion identity => new();
}
internal record struct Matrix4x4(Vector3 Translation, Vector3 Scale)
{
    public static Matrix4x4 identity => new(new(0, 0, 0), new(1, 1, 1));
    public static Matrix4x4 TRS(Vector3 translation, Quaternion rotation, Vector3 scale) => new(translation, scale);
    public Rect Transform(Rect r) => new(Translation.x+r.x*Scale.x, Translation.y+r.y*Scale.y, r.width*Scale.x, r.height*Scale.y);
}
internal record struct Rect(float x, float y, float width, float height)
{
    public float xMax => x + width;
    public float yMax => y + height;
    public bool Contains(Vector2 point) => point.x >= x && point.x < xMax && point.y >= y && point.y < yMax;
}
internal sealed class RectOffset
{
    public int left, right, top, bottom;
    public RectOffset(int left, int right, int top, int bottom)
    { this.left = left; this.right = right; this.top = top; this.bottom = bottom; }
}
internal sealed class GUIStyleState
{
    public Texture2D? background;
    public Color textColor = Color.white;
    public GUIStyleState Clone() => new() { background = background, textColor = textColor };
}
internal sealed class GUIStyle
{
    public static GUIStyle none { get; } = new();
    public int fontSize;
    public FontStyle fontStyle;
    public TextAnchor alignment;
    public TextClipping clipping;
    public RectOffset border = new(0, 0, 0, 0), padding = new(0, 0, 0, 0);
    public GUIStyleState normal = new(), hover = new(), active = new(), focused = new();
    public GUIStyle() { }
    public GUIStyle(GUIStyle source)
    {
        fontSize = source.fontSize; fontStyle = source.fontStyle; alignment = source.alignment;
        clipping = source.clipping; border = source.border; padding = source.padding;
        normal = source.normal.Clone(); hover = source.hover.Clone(); active = source.active.Clone(); focused = source.focused.Clone();
    }
}
internal sealed class GUISkin
{
    public GUIStyle label { get; } = new();
    public GUIStyle button { get; } = new();
}
internal sealed class Event
{
    public static Event current = new();
    public EventType type;
    public EventType rawType;
    public Vector2 mousePosition;
    public KeyCode keyCode;
    public int button => 0;
    public void Use() => type = EventType.Used;
}
internal static class GUI
{
    public static Matrix4x4 matrix = Matrix4x4.identity;
    public static Color color = Color.white, contentColor = Color.white, backgroundColor = Color.white;
    public static bool enabled = true;
    public static GUISkin skin { get; } = new();
    public static List<Call> Calls { get; } = new();
    public static Vector2? Click;
    public static bool ClickConsumed;
    public sealed record Call(string Kind, Rect Rect, string Text, bool Enabled, GUIStyle? Style, Texture2D? Texture, Matrix4x4 Matrix,
        Color GlobalColor, Color ContentColor, Color BackgroundColor);
    private static void Record(string kind, Rect rect, string text, GUIStyle? style, Texture2D? texture) =>
        Calls.Add(new(kind, rect, text, enabled, style, texture, matrix, color, contentColor, backgroundColor));
    public static void Label(Rect rect, string text, GUIStyle style) => Record("label", rect, text, style, null);
    public static void Box(Rect rect, string text, GUIStyle style) => Record("box", rect, text, style, style.normal.background);
    public static void DrawTexture(Rect rect, Texture2D texture, ScaleMode scale = ScaleMode.StretchToFill) => Record("texture", rect, "", null, texture);
    public static bool Button(Rect rect, string text, GUIStyle style)
    {
        Record("button", rect, text, style, style.normal.background);
        if (!enabled || ClickConsumed || !Click.HasValue || !rect.Contains(Click.Value)) return false;
        ClickConsumed = true;
        Event.current?.Use();
        return true;
    }
    public static void BeginFrame(Vector2? click = null)
    {
        Calls.Clear(); Click = click; ClickConsumed = false;
        var type = click.HasValue ? EventType.MouseUp : EventType.Repaint;
        Event.current = new() { type = type, rawType = type, mousePosition = click ?? new(-1, -1) };
    }
}
internal static class Screen { public static int width = 1280, height = 720; }
internal static class Time { public static float realtimeSinceStartup = 100; }
internal static class Mathf
{
    public static float Min(float a, float b) => MathF.Min(a, b);
    public static int Min(int a, int b) => Math.Min(a, b);
    public static float Max(float a, float b) => MathF.Max(a, b);
    public static int Max(int a, int b) => Math.Max(a, b);
    public static float Clamp01(float value) => Math.Clamp(value, 0, 1);
    public static float Sqrt(float value) => MathF.Sqrt(value);
    public static int CeilToInt(float value) => (int)MathF.Ceiling(value);
    public static int FloorToInt(float value) => (int)MathF.Floor(value);
}
