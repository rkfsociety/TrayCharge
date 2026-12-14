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

    internal void LoadHistory(string directory)
    {
        try
        {
            var path = Path.Combine(directory, "battery-history.json");
            if (!File.Exists(path) || new FileInfo(path).Length > 64L * 1024 * 1024) return;
            var stored = JsonSerializer.Deserialize<Dictionary<string, List<BatterySample>>>(File.ReadAllText(path));
            if (stored is null) return;
            var now = DateTimeOffset.UtcNow;
            foreach (var pair in stored.Take(128))
                if (pair.Value is not null)
                    history[pair.Key] = pair.Value.Where(s => s is not null && s.Level is >= 0 and <= 100 && s.Time >= now.AddHours(-24) && s.Time <= now).OrderBy(s => s.Time).TakeLast(5760).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { RecordError("HistoryLoad: " + ex.GetType().Name); }
    }

    private DateTimeOffset lastSaved;
    internal void SaveHistory(string directory, bool force = false)
    {
        var now = DateTimeOffset.UtcNow;
        if (!force && now - lastSaved < TimeSpan.FromMinutes(5)) return;
        try
        {
            var path = Path.Combine(directory, "battery-history.json");
            foreach (var samples in history.Values) samples.RemoveAll(s => s.Time < now.AddHours(-24));
            Directory.CreateDirectory(directory);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(history));
            File.Move(path + ".tmp", path, true);
            lastSaved = now;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { RecordError("HistorySave: " + ex.GetType().Name); }
    }

    internal static TimeSpan? EstimateRemaining(IReadOnlyList<BatterySample> samples)
    {
        if (samples.Count < 2) return null;
        var last = samples[^1];
        var first = last;
        for (var i = samples.Count - 2; i >= 0; i--)
        {
            var previous = samples[i];
            if (previous.Level < first.Level || first.Time - previous.Time > TimeSpan.FromMinutes(10)) break;
            first = previous;
            if (last.Time - first.Time >= TimeSpan.FromHours(6)) break;
        }
        var hours = (last.Time - first.Time).TotalHours;
        var drop = first.Level - last.Level;
        if (hours < 0.5 || drop < 3 || last.Level <= 0) return null;
        var remaining = last.Level * hours / drop;
        return remaining <= 168 ? TimeSpan.FromHours(remaining) : null;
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
