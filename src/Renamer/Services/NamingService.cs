// src/Renamer/Services/NamingService.cs
// C# 12 / WPF .NET 8 / Windows x64 / Renamer.exe

using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using Renamer.Models;

namespace Renamer.Services;

public sealed partial class NamingService
{
    public static readonly HashSet<string> PhotoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".heic"
    };

    public static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".avi", ".mkv", ".wmv", ".webm", ".m4v", ".3gp", ".mts"
    };

    public static bool IsSupportedMediaExtension(string ext)
        => PhotoExtensions.Contains(ext) || VideoExtensions.Contains(ext);

    public static MediaKind? ClassifyMediaKind(string ext)
    {
        if (PhotoExtensions.Contains(ext)) return MediaKind.Photo;
        if (VideoExtensions.Contains(ext)) return MediaKind.Video;
        return null;
    }

    public string SanitizeSlug(
        string? raw,
        string separator = "_",
        bool lowercase = true,
        bool stripAccents = true)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        string sep = string.IsNullOrEmpty(separator) ? "_" : separator;
        string normalized = raw.Trim()
            .Replace("œ", "oe", StringComparison.Ordinal)
            .Replace("Œ", "OE", StringComparison.Ordinal)
            .Replace("æ", "ae", StringComparison.Ordinal)
            .Replace("Æ", "AE", StringComparison.Ordinal)
            .Replace("ß", "ss", StringComparison.Ordinal);

        if (stripAccents)
        {
            string formD = normalized.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(formD.Length);
            foreach (char ch in formD)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                    sb.Append(ch);
            }
            normalized = sb.ToString().Normalize(NormalizationForm.FormC);
        }

        var clean = new StringBuilder(normalized.Length);
        bool lastWasSep = false;

        foreach (char ch in normalized)
        {
            if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9'))
            {
                clean.Append(lowercase ? char.ToLowerInvariant(ch) : ch);
                lastWasSep = false;
            }
            else if (ch == '-' || ch == '_')
            {
                if (!lastWasSep && clean.Length > 0)
                {
                    clean.Append(ch);
                    lastWasSep = true;
                }
            }
            else
            {
                if (!lastWasSep && clean.Length > 0)
                {
                    clean.Append(sep);
                    lastWasSep = true;
                }
            }
        }

        return clean.ToString().Trim('_', '-');
    }

    public (DateTime Date, string Source) ExtractMediaDate(string filePath)
    {
        string ext = Path.GetExtension(filePath);
        if (PhotoExtensions.Contains(ext))
        {
            try
            {
                using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                if (decoder.Frames.Count > 0 && decoder.Frames[0].Metadata is BitmapMetadata meta &&
                    !string.IsNullOrWhiteSpace(meta.DateTaken))
                {
                    if (DateTime.TryParse(meta.DateTaken, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out var exifDate) ||
                        DateTime.TryParse(meta.DateTaken, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out exifDate))
                    {
                        return (exifDate, "EXIF");
                    }
                }
            }
            catch
            {
                // Ignore malformed EXIF and fall through.
            }
        }

        string stem = Path.GetFileNameWithoutExtension(filePath);
        var match = FilenameDateRegex().Match(stem);
        if (match.Success &&
            int.TryParse(match.Groups["y"].Value, out int y) &&
            int.TryParse(match.Groups["m"].Value, out int m) &&
            int.TryParse(match.Groups["d"].Value, out int d) &&
            y >= 1995 && y <= 2099 && m >= 1 && m <= 12 && d >= 1 && d <= 31)
        {
            try
            {
                return (new DateTime(y, m, d), "Nom fichier");
            }
            catch
            {
                // Ignore invalid calendar dates.
            }
        }

        try
        {
            return (File.GetLastWriteTime(filePath), "Date fichier");
        }
        catch
        {
            return (DateTime.Today, "Aujourd'hui");
        }
    }

    public static string SanitizeFolderSegment(string? rawFolderName)
    {
        if (string.IsNullOrWhiteSpace(rawFolderName))
            return string.Empty;

        string trimmed = rawFolderName.Trim().Trim('\\', '/');
        if (trimmed is "." or ".." ||
            string.IsNullOrWhiteSpace(trimmed) ||
            trimmed.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).Any(s => s.Trim() is "." or ".."))
        {
            return string.Empty;
        }

        char[] invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(trimmed.Length);
        bool prevSpace = false;

        foreach (char ch in trimmed)
        {
            if (ch == '\\' || ch == '/' || ch == ':' || Array.IndexOf(invalid, ch) >= 0)
            {
                if (!prevSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else if (char.IsWhiteSpace(ch))
            {
                if (!prevSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(ch);
                prevSpace = false;
            }
        }

        string clean = sb.ToString().Trim().Trim('.');
        if (clean is "." or ".." || clean.Length == 0)
            return string.Empty;

        return clean.Length > 60 ? clean[..60].Trim() : clean;
    }

    public static string ResolveTargetDirectory(MediaItem item, RenameOptions options)
    {
        if (options.SortIntoFolders &&
            !string.IsNullOrWhiteSpace(item.RootFolder) &&
            !string.IsNullOrWhiteSpace(item.TargetFolder))
        {
            string cleanFolder = SanitizeFolderSegment(item.TargetFolder);
            if (!string.IsNullOrEmpty(cleanFolder))
            {
                string rootFull = Path.GetFullPath(item.RootFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string candidate = Path.GetFullPath(Path.Combine(rootFull, cleanFolder));
                if (candidate.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return candidate;
            }
        }

        return item.DirectoryPath;
    }

    public void RecomputeInPlaceTargets(IList<MediaItem> items, RenameOptions options)
    {
        var checkedSourceSet = new HashSet<string>(
            items.Where(i => i.IsChecked && !string.IsNullOrWhiteSpace(i.SourcePath))
                 .Select(i => Path.GetFullPath(i.SourcePath)),
            StringComparer.OrdinalIgnoreCase);

        var dirsToInspect = items
            .Select(i => i.DirectoryPath)
            .Concat(items.Select(i => ResolveTargetDirectory(i, options)))
            .Where(d => !string.IsNullOrWhiteSpace(d) && Directory.Exists(d))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        var reservedOnDisk = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string dir in dirsToInspect)
        {
            try
            {
                foreach (string existing in Directory.EnumerateFiles(dir))
                {
                    string full = Path.GetFullPath(existing);
                    if (!checkedSourceSet.Contains(full))
                        reservedOnDisk.Add(full);
                }
            }
            catch
            {
                // Non-fatal if directory enumeration fails.
            }
        }

        var assignedFullPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dirCounters = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in items)
        {
            if (!item.IsChecked)
            {
                item.ProposedFileName = item.OriginalFileName;
                item.ProposedFullPath = item.SourcePath;
                if (item.Status != MediaItemStatus.Executed)
                {
                    item.Status = MediaItemStatus.Unchanged;
                    item.StatusDetail = "Non coché";
                }
                continue;
            }

            string dir = ResolveTargetDirectory(item, options);
            string ext = string.IsNullOrWhiteSpace(item.Extension) ? ".dat" : item.Extension.ToLowerInvariant();
            if (!ext.StartsWith('.')) ext = "." + ext;

            if (options.Style == RenamePatternStyle.CleanOriginalName)
            {
                string cleanStem = BuildCleanOriginalStem(item, options);
                string candidate = $"{cleanStem}{ext}";
                string candidateFull = Path.Combine(dir, candidate);

                int suffix = 2;
                while (assignedFullPaths.Contains(candidateFull) || reservedOnDisk.Contains(candidateFull))
                {
                    candidate = $"{cleanStem}{options.Separator}{suffix.ToString(new string('0', options.CounterDigits), CultureInfo.InvariantCulture)}{ext}";
                    candidateFull = Path.Combine(dir, candidate);
                    suffix++;
                }

                assignedFullPaths.Add(candidateFull);
                item.ProposedFileName = candidate;
                item.ProposedFullPath = candidateFull;
            }
            else
            {
                string stemBase = BuildPatternStem(item, options);
                int counter = dirCounters.TryGetValue(dir, out int cur) ? cur : 1;

                string candidate;
                string candidateFull;
                while (true)
                {
                    string idxToken = counter.ToString(new string('0', options.CounterDigits), CultureInfo.InvariantCulture);
                    string fullStem = string.IsNullOrEmpty(stemBase)
                        ? idxToken
                        : $"{stemBase}{options.Separator}{idxToken}";
                    candidate = $"{fullStem}{ext}";
                    candidateFull = Path.Combine(dir, candidate);

                    if (!assignedFullPaths.Contains(candidateFull) && !reservedOnDisk.Contains(candidateFull))
                    {
                        assignedFullPaths.Add(candidateFull);
                        dirCounters[dir] = counter + 1;
                        break;
                    }
                    counter++;
                }

                item.ProposedFileName = candidate;
                item.ProposedFullPath = candidateFull;
            }

            bool unchanged = string.IsNullOrWhiteSpace(item.SourcePath) || string.IsNullOrWhiteSpace(item.ProposedFullPath)
                ? string.Equals(item.OriginalFileName, item.ProposedFileName, StringComparison.Ordinal)
                : string.Equals(Path.GetFullPath(item.SourcePath), Path.GetFullPath(item.ProposedFullPath), StringComparison.Ordinal);

            if (unchanged)
            {
                item.Status = MediaItemStatus.Unchanged;
                item.StatusDetail = "Déjà conforme";
            }
            else
            {
                item.Status = MediaItemStatus.Ready;
                item.StatusDetail = "Prêt à renommer";
            }
        }
    }

    private string BuildCleanOriginalStem(MediaItem item, RenameOptions options)
    {
        string rawStem = Path.GetFileNameWithoutExtension(item.OriginalFileName);
        string cleaned = SanitizeSlug(rawStem, options.Separator, options.LowercaseOnly, options.StripAccents);
        string label = SanitizeSlug(item.CustomLabel, options.Separator, options.LowercaseOnly, options.StripAccents);

        if (!string.IsNullOrEmpty(label))
        {
            string combined = string.IsNullOrEmpty(cleaned) ? label : $"{cleaned}{options.Separator}{label}";
            return TruncateStem(combined, 120);
        }

        return TruncateStem(string.IsNullOrEmpty(cleaned) ? "media" : cleaned, 120);
    }

    private string BuildPatternStem(MediaItem item, RenameOptions options)
    {
        string innerSep = options.Separator == "-" ? "_" : "-";
        string dateToken = item.DetectedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string prefixToken = SanitizeSlug(options.Prefix.Replace('_', ' ').Replace('-', ' '), innerSep, options.LowercaseOnly, options.StripAccents);
        string labelToken = SanitizeSlug(item.CustomLabel.Replace('_', ' ').Replace('-', ' '), innerSep, options.LowercaseOnly, options.StripAccents);

        var parts = new List<string>();
        switch (options.Style)
        {
            case RenamePatternStyle.DatePrefixCounter:
                parts.Add(dateToken);
                if (!string.IsNullOrEmpty(prefixToken)) parts.Add(prefixToken);
                if (!string.IsNullOrEmpty(labelToken)) parts.Add(labelToken);
                break;

            case RenamePatternStyle.PrefixDateCounter:
                if (!string.IsNullOrEmpty(prefixToken)) parts.Add(prefixToken);
                parts.Add(dateToken);
                if (!string.IsNullOrEmpty(labelToken)) parts.Add(labelToken);
                break;

            case RenamePatternStyle.PrefixCounter:
                if (!string.IsNullOrEmpty(prefixToken)) parts.Add(prefixToken);
                if (!string.IsNullOrEmpty(labelToken)) parts.Add(labelToken);
                break;
        }

        return TruncateStem(string.Join(options.Separator, parts), 120);
    }

    private static string TruncateStem(string stem, int maxLength)
    {
        if (stem.Length <= maxLength)
            return stem;
        string cut = stem[..maxLength].TrimEnd('_', '-');
        return string.IsNullOrEmpty(cut) ? stem[..maxLength] : cut;
    }

    [GeneratedRegex(@"(?<!\d)(?<y>20\d{2})[-_]?(?<m>0[1-9]|1[0-2])[-_]?(?<d>0[1-9]|[12]\d|3[01])", RegexOptions.CultureInvariant)]
    private static partial Regex FilenameDateRegex();
}
