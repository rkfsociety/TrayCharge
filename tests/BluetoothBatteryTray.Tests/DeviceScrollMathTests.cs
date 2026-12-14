using Xunit;

namespace BluetoothBatteryTray.Tests;

public sealed class DeviceScrollMathTests
{
    [Theory]
    [InlineData(0, 200)]
    [InlineData(100, 200)]
    [InlineData(200, 200)]
    public void FittingContentDoesNotScroll(int content, int viewport)
    {
        Assert.Equal(0, DeviceScrollMath.MaxOffset(content, viewport));
        Assert.Equal((0, viewport), DeviceScrollMath.Thumb(content, viewport, viewport, 100, 28));
    }

    [Fact]
    public void ThumbCanReachBothEnds()
    {
        Assert.Equal(300, DeviceScrollMath.MaxOffset(500, 200));
        Assert.Equal((0, 80), DeviceScrollMath.Thumb(500, 200, 200, 0, 28));
        Assert.Equal((120, 80), DeviceScrollMath.Thumb(500, 200, 200, 300, 28));
        Assert.Equal(300, DeviceScrollMath.OffsetFromThumb(120, 120, 300));
        Assert.Equal(0, DeviceScrollMath.OffsetFromThumb(0, 120, 300));
    }

    [Fact]
    public void ThumbHonorsMinimumLengthAndClampsOverscroll()
    {
        Assert.Equal((72, 28), DeviceScrollMath.Thumb(5000, 100, 100, 99999, 28));
        Assert.Equal((0, 28), DeviceScrollMath.Thumb(5000, 100, 100, -100, 28));
        Assert.Equal(4900, DeviceScrollMath.OffsetFromThumb(1000, 72, 4900));
        Assert.Equal(0, DeviceScrollMath.OffsetFromThumb(-1, 72, 4900));
    }

    [Fact]
    public void EmptyAndTinyTracksDoNotDivideByZero()
    {
        Assert.Equal((0, 0), DeviceScrollMath.Thumb(500, 0, 0, 0, 28));
        Assert.Equal((0, 5), DeviceScrollMath.Thumb(500, 5, 5, 100, 28));
        Assert.Equal(0, DeviceScrollMath.OffsetFromThumb(10, 0, 495));
    }
}
