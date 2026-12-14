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
    [Fact]
    public void ForcedSavePersistsLatestSamples()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var monitor = new BatteryMonitor();
            var now = DateTimeOffset.UtcNow.AddSeconds(-2);
            BatteryDevice Device(int level) => new("id", "Mouse", "USB", level, BluetoothDeviceType.Mouse, BatteryConnectionStatus.Connected);
            monitor.Record(new[] { Device(80) }, 20, now);
            monitor.SaveHistory(directory);
            monitor.Record(new[] { Device(79) }, 20, now.AddSeconds(1));
            monitor.SaveHistory(directory, force: true);
            var restored = new BatteryMonitor();
            restored.LoadHistory(directory);
            Assert.Equal(new[] { 80, 79 }, restored.Samples("id").Select(s => s.Level).ToArray());
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
