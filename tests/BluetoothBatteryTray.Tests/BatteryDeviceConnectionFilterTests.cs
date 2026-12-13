using Xunit;

namespace BluetoothBatteryTray.Tests;

public sealed class BatteryDeviceConnectionFilterTests
{
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void BluetoothDeviceMustBeConnectedAndPresent(bool isConnected, bool isPresent, bool expected)
    {
        Assert.Equal(expected, BluetoothEndpointConnection.IsCurrentlyConnected(isConnected, isPresent));
    }

    [Fact]
    public void KeepsOnlyDevicesConfirmedConnected()
    {
        BatteryDevice[] devices =
        [
            CreateDevice("connected", BatteryConnectionStatus.Connected),
            CreateDevice("disconnected", BatteryConnectionStatus.Disconnected),
            CreateDevice("unknown", BatteryConnectionStatus.Unknown)
        ];

        var result = BatteryDeviceConnectionFilter.KeepConnected(devices);

        Assert.Single(result);
        Assert.Equal("connected", result[0].Id);
    }

    private static BatteryDevice CreateDevice(string id, BatteryConnectionStatus connectionStatus) =>
        new(id, id, "Bluetooth", 50, BluetoothDeviceType.Other, connectionStatus);
}
