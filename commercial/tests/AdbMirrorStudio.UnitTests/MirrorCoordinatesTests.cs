using AdbMirrorStudio.App.Mirroring;

namespace AdbMirrorStudio.UnitTests;

public sealed class MirrorCoordinatesTests
{
    [Theory]
    [InlineData(1920, 987, 360, 640, 960, 493.5, 180, 320)]
    [InlineData(800, 800, 640, 360, 0, 175, 0, 0)]
    [InlineData(800, 800, 640, 360, 799.99, 624.99, 639, 359)]
    [InlineData(800, 800, 360, 640, 175, 0, 0, 0)]
    [InlineData(800, 800, 360, 640, 624.99, 799.99, 359, 639)]
    public void MapsVisiblePixels(double vw, double vh, int w, int h, double x, double y, int px, int py)
    {
        Assert.True(MirrorCoordinates.TryMap(vw, vh, w, h, x, y, out var result));
        Assert.Equal((px, py), result);
    }

    [Theory]
    [InlineData(360, 640, 174, 400, 0, 320)]
    [InlineData(360, 640, 625, 400, 359, 320)]
    [InlineData(640, 360, 400, 174, 320, 0)]
    [InlineData(640, 360, 400, 625, 320, 359)]
    [InlineData(640, 360, 1e12, -1e12, 639, 0)]
    public void BarsRejectPressButClampCapturedDrag(int w, int h, double x, double y, int px, int py)
    {
        Assert.False(MirrorCoordinates.TryMap(800, 800, w, h, x, y, out _));
        Assert.True(MirrorCoordinates.TryMap(800, 800, w, h, x, y, out var result, true));
        Assert.Equal((px, py), result);
    }

    [Fact]
    public void InvalidGeometryCannotSendInput()
    {
        Assert.False(MirrorCoordinates.TryMap(0, 600, 360, 640, 0, 0, out _, true));
        Assert.False(MirrorCoordinates.TryMap(800, 600, 0, 640, 0, 0, out _, true));
        Assert.False(MirrorCoordinates.TryMap(800, 600, 360, 640, double.NaN, 0, out _, true));
    }
}
