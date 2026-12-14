using Xunit;

namespace BluetoothBatteryTray.Tests;

public sealed class PollIntervalTests
{
    [Theory]
    [InlineData(60, true, false, 3, true, 120)]
    [InlineData(200, true, false, 3, true, 300)]
    [InlineData(60, false, false, 3, true, 60)]
    [InlineData(60, true, true, 3, true, 60)]
    [InlineData(60, true, false, 2, true, 60)]
    [InlineData(60, true, false, 3, false, 60)]
    [InlineData(0, false, false, 0, false, 15)]
    public void IntervalRespectsSafetyAndUserSettings(int baseline, bool adaptive, bool visible, int stable, bool healthy, int expected)
        => Assert.Equal(expected, PollInterval.Seconds(baseline, adaptive, visible, stable, healthy));
}
