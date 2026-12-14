using System.Text.Json;

namespace BluetoothBatteryTray;

// Persisted next to TrayCharge.exe so the installed copy, the rollback helper
// and the update check all read the same values. Load failures fall back to
// defaults: auto-update stays enabled and no version is blocked.
internal sealed class AppSettings
{
    private const string SettingsFileName = "settings.json";
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    public Dictionary<string, DevicePreference> Devices { get; set; } = new();

    public int LowBatteryThreshold { get; set; } = 20;
    public bool LowBatteryNotifications { get; set; } = true;
    public int PollSeconds { get; set; } = 60;

    public bool AdaptivePolling { get; set; }

    public bool CompactMode { get; set; }

    public bool AutoUpdateEnabled { get; set; } = true;

    public List<string> BlockedVersions { get; set; } = [];

    internal static string GetSettingsPath(string directory) => Path.Combine(directory, SettingsFileName);

    internal static string ResolveExecutableDirectory()
    {
        var executablePath = Environment.ProcessPath;
        return string.IsNullOrWhiteSpace(executablePath)
            ? "."
            : Path.GetDirectoryName(Path.GetFullPath(executablePath)) ?? ".";
    }

    internal static AppSettings Load(string directory)
    {
        try
        {
            var path = GetSettingsPath(directory);
            if (!File.Exists(path))
                return new AppSettings();

            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings();
            settings.Normalize();
            return settings;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AppSettings();
        }
    }

    private void Normalize()
    {
        PollSeconds = Math.Clamp(PollSeconds, 15, 300);
        LowBatteryThreshold = Math.Clamp(LowBatteryThreshold, 5, 50);
        Devices ??= new();
        BlockedVersions ??= [];
        BlockedVersions = BlockedVersions.Where(text => Version.TryParse(text, out _))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var key in Devices.Keys.ToArray())
        {
            var preference = Devices[key];
            if (preference is null)
            {
                Devices.Remove(key);
                continue;
            }
            var alias = (preference.Alias ?? string.Empty).Trim();
            Devices[key] = preference with { Alias = alias[..Math.Min(alias.Length, 80)], Threshold = Math.Clamp(preference.Threshold, 5, 50) };
        }
    }

    internal void Save(string directory)
    {
        Directory.CreateDirectory(directory);
        var path = GetSettingsPath(directory);
        var temporaryPath = $"{path}.tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(this, SerializerOptions));
        File.Move(temporaryPath, path, overwrite: true);
    }

    internal void BlockVersion(Version version)
    {
        var text = version.ToString();
        if (!BlockedVersions.Contains(text, StringComparer.OrdinalIgnoreCase))
            BlockedVersions.Add(text);
    }

    internal bool IsVersionBlocked(Version version) =>
        BlockedVersions.Any(text => Version.TryParse(text, out var blocked) && blocked == version);
}

internal sealed record DevicePreference(string Alias, bool Favorite, int Threshold);
