// src/Renamer/Services/FileExecutionService.cs
// C# 12 / WPF .NET 8 / Windows x64 / Renamer.exe

using System.IO;
using Renamer.Models;

namespace Renamer.Services;

public sealed class FileExecutionService
{
    private sealed record StagedRename(MediaItem? Item, string OriginalPath, string TempPath, string TargetPath);

    public async Task<(RenameBatchManifest Manifest, List<(MediaItem Item, string Error)> Errors)> RenameInPlaceAsync(
        IReadOnlyList<MediaItem> items,
        string rootFolder,
        IProgress<(int Done, int Total, string CurrentName)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var manifest = new RenameBatchManifest { FolderPath = rootFolder };
        var errors = new List<(MediaItem Item, string Error)>();

        var actionable = items
            .Where(i => i.IsChecked &&
                        i.Status == MediaItemStatus.Ready &&
                        !string.Equals(i.SourcePath, i.ProposedFullPath, StringComparison.Ordinal))
            .ToList();

        if (actionable.Count == 0)
            return (manifest, errors);

        await Task.Run(() =>
        {
            var staged = new List<StagedRename>(actionable.Count);

            for (int i = 0; i < actionable.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = actionable[i];
                progress?.Report((i + 1, actionable.Count * 2, item.OriginalFileName));

                try
                {
                    if (!File.Exists(item.SourcePath))
                        throw new FileNotFoundException("Fichier introuvable.", item.SourcePath);

                    string dir = item.DirectoryPath;
                    string ext = Path.GetExtension(item.SourcePath);
                    string tmpPath = Path.Combine(dir, $".renamer_tmp_{Guid.NewGuid():N}{ext}");

                    MoveFileWithRetry(item.SourcePath, tmpPath);
                    staged.Add(new StagedRename(item, item.SourcePath, tmpPath, item.ProposedFullPath));
                }
                catch (Exception ex)
                {
                    item.Status = MediaItemStatus.Error;
                    item.StatusDetail = ex.Message;
                    errors.Add((item, ex.Message));
                }
            }

            for (int i = 0; i < staged.Count; i++)
            {
                var entry = staged[i];
                var item = entry.Item!;
                progress?.Report((actionable.Count + i + 1, actionable.Count * 2, item.ProposedFileName));

                try
                {
                    if (File.Exists(entry.TargetPath))
                        throw new IOException($"Un fichier existe déjà : {Path.GetFileName(entry.TargetPath)}");

                    string? targetParent = Path.GetDirectoryName(entry.TargetPath);
                    if (!string.IsNullOrEmpty(targetParent))
                        Directory.CreateDirectory(targetParent);

                    MoveFileWithRetry(entry.TempPath, entry.TargetPath);

                    item.SourcePath = entry.TargetPath;
                    item.OriginalFileName = Path.GetFileName(entry.TargetPath);
                    item.TargetFolder = item.RelativeSubFolder == "." ? string.Empty : item.RelativeSubFolder;
                    item.Status = MediaItemStatus.Executed;
                    item.StatusDetail = "Renommé ✓";

                    manifest.Records.Add(new RenameRecord
                    {
                        OldPath = entry.OriginalPath,
                        NewPath = entry.TargetPath
                    });
                }
                catch (Exception ex)
                {
                    try
                    {
                        if (File.Exists(entry.TempPath) && !File.Exists(entry.OriginalPath))
                            File.Move(entry.TempPath, entry.OriginalPath);
                    }
                    catch
                    {
                        // Keep temp file intact if restore fails.
                    }

                    item.Status = MediaItemStatus.Error;
                    item.StatusDetail = ex.Message;
                    errors.Add((item, ex.Message));
                }
            }
        }, cancellationToken);

        return (manifest, errors);
    }

    public async Task<(int RevertedCount, List<string> Errors)> RollbackBatchAsync(
        RenameBatchManifest manifest,
        IReadOnlyCollection<MediaItem>? loadedItems = null)
    {
        int reverted = 0;
        var errors = new List<string>();

        var itemByPath = new Dictionary<string, MediaItem>(StringComparer.OrdinalIgnoreCase);
        if (loadedItems is not null)
        {
            foreach (var it in loadedItems)
                itemByPath[Path.GetFullPath(it.SourcePath)] = it;
        }

        await Task.Run(() =>
        {
            var staged = new List<StagedRename>(manifest.Records.Count);

            for (int i = manifest.Records.Count - 1; i >= 0; i--)
            {
                var rec = manifest.Records[i];
                try
                {
                    if (!File.Exists(rec.NewPath))
                    {
                        errors.Add($"Introuvable : {Path.GetFileName(rec.NewPath)}");
                        continue;
                    }

                    string dir = Path.GetDirectoryName(rec.NewPath) ?? string.Empty;
                    string ext = Path.GetExtension(rec.NewPath);
                    string tmpPath = Path.Combine(dir, $".renamer_undo_{Guid.NewGuid():N}{ext}");
                    MoveFileWithRetry(rec.NewPath, tmpPath);

                    itemByPath.TryGetValue(Path.GetFullPath(rec.NewPath), out var matched);
                    staged.Add(new StagedRename(matched, rec.NewPath, tmpPath, rec.OldPath));
                }
                catch (Exception ex)
                {
                    errors.Add($"{Path.GetFileName(rec.NewPath)} : {ex.Message}");
                }
            }

            foreach (var entry in staged)
            {
                try
                {
                    if (File.Exists(entry.TargetPath))
                    {
                        if (File.Exists(entry.TempPath) && !File.Exists(entry.OriginalPath))
                            File.Move(entry.TempPath, entry.OriginalPath);
                        errors.Add($"Collision à la restauration : {Path.GetFileName(entry.TargetPath)}");
                        continue;
                    }

                    string? origParent = Path.GetDirectoryName(entry.TargetPath);
                    if (!string.IsNullOrEmpty(origParent))
                        Directory.CreateDirectory(origParent);

                    MoveFileWithRetry(entry.TempPath, entry.TargetPath);
                    reverted++;

                    if (entry.Item is not null)
                    {
                        entry.Item.SourcePath = entry.TargetPath;
                        entry.Item.OriginalFileName = Path.GetFileName(entry.TargetPath);
                        entry.Item.TargetFolder = entry.Item.RelativeSubFolder == "." ? string.Empty : entry.Item.RelativeSubFolder;
                        entry.Item.Status = MediaItemStatus.RolledBack;
                        entry.Item.StatusDetail = "Annulé";
                    }
                }
                catch (Exception ex)
                {
                    errors.Add($"{Path.GetFileName(entry.TargetPath)} : {ex.Message}");
                }
            }
        });

        return (reverted, errors);
    }

    private static void MoveFileWithRetry(string sourcePath, string destinationPath)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(sourcePath, destinationPath);
                return;
            }
            catch (IOException) when (attempt < 3)
            {
                Thread.Sleep(70);
            }
        }
    }
}
