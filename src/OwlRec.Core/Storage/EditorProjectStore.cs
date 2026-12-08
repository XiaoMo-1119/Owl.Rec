using System.Text.Json;
using OwlRec.Core.Models;

namespace OwlRec.Core.Storage;

/// <summary>
/// Persists multi-clip montage projects locally in JSON with atomic writes.
/// </summary>
public sealed class EditorProjectStore
{
    private readonly string _path;
    private readonly object _gate = new();

    public EditorProjectStore(AppPaths paths)
    {
        paths.EnsureDirectories();
        _path = paths.EditorProjectsPath;
    }

    public List<EditorProject> LoadAll()
    {
        lock (_gate)
        {
            return LoadInternal();
        }
    }

    public EditorProject SaveProject(EditorProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        lock (_gate)
        {
            var list = LoadInternal(throwOnError: true);
            var id = string.IsNullOrWhiteSpace(project.Id) ? Guid.NewGuid().ToString("N") : project.Id;
            var existingIdx = list.FindIndex(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
            var now = DateTimeOffset.UtcNow;

            var normalized = new EditorProject
            {
                Id = id,
                Name = string.IsNullOrWhiteSpace(project.Name) ? "未命名專案" : project.Name.Trim(),
                CreatedAtUtc = existingIdx >= 0 ? list[existingIdx].CreatedAtUtc : project.CreatedAtUtc,
                UpdatedAtUtc = now,
                Segments = (project.Segments ?? []).Select(NormalizeSegment).ToList()
            };

            if (existingIdx >= 0)
            {
                list[existingIdx] = normalized;
            }
            else
            {
                list.Insert(0, normalized);
            }

            SaveInternal(list);
            return Clone(normalized);
        }
    }

    public bool DeleteProject(string projectId)
    {
        if (string.IsNullOrWhiteSpace(projectId)) return false;
        lock (_gate)
        {
            var list = LoadInternal(throwOnError: true);
            var removed = list.RemoveAll(p => string.Equals(p.Id, projectId, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed)
            {
                SaveInternal(list);
            }
            return removed;
        }
    }

    public int MigrateSegmentPaths(
        IReadOnlyDictionary<string, string> exactPathMap,
        string oldRootDir,
        string newRootDir)
    {
        var oldNorm = oldRootDir.Trim().TrimEnd('\\', '/');
        var newNorm = newRootDir.Trim().TrimEnd('\\', '/');
        var oldPrefix = string.IsNullOrEmpty(oldNorm) ? string.Empty : oldNorm + Path.DirectorySeparatorChar;
        var hasPrefixFallback = !string.IsNullOrEmpty(oldNorm) &&
                                !string.IsNullOrEmpty(newNorm) &&
                                !string.Equals(oldNorm, newNorm, StringComparison.OrdinalIgnoreCase);

        var lookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in exactPathMap)
        {
            if (!string.IsNullOrWhiteSpace(kvp.Key) && !string.IsNullOrWhiteSpace(kvp.Value))
            {
                lookup[kvp.Key] = kvp.Value;
            }
        }

        lock (_gate)
        {
            var list = LoadInternal();
            if (list.Count == 0) return 0;

            var updated = 0;
            foreach (var project in list)
            {
                var projectChanged = false;
                foreach (var seg in project.Segments)
                {
                    if (string.IsNullOrWhiteSpace(seg.FilePath)) continue;

                    if (lookup.TryGetValue(seg.FilePath, out var mapped) && File.Exists(mapped))
                    {
                        if (!string.Equals(seg.FilePath, mapped, StringComparison.OrdinalIgnoreCase))
                        {
                            seg.FilePath = mapped;
                            updated++;
                            projectChanged = true;
                        }
                        continue;
                    }

                    if (hasPrefixFallback && seg.FilePath.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        var rel = seg.FilePath[oldPrefix.Length..];
                        var candidate = Path.Combine(newNorm, rel);
                        if (!File.Exists(seg.FilePath) && File.Exists(candidate))
                        {
                            seg.FilePath = candidate;
                            updated++;
                            projectChanged = true;
                        }
                    }
                }

                if (projectChanged)
                {
                    project.UpdatedAtUtc = DateTimeOffset.UtcNow;
                }
            }

            if (updated > 0)
            {
                SaveInternal(list);
            }

            return updated;
        }
    }

    private static EditorSegment NormalizeSegment(EditorSegment seg)
    {
        var dur = Math.Max(0, seg.SourceDurationSeconds);
        var start = Math.Clamp(seg.TrimStartSeconds, 0, Math.Max(0, dur - 0.1));
        var end = Math.Clamp(seg.TrimEndSeconds > start ? seg.TrimEndSeconds : dur, start + 0.1, Math.Max(start + 0.1, dur));
        return new EditorSegment
        {
            Id = string.IsNullOrWhiteSpace(seg.Id) ? Guid.NewGuid().ToString("N") : seg.Id,
            ClipId = seg.ClipId ?? string.Empty,
            ClipTitle = seg.ClipTitle ?? string.Empty,
            GameId = string.IsNullOrWhiteSpace(seg.GameId) ? "generic" : seg.GameId,
            GameName = string.IsNullOrWhiteSpace(seg.GameName) ? "通用遊戲" : seg.GameName,
            FilePath = seg.FilePath ?? string.Empty,
            ThumbnailPath = seg.ThumbnailPath ?? string.Empty,
            SourceDurationSeconds = dur,
            TrimStartSeconds = start,
            TrimEndSeconds = end,
            Volume = Math.Clamp(seg.Volume, 0.0, 2.0)
        };
    }

    private List<EditorProject> LoadInternal(bool throwOnError = false)
    {
        if (!File.Exists(_path)) return [];
        try
        {
            var json = File.ReadAllText(_path);
            var list = JsonSerializer.Deserialize<List<EditorProject>>(json, OwlJsonOptions.Default) ?? [];
            return list
                .OrderByDescending(p => p.UpdatedAtUtc)
                .ToList();
        }
        catch (Exception ex) when (!throwOnError)
        {
            _ = ex;
            return [];
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"無法讀取現有剪輯專案檔（為避免資料覆蓋已中止寫入）：{ex.Message}", ex);
        }
    }

    private void SaveInternal(List<EditorProject> projects)
    {
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmpPath = _path + ".tmp";
        var json = JsonSerializer.Serialize(projects, OwlJsonOptions.Default);
        File.WriteAllText(tmpPath, json);
        File.Move(tmpPath, _path, overwrite: true);
    }

    private static EditorProject Clone(EditorProject source)
    {
        var json = JsonSerializer.Serialize(source, OwlJsonOptions.Default);
        return JsonSerializer.Deserialize<EditorProject>(json, OwlJsonOptions.Default) ?? source;
    }
}
