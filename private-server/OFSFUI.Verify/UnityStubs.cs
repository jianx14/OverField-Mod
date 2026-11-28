// Deliberately tiny renderer-free Unity surface. Every Unity call checks the owning
// thread, disabled controls ignore scripted interaction, and texture work is counted.
namespace UnityEngine;

public static class UnityProbe
{
    public static int ThreadId { get; set; } = Environment.CurrentManagedThreadId;
    public static int Created, Decoded, Destroyed;
    public static void Check()
    {
        if (Environment.CurrentManagedThreadId != ThreadId)
            throw new InvalidOperationException("Unity stub accessed off main thread");
    }
    public static void Reset() { Check(); Created = Decoded = Destroyed = 0; GUI.Begin(); }
}
public class Object
{
    public static void Destroy(Object value) { UnityProbe.Check(); UnityProbe.Destroyed++; }
}
public class Texture : Object { }
public sealed class Texture2D : Texture
{
    public Texture2D(int width, int height) { UnityProbe.Check(); UnityProbe.Created++; }
}
public static class ImageConversion
{
    public static bool LoadImage(Texture2D texture, byte[] image, bool markNonReadable)
    { UnityProbe.Check(); UnityProbe.Decoded++; return true; }
}
public readonly record struct Rect(float x, float y, float width, float height);
public enum ScaleMode { ScaleToFit }
public sealed class GUIStyle
{
    public GUIStyle() { UnityProbe.Check(); }
    public GUIStyle(GUIStyle source) { UnityProbe.Check(); }
    public bool wordWrap { get; set; }
    public bool richText { get; set; }
}
public sealed class GUISkin { public GUIStyle label { get; } = new(); }
public static class Screen
{
    public static int width { get { UnityProbe.Check(); return 1280; } }
    public static int height { get { UnityProbe.Check(); return 800; } }
}
public static class GUI
{
    public static bool enabled { get; set; } = true;
    public static GUISkin skin { get; } = new();
    public static readonly Dictionary<string, string> Inputs = new();
    public static readonly Dictionary<string, string> Fields = new();
    public static readonly Dictionary<string, bool> Buttons = new();
    public static readonly List<string> Labels = new();
    public static int Draws;
    private static string? _click;
    private static string _field = "";
    public static void Begin(string? click = null, params (string Name, string Value)[] inputs)
    {
        UnityProbe.Check(); enabled = true; _click = click; _field = "";
        Inputs.Clear(); Fields.Clear(); Buttons.Clear(); Labels.Clear(); Draws = 0;
        foreach (var (name, value) in inputs) Inputs[name] = value;
    }
    public static void Box(Rect rect, string text) { UnityProbe.Check(); Labels.Add(text); }
    public static void Label(Rect rect, string text, GUIStyle style)
    { UnityProbe.Check(); Labels.Add(text); _field = text; }
    public static string TextField(Rect rect, string text, int maxLength) => Field(text, maxLength);
    public static string PasswordField(Rect rect, string text, char mask, int maxLength) => Field(text, maxLength);
    private static string Field(string text, int maxLength)
    {
        UnityProbe.Check();
        var value = enabled && Inputs.TryGetValue(_field, out var input) ? input[..Math.Min(input.Length, maxLength)] : text;
        Fields[_field] = value;
        return value;
    }
    public static bool Button(Rect rect, string text)
    {
        UnityProbe.Check(); Buttons[text] = enabled;
        if (!enabled || _click != text) return false;
        _click = null;
        return true;
    }
    public static void DrawTexture(Rect rect, Texture texture, ScaleMode mode)
    { UnityProbe.Check(); Draws++; }
}
