using System.Text.Json;
using OwlRec.Core.Models;

namespace OwlRec.Core.Storage;

public sealed class SettingsStore
{
    private readonly string _settingsPath;
    private readonly object _gate = new();
    private AppSettings? _cached;

    public SettingsStore(AppPaths paths)
    {
        paths.EnsureDirectories();
        _settingsPath = paths.SettingsPath;
    }

    public AppSettings Load()
    {
        lock (_gate)
        {
            if (_cached is not null)
            {
                return Clone(_cached);
            }

            if (File.Exists(_settingsPath))
            {
                try
                {
                    var json = File.ReadAllText(_settingsPath);
                    var loaded = JsonSerializer.Deserialize<AppSettings>(json, OwlJsonOptions.Default);
                    if (loaded is not null)
                    {
                        loaded.Normalize();
                        _cached = loaded;
                        return Clone(loaded);
                    }
                }
                catch
                {
                    // Corrupted settings file falls back cleanly to defaults.
                }
            }

            var defaults = new AppSettings();
            defaults.Normalize();
            SaveInternal(defaults);
            _cached = defaults;
            return Clone(defaults);
        }
    }

    public AppSettings Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_gate)
        {
            var copy = Clone(settings);
            copy.Normalize();
            SaveInternal(copy);
            _cached = copy;
            return Clone(copy);
        }
    }

    private void SaveInternal(AppSettings settings)
    {
        var dir = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmpPath = _settingsPath + ".tmp";
        var json = JsonSerializer.Serialize(settings, OwlJsonOptions.Default);
        File.WriteAllText(tmpPath, json);
        File.Move(tmpPath, _settingsPath, overwrite: true);
    }

    private static AppSettings Clone(AppSettings source)
    {
        var json = JsonSerializer.Serialize(source, OwlJsonOptions.Default);
        return JsonSerializer.Deserialize<AppSettings>(json, OwlJsonOptions.Default) ?? new AppSettings();
    }
}
