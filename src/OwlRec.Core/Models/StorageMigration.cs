namespace OwlRec.Core.Models;

public sealed record StorageMigrationProgress(
    string Phase,
    int Percent,
    int CompletedFiles,
    int TotalFiles,
    long BytesCopied,
    long TotalBytes,
    string? CurrentFile = null);

public sealed record StorageMigrationResult(
    bool Success,
    string? ErrorMessage,
    string OldDirectory,
    string NewDirectory,
    int MovedFiles,
    int SkippedFiles,
    int FailedFiles,
    int UpdatedClipRecords,
    int UpdatedEditorSegments,
    bool OldFolderDeleted,
    string? OldFolderPreservedReason);
