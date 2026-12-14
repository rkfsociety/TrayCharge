using System.Text.Json;

namespace BluetoothBatteryTray;

internal sealed record BatterySample(DateTimeOffset Time, int Level);
internal sealed class BatteryMonitor
{
    private readonly Dictionary<string, List<BatterySample>> history = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> alerted = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> errors = new();

    internal IReadOnlyList<BatteryDevice> Record(IReadOnlyList<BatteryDevice> devices, int threshold, DateTimeOffset now, Func<BatteryDevice, int>? deviceThreshold = null)
    {
        var alerts = new List<BatteryDevice>();
        foreach (var device in devices)
        {
            if (device.BatteryLevel is not int level || level < 0 || level > 100)
                continue;
            if (!history.TryGetValue(device.Id, out var samples))
            {
                if (history.Count >= 128)
                    history.Remove(history.Keys.First());
                history[device.Id] = samples = new();
            }
            samples.Add(new(now, level));
            samples.RemoveAll(s => s.Time < now.AddHours(-24));
            if (samples.Count > 5760)
                samples.RemoveRange(0, samples.Count - 5760);
            var limit = deviceThreshold?.Invoke(device) ?? threshold;
            if (level <= limit && alerted.Add(device.Id))
                alerts.Add(device);
            else if (level >= limit + 5)
                alerted.Remove(device.Id);
        }
        alerted.IntersectWith(devices.Select(d => d.Id));
        return alerts;
    }

    internal void ResetAlerts() => alerted.Clear();
    internal void RecordError(string category)
    {
        errors.Enqueue($"{DateTimeOffset.UtcNow:O} {category}");
        while (errors.Count > 100) errors.Dequeue();
    }

    internal IReadOnlyList<BatterySample> Samples(string id) =>
        history.TryGetValue(id, out var samples) ? samples : Array.Empty<BatterySample>();

    internal string Export(IReadOnlyList<BatteryDevice> devices) =>
        JsonSerializer.Serialize(new
        {
            version = ApplicationUpdater.CurrentVersion.ToString(),
            exportedAt = DateTimeOffset.UtcNow,
            devices = devices.Select(d => new { d.Name, d.Kind, d.DeviceType, d.BatteryLevel, d.ConnectionStatus, history = Samples(d.Id) }),
            errors = errors.ToArray()
        }, new JsonSerializerOptions { WriteIndented = true });
}
