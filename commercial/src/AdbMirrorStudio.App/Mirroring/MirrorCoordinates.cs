namespace AdbMirrorStudio.App.Mirroring;

internal static class MirrorCoordinates
{
    // Match MediaPlayerElement's Uniform stretch inside the input surface.
    public static bool TryMap(double viewWidth, double viewHeight, int width, int height,
        double x, double y, out (int X, int Y) pixel, bool clamp = false)
    {
        pixel = default;
        if (width <= 0 || height <= 0 || viewWidth <= 0 || viewHeight <= 0 ||
            !double.IsFinite(viewWidth) || !double.IsFinite(viewHeight) ||
            !double.IsFinite(x) || !double.IsFinite(y)) return false;

        double scale = Math.Min(viewWidth / width, viewHeight / height);
        if (scale <= 0) return false;
        double left = Math.Max(0, (viewWidth - width * scale) / 2);
        double top = Math.Max(0, (viewHeight - height * scale) / 2);
        if (!clamp && (x < left || y < top || x >= viewWidth - left || y >= viewHeight - top))
            return false;

        pixel = ((int)Math.Clamp((x - left) / scale, 0, width - 1),
                 (int)Math.Clamp((y - top) / scale, 0, height - 1));
        return true;
    }
}
