namespace BluetoothBatteryTray;

internal static class PollInterval
{
    internal static int Seconds(int configured, bool adaptive, bool visible, int stablePolls, bool healthy)
    {
        var baseline = Math.Clamp(configured, 15, 300);
        return adaptive && !visible && healthy && stablePolls >= 3
            ? Math.Min(300, baseline * 2)
            : baseline;
    }
}
