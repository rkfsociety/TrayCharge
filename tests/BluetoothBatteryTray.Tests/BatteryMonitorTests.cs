using Xunit;

namespace BluetoothBatteryTray.Tests;

public class BatteryMonitorTests
{
    [Fact]
    public void AlertsOnceUntilRecovery()
    {
        var monitor = new BatteryMonitor();
        var now = DateTimeOffset.UtcNow;
        BatteryDevice Device(int level) => new("id", "Mouse", "USB", level, BluetoothDeviceType.Mouse, BatteryConnectionStatus.Connected);
        Assert.Single(monitor.Record(new[] { Device(20) }, 20, now));
        Assert.Empty(monitor.Record(new[] { Device(19) }, 20, now));
        Assert.Empty(monitor.Record(new[] { Device(25) }, 20, now));
        Assert.Single(monitor.Record(new[] { Device(18) }, 20, now));
        Assert.Equal(4, monitor.Samples("id").Count);
    }
}
