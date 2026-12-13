namespace BluetoothBatteryTray;

internal enum BatteryConnectionStatus
{
    Connected,
    Disconnected,
    Unknown
}

internal sealed record BatteryDevice(
    string Id,
    string Name,
    string Kind,
    int? BatteryLevel,
    BluetoothDeviceType DeviceType,
    BatteryConnectionStatus ConnectionStatus);

internal static class BatteryDeviceConnectionFilter
{
    internal static IReadOnlyList<BatteryDevice> KeepConnected(IEnumerable<BatteryDevice> devices) =>
        devices.Where(device => device.ConnectionStatus == BatteryConnectionStatus.Connected).ToArray();
}

internal static class BluetoothEndpointConnection
{
    internal static bool IsCurrentlyConnected(bool isConnected, bool isPresent) =>
        isConnected && isPresent;
}
