namespace BilibiliScreenModule;

// Pure sizing policy: retain source pixels up to Full HD's long edge, never upscale.
internal static class VideoPresentation
{
    internal static (int Width, int Height) TextureSize(uint width, uint height, int hardwareLimit)
    {
        if (width == 0 || height == 0 || hardwareLimit < 1) return (0, 0);
        double scale = Math.Min(1d, Math.Min(1920, hardwareLimit) / (double)Math.Max(width, height));
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    // Contain the video inside the shared 16:9 screen footprint, including non-square pixels.
    internal static (float Width, float Height) DisplaySize(float screenWidth, uint width, uint height,
        uint pixelNumerator, uint pixelDenominator)
    {
        double aspect = width > 0 && height > 0 ? (double)width / height : 16d / 9;
        if (pixelNumerator > 0 && pixelDenominator > 0) aspect *= (double)pixelNumerator / pixelDenominator;
        double screenHeight = screenWidth * 9d / 16;
        double displayWidth = Math.Min(screenWidth, screenHeight * aspect);
        return ((float)displayWidth, (float)(displayWidth / aspect));
    }
}
