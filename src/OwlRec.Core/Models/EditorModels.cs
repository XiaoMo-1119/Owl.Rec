namespace OwlRec.Core.Models;

public sealed class EditorSegment
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ClipId { get; set; } = string.Empty;
    public string ClipTitle { get; set; } = string.Empty;
    public string GameId { get; set; } = "generic";
    public string GameName { get; set; } = "通用遊戲";
    public string FilePath { get; set; } = string.Empty;
    public string ThumbnailPath { get; set; } = string.Empty;
    public double SourceDurationSeconds { get; set; }
    public double TrimStartSeconds { get; set; }
    public double TrimEndSeconds { get; set; }
    public double Volume { get; set; } = 1.0;
}

public sealed class EditorProject
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "新合輯專案";
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<EditorSegment> Segments { get; set; } = [];
}

public sealed class MontageExportRequest
{
    public string? ProjectId { get; set; }
    public string OutputTitle { get; set; } = string.Empty;
    public List<EditorSegment> Segments { get; set; } = [];
    public string Resolution { get; set; } = "1080p";
    public int Fps { get; set; } = 60;
    public double? TargetSizeMb { get; set; }
}
