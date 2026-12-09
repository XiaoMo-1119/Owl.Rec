using OwlRec.Core.Models;
using OwlRec.Core.Services;
using OwlRec.Core.Storage;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class StorageMigrationTests
{
    [Fact]
    public async Task MigratesVideosUpdatesDbAndEditorProjectsAndDeletesEmptyOldFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), $"owlrec_migrate_{Guid.NewGuid():N}");
        var dataDir = Path.Combine(root, "AppData");
        var oldDir = Path.Combine(root, "OldVideos");
        var newDir = Path.Combine(root, "NewVideos");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(Path.Combine(oldDir, "Teamfight Tactics"));

        var paths = new AppPaths(dataDir);
        await using var orchestrator = new OwlRecOrchestrator(paths);
        try
        {
            var settings = orchestrator.CurrentSettings;
            settings.OutputDirectory = oldDir;
            settings.OutputDirectoryIsCustom = true;
            await orchestrator.SaveSettingsAsync(settings);

            var oldClipPath = Path.Combine(oldDir, "Teamfight Tactics", "match_1.mp4");
            await File.WriteAllBytesAsync(oldClipPath, [1, 2, 3, 4, 5, 6, 7, 8]);

            var clip = new ClipRecord
            {
                Id = "clip-migrate-1",
                GameId = "tft",
                GameName = "Teamfight Tactics",
                Title = "TFT Match 1",
                FilePath = oldClipPath,
                DurationSeconds = 120,
                FileSizeBytes = 8,
                CreatedAtUtc = DateTimeOffset.UtcNow
            };
            await orchestrator.Repository.InsertClipAsync(clip);

            orchestrator.EditorProjects.SaveProject(new EditorProject
            {
                Id = "proj-1",
                Name = "Montage 1",
                Segments =
                [
                    new EditorSegment
                    {
                        Id = "seg-1",
                        ClipId = clip.Id,
                        ClipTitle = clip.Title,
                        GameId = "tft",
                        GameName = "Teamfight Tactics",
                        FilePath = oldClipPath,
                        SourceDurationSeconds = 120,
                        TrimStartSeconds = 0,
                        TrimEndSeconds = 30
                    }
                ]
            });

            var result = await orchestrator.MigrateOutputDirectoryAsync(newDir, deleteOldFolder: true);

            Assert.True(result.Success);
            Assert.Equal(1, result.MovedFiles);
            Assert.Equal(0, result.FailedFiles);
            Assert.Equal(1, result.UpdatedClipRecords);
            Assert.Equal(1, result.UpdatedEditorSegments);
            Assert.True(result.OldFolderDeleted);
            Assert.False(Directory.Exists(oldDir));

            var expectedNewClipPath = Path.Combine(newDir, "Teamfight Tactics", "match_1.mp4");
            Assert.True(File.Exists(expectedNewClipPath));

            var updatedClip = await orchestrator.Repository.GetClipByIdAsync(clip.Id);
            Assert.NotNull(updatedClip);
            Assert.Equal(expectedNewClipPath, updatedClip.FilePath);

            var updatedProject = orchestrator.EditorProjects.LoadAll().Single(p => p.Id == "proj-1");
            Assert.Equal(expectedNewClipPath, updatedProject.Segments[0].FilePath);

            Assert.Equal(newDir, orchestrator.CurrentSettings.OutputDirectory);
            Assert.True(orchestrator.CurrentSettings.OutputDirectoryIsCustom);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                try { Directory.Delete(root, recursive: true); } catch { }
            }
        }
    }

    [Fact]
    public async Task PreservesOldFolderWhenNonVideoFilesRemain()
    {
        var root = Path.Combine(Path.GetTempPath(), $"owlrec_migrate_keep_{Guid.NewGuid():N}");
        var dataDir = Path.Combine(root, "AppData");
        var oldDir = Path.Combine(root, "OldVideos");
        var newDir = Path.Combine(root, "NewVideos");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(oldDir);

        var paths = new AppPaths(dataDir);
        await using var orchestrator = new OwlRecOrchestrator(paths);
        try
        {
            var settings = orchestrator.CurrentSettings;
            settings.OutputDirectory = oldDir;
            settings.OutputDirectoryIsCustom = true;
            await orchestrator.SaveSettingsAsync(settings);

            var oldClipPath = Path.Combine(oldDir, "clip.mp4");
            var unrelatedFile = Path.Combine(oldDir, "my-notes.txt");
            await File.WriteAllBytesAsync(oldClipPath, [1, 2, 3, 4]);
            await File.WriteAllTextAsync(unrelatedFile, "do not delete me");

            var result = await orchestrator.MigrateOutputDirectoryAsync(newDir, deleteOldFolder: true);

            Assert.True(result.Success);
            Assert.Equal(1, result.MovedFiles);
            Assert.False(result.OldFolderDeleted);
            Assert.Equal("NotEmpty", result.OldFolderPreservedReason);
            Assert.True(Directory.Exists(oldDir));
            Assert.True(File.Exists(unrelatedFile));
            Assert.True(File.Exists(Path.Combine(newDir, "clip.mp4")));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                try { Directory.Delete(root, recursive: true); } catch { }
            }
        }
    }

    [Fact]
    public async Task RejectsSameDirectoryAndSubdirectoryAndIdentifiesProtectedDirectories()
    {
        var root = Path.Combine(Path.GetTempPath(), $"owlrec_migrate_guard_{Guid.NewGuid():N}");
        var dataDir = Path.Combine(root, "AppData");
        var oldDir = Path.Combine(root, "Videos");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(oldDir);

        var paths = new AppPaths(dataDir);
        await using var orchestrator = new OwlRecOrchestrator(paths);
        try
        {
            var settings = orchestrator.CurrentSettings;
            settings.OutputDirectory = oldDir;
            settings.OutputDirectoryIsCustom = true;
            await orchestrator.SaveSettingsAsync(settings);

            var sameRes = await orchestrator.MigrateOutputDirectoryAsync(oldDir, deleteOldFolder: true);
            Assert.False(sameRes.Success);
            Assert.Equal("SameDirectory", sameRes.ErrorMessage);

            var subRes = await orchestrator.MigrateOutputDirectoryAsync(Path.Combine(oldDir, "Sub"), deleteOldFolder: true);
            Assert.False(subRes.Success);
            Assert.Equal("TargetInsideSource", subRes.ErrorMessage);

            Assert.True(OwlRecOrchestrator.IsProtectedDirectory(@"C:\"));
            Assert.True(OwlRecOrchestrator.IsProtectedDirectory(Environment.GetFolderPath(Environment.SpecialFolder.Desktop)));
            Assert.True(OwlRecOrchestrator.IsProtectedDirectory(AppContext.BaseDirectory));
            Assert.False(OwlRecOrchestrator.IsProtectedDirectory(Path.Combine(AppContext.BaseDirectory, "Videos")));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                try { Directory.Delete(root, recursive: true); } catch { }
            }
        }
    }
}
