namespace BluetoothBatteryTray;

internal interface IBatteryProvider
{
    string Name { get; }
    Task<IReadOnlyList<BatteryDevice>> ReadAsync();
}

internal sealed class DelegateBatteryProvider(string name, Func<Task<IReadOnlyList<BatteryDevice>>> read) : IBatteryProvider
{
    public string Name => name;
    public Task<IReadOnlyList<BatteryDevice>> ReadAsync() => read();
}

internal static class BatteryProviderCoordinator
{
    internal static async Task<IReadOnlyList<BatteryDevice>> ReadAsync(IEnumerable<IBatteryProvider> providers, Action<string> report)
    {
        var devices = new Dictionary<string, BatteryDevice>(StringComparer.OrdinalIgnoreCase);
        var failures = new List<Exception>();
        var succeeded = false;
        foreach (var provider in providers)
        {
            try
            {
                foreach (var device in await provider.ReadAsync())
                    devices[device.Id] = device;
                succeeded = true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failures.Add(ex);
                report($"{provider.Name}: {ex.GetType().Name}");
            }
        }
        if (!succeeded && failures.Count > 0)
            throw new AggregateException("Не удалось опросить источники заряда.", failures);
        return BatteryDeviceConnectionFilter.KeepConnected(devices.Values).OrderBy(d => d.Name).ToArray();
    }
}
