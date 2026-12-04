using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AdbMirrorStudio.App;

internal static class GlassBackdropRenderer
{
    private const double Bevel = 14;
    private const double CornerRadius = 8;
    private const double MaxDisplacement = 15;

    public static WriteableBitmap Render(double width, double height)
    {
        int columns = (int)Math.Clamp(Math.Ceiling(width / 2), 2, 640);
        int rows = (int)Math.Clamp(Math.Ceiling(height / 2), 2, 480);
        var pixels = new byte[columns * rows * 4];
        double halfWidth = width / 2, halfHeight = height / 2;

        for (int row = 0; row < rows; ++row)
        {
            double y = (row + .5) * height / rows;
            for (int column = 0; column < columns; ++column)
            {
                double x = (column + .5) * width / columns;
                var (offsetX, offsetY, reflection) = BevelAt(x - halfWidth, y - halfHeight, halfWidth, halfHeight);
                double sampleX = Math.Clamp((x + offsetX) / width, 0, 1);
                double sampleY = Math.Clamp((y + offsetY) / height, 0, 1);
                var color = Backdrop(sampleX, sampleY);
                color = reflection >= 0 ? Blend(color, (255, 255, 255), reflection) : Blend(color, (118, 140, 163), -reflection);
                int pixel = (row * columns + column) * 4;
                pixels[pixel] = (byte)Math.Round(color.B);
                pixels[pixel + 1] = (byte)Math.Round(color.G);
                pixels[pixel + 2] = (byte)Math.Round(color.R);
                pixels[pixel + 3] = 255;
            }
        }

        var bitmap = new WriteableBitmap(columns, rows);
        using (var buffer = bitmap.PixelBuffer.AsStream()) buffer.Write(pixels);
        bitmap.Invalidate();
        return bitmap;
    }

    // The bevel offsets the sample inward along the rounded frame's local normal.
    // The center keeps its original coordinates.
    private static (double X, double Y, double Reflection) BevelAt(double x, double y, double halfWidth, double halfHeight)
    {
        double dx = Math.Abs(x) - halfWidth + CornerRadius;
        double dy = Math.Abs(y) - halfHeight + CornerRadius;
        if (Math.Max(dx, dy) < CornerRadius - Bevel) return default;

        double cornerX = Math.Max(0, dx), cornerY = Math.Max(0, dy);
        double cornerLength = Math.Sqrt(cornerX * cornerX + cornerY * cornerY);
        double distance = cornerLength + Math.Min(Math.Max(dx, dy), 0) - CornerRadius;
        double band = Math.Max(0, 1 - Math.Abs(distance) / Bevel);
        double bend = MaxDisplacement * band * band;
        double normalX = cornerLength > 0 ? cornerX / cornerLength : dx >= dy ? 1 : 0;
        double normalY = cornerLength > 0 ? cornerY / cornerLength : dy > dx ? 1 : 0;
        double outwardX = Math.CopySign(normalX, x), outwardY = Math.CopySign(normalY, y);
        double reflection = -(.12 * outwardX + .22 * outwardY) * band * band;
        return (-bend * outwardX, -bend * outwardY, reflection);
    }

    private static (double R, double G, double B) Backdrop(double x, double y)
    {
        double along = .37 * x + .63 * y;
        var baseColor = along < .76
            ? Blend((241, 243, 247), (212, 223, 234), Math.Clamp((along - .25) / .51, 0, 1))
            : Blend((212, 223, 234), (240, 242, 246), (along - .76) / .24);
        double halo = Math.Max(0, 1 - Math.Sqrt(x * x + y * y) / .78);
        return Blend(Blend(baseColor, (221, 232, 243), halo), (245, 248, 252), .34);
    }

    private static (double R, double G, double B) Blend(
        (double R, double G, double B) from, (double R, double G, double B) to, double amount) =>
        (from.R + (to.R - from.R) * amount, from.G + (to.G - from.G) * amount, from.B + (to.B - from.B) * amount);
}
