namespace BilibiliScreenModule;

// Screen-pixel geometry; independent of Unity's scaled IMGUI coordinates.
internal sealed class FloatingPanelLayout
{
    public float Left { get; private set; }
    public float Top { get; private set; }
    public float Scale { get; private set; } = 1;
    public float PixelWidth { get; private set; }
    public float PixelHeight { get; private set; }
    public bool Dragging { get; private set; }
    private bool initialized;
    private float screenWidth, screenHeight, offsetX, offsetY;

    public void Layout(float screenWidth, float screenHeight, float width, float height, float desiredScale)
    {
        this.screenWidth = Positive(screenWidth);
        this.screenHeight = Positive(screenHeight);
        width = Positive(width); height = Positive(height);
        desiredScale = float.IsFinite(desiredScale) ? Math.Clamp(desiredScale, 1, 1.75f) : 1.25f;
        Scale = Math.Min(desiredScale, Math.Min(Math.Max(1, this.screenWidth - 16) / width, Math.Max(1, this.screenHeight - 16) / height));
        PixelWidth = width * Scale; PixelHeight = height * Scale;
        if (!initialized)
        {
            Left = (this.screenWidth - PixelWidth) / 2;
            Top = (this.screenHeight - PixelHeight) / 2;
            initialized = true;
        }
        Clamp();
    }
    public void Center()
    {
        CancelDrag();
        Left = (screenWidth - PixelWidth) / 2; Top = (screenHeight - PixelHeight) / 2; Clamp();
    }
    public void BeginDrag(float x, float y)
    {
        if (!initialized || !float.IsFinite(x) || !float.IsFinite(y)) return;
        offsetX = x - Left; offsetY = y - Top; Dragging = true;
    }
    public void DragTo(float x, float y)
    {
        if (!Dragging || !float.IsFinite(x) || !float.IsFinite(y)) return;
        Left = x - offsetX; Top = y - offsetY; Clamp();
    }
    public void CancelDrag() => Dragging = false;
    private void Clamp()
    {
        Left = Math.Clamp(Left, 0, Math.Max(0, screenWidth - PixelWidth));
        Top = Math.Clamp(Top, 0, Math.Max(0, screenHeight - PixelHeight));
    }
    private static float Positive(float value) => float.IsFinite(value) && value > 0 ? value : 1;
}
