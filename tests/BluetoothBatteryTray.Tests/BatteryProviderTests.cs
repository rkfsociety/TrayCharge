using Xunit;

namespace BluetoothBatteryTray.Tests;

public class BatteryProviderTests
{
    [Fact]
    public async Task FailedProviderDoesNotHideHealthyDevices()
    {
        var device = new BatteryDevice("id", "Mouse", "USB", 50, BluetoothDeviceType.Mouse, BatteryConnectionStatus.Connected);
        IBatteryProvider[] providers =
        [
            new DelegateBatteryProvider("broken", () => throw new InvalidOperationException()),
            new DelegateBatteryProvider("healthy", () => Task.FromResult<IReadOnlyList<BatteryDevice>>(new[] { device }))
        ];
        var errors = new List<string>();
        Assert.Single(await BatteryProviderCoordinator.ReadAsync(providers, errors.Add));
        Assert.Single(errors);
    }
}
