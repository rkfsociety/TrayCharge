using Xunit;

namespace BluetoothBatteryTray.Tests;

public class BatteryEstimateTests
{
    [Fact]
    public void EstimatesOnlyObservedDischarge()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.Null(BatteryMonitor.EstimateRemaining(new BatterySample[] { new(now, 50) }));
        Assert.Equal(TimeSpan.FromHours(9), BatteryMonitor.EstimateRemaining(new BatterySample[] { new(now.AddMinutes(-60), 100), new(now.AddMinutes(-50), 98), new(now.AddMinutes(-40), 96), new(now.AddMinutes(-30), 94), new(now.AddMinutes(-20), 92), new(now.AddMinutes(-10), 90), new(now, 90) }));
    }
}
