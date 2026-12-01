// src/Renamer/Services/GitHubUpdateService.cs
// C# 12 / .NET 8 / Windows x64 / Shared GitHub Releases updater (Renamer.exe & Renamer-Setup.exe)

using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace Renamer.Services;

public sealed record ReleaseAssetInfo(
    Version Version,
    string TagName,
    string DownloadUrl,
    long SizeBytes,
    string? Sha256Hex);

public sealed record ReleaseCheckResult(
    ReleaseAssetInfo? Release,
    bool NetworkReachable,
    string? DiagnosticMessage);

public static class GitHubUpdateService
{
    public const string RepoOwner = "julo1847";
    public const string RepoName = "Renamer";
    public const string ExeAssetName = "Renamer.exe";
    public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    public const string ReleasesPageUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";

    public static Version CurrentAppVersion
    {
        get
        {
            Version? asmVer = typeof(GitHubUpdateService).Assembly.GetName().Version;
            return asmVer is null ? new Version(1, 0, 0) : NormalizeVersion(asmVer);
        }
    }

    public static Version NormalizeVersion(Version version)
        => new(Math.Max(0, version.Major), Math.Max(0, version.Minor), Math.Max(0, version.Build));

    public static bool IsNewerVersion(Version candidate, Version current)
        => NormalizeVersion(candidate) > NormalizeVersion(current);

    public static bool TryParseTagVersion(string? tag, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(tag))
            return false;

        string clean = tag.Trim();
        if (clean.StartsWith('v') || clean.StartsWith('V'))
            clean = clean[1..].Trim();

        int metaIdx = clean.IndexOfAny(['-', '+', ' ']);
        if (metaIdx > 0)
            clean = clean[..metaIdx];

        if (Version.TryParse(clean, out Version? parsed))
        {
            version = NormalizeVersion(parsed);
            return true;
        }

        if (int.TryParse(clean, out int singleMajor) && singleMajor >= 0)
        {
            version = new Version(singleMajor, 0, 0);
            return true;
        }

        return false;
    }

    public static ReleaseAssetInfo? ParseLatestReleaseJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return null;

        if (root.TryGetProperty("draft", out JsonElement draftEl) && draftEl.ValueKind == JsonValueKind.True)
            return null;
        if (root.TryGetProperty("prerelease", out JsonElement preEl) && preEl.ValueKind == JsonValueKind.True)
            return null;

        string? tagName = root.TryGetProperty("tag_name", out JsonElement tagEl) ? tagEl.GetString() : null;
        if (!TryParseTagVersion(tagName, out Version version))
            return null;

        if (!root.TryGetProperty("assets", out JsonElement assetsEl) || assetsEl.ValueKind != JsonValueKind.Array)
            return null;

        foreach (JsonElement asset in assetsEl.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object)
                continue;

            string? name = asset.TryGetProperty("name", out JsonElement nameEl) ? nameEl.GetString() : null;
            if (!string.Equals(name, ExeAssetName, StringComparison.OrdinalIgnoreCase))
                continue;

            string? downloadUrl = asset.TryGetProperty("browser_download_url", out JsonElement urlEl) ? urlEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(downloadUrl) || !Uri.TryCreate(downloadUrl, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps)
                continue;

            long sizeBytes = asset.TryGetProperty("size", out JsonElement sizeEl) && sizeEl.TryGetInt64(out long s) ? s : 0L;
            string? digest = asset.TryGetProperty("digest", out JsonElement digEl) ? digEl.GetString() : null;
            string? sha256Hex = ExtractSha256Hex(digest);

            return new ReleaseAssetInfo(version, tagName!.Trim(), downloadUrl, sizeBytes, sha256Hex);
        }

        return null;
    }

    public static async Task<ReleaseCheckResult> CheckLatestReleaseAsync(HttpClient client, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(7));

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
            req.Headers.UserAgent.ParseAdd($"{RepoName}/{CurrentAppVersion.ToString(3)}");
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseContentRead, timeoutCts.Token);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                return new ReleaseCheckResult(null, NetworkReachable: true, DiagnosticMessage: "Aucune release publiée sur GitHub pour l'instant.");

            if (!resp.IsSuccessStatusCode)
                return new ReleaseCheckResult(null, NetworkReachable: true, DiagnosticMessage: $"Réponse GitHub HTTP {(int)resp.StatusCode}.");

            string json = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
            ReleaseAssetInfo? asset = ParseLatestReleaseJson(json);
            if (asset is null)
                return new ReleaseCheckResult(null, NetworkReachable: true, DiagnosticMessage: "Release trouvée sans fichier Renamer.exe.");

            return new ReleaseCheckResult(asset, NetworkReachable: true, DiagnosticMessage: null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new ReleaseCheckResult(null, NetworkReachable: false, DiagnosticMessage: ex.Message);
        }
    }

    public static async Task DownloadAndVerifyExeAsync(
        HttpClient client,
        ReleaseAssetInfo release,
        string destExePath,
        IProgress<(int Percent, string Message)>? progress,
        CancellationToken ct,
        long minimumBytes = 1_000_000)
    {
        string fullDest = Path.GetFullPath(destExePath);
        string? destDir = Path.GetDirectoryName(fullDest);
        if (!string.IsNullOrEmpty(destDir))
            Directory.CreateDirectory(destDir);

        string tempDownloadPath = fullDest + ".download";
        try
        {
            await AiModelCatalog.DownloadFileAsync(
                client,
                release.DownloadUrl,
                tempDownloadPath,
                $"Téléchargement Renamer {release.TagName}",
                progress,
                ct);

            VerifyExecutableFile(tempDownloadPath, release.Sha256Hex, minimumBytes);
            File.Move(tempDownloadPath, fullDest, overwrite: true);
        }
        catch
        {
            TryDeleteQuietly(tempDownloadPath);
            throw;
        }
    }

    public static void VerifyExecutableFile(string filePath, string? expectedSha256Hex, long minimumBytes = 1_000_000)
    {
        var fi = new FileInfo(filePath);
        if (!fi.Exists || fi.Length < minimumBytes)
            throw new InvalidDataException("Le fichier Renamer.exe téléchargé est incomplet ou trop petit.");

        Span<byte> header = stackalloc byte[2];
        using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            int read = fs.Read(header);
            if (read < 2 || header[0] != (byte)'M' || header[1] != (byte)'Z')
                throw new InvalidDataException("Le fichier téléchargé n'est pas un exécutable Windows valide (en-tête MZ manquant).");

            if (!string.IsNullOrWhiteSpace(expectedSha256Hex))
            {
                fs.Position = 0;
                byte[] actualHash = SHA256.HashData(fs);
                string actualHex = Convert.ToHexString(actualHash);
                if (!string.Equals(actualHex, expectedSha256Hex.Trim(), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Échec de vérification SHA-256 du fichier Renamer.exe téléchargé.");
            }
        }
    }

    /// <summary>
    /// Swaps the currently running Renamer.exe in place without touching the ai\ models folder or shortcuts,
    /// launches the updated executable, and schedules simple minimized cmd cleanup for the old temp binary.
    /// </summary>
    public static void ApplySelfUpdateAndRelaunch(
        string currentExePath,
        string downloadedNewExePath,
        bool relaunchUpdatedApp = true,
        bool schedulePostExitCleanup = true)
    {
        string fullCurrent = Path.GetFullPath(currentExePath);
        string fullNew = Path.GetFullPath(downloadedNewExePath);
        if (!File.Exists(fullCurrent))
            throw new FileNotFoundException("Exécutable actuel introuvable.", fullCurrent);
        if (!File.Exists(fullNew))
            throw new FileNotFoundException("Nouvel exécutable introuvable.", fullNew);

        string backupOldPath = BuildOldBinaryBackupPath(fullCurrent);

        File.Move(fullCurrent, backupOldPath, overwrite: true);
        try
        {
            File.Move(fullNew, fullCurrent, overwrite: true);
        }
        catch
        {
            if (!File.Exists(fullCurrent) && File.Exists(backupOldPath))
            {
                try { File.Move(backupOldPath, fullCurrent, overwrite: true); } catch { }
            }
            throw;
        }

        if (relaunchUpdatedApp)
        {
            string? workDir = Path.GetDirectoryName(fullCurrent);
            Process.Start(new ProcessStartInfo
            {
                FileName = fullCurrent,
                WorkingDirectory = string.IsNullOrEmpty(workDir) ? Environment.CurrentDirectory : workDir,
                UseShellExecute = true
            });
        }

        if (schedulePostExitCleanup)
            ScheduleBackupDeletion(backupOldPath);
    }

    public static void CleanupStaleUpdateArtifacts(string? currentExeDir)
    {
        try
        {
            string tempDir = Path.GetTempPath();
            foreach (string oldTemp in Directory.EnumerateFiles(tempDir, "Renamer_old_*.tmp"))
                TryDeleteQuietly(oldTemp);
        }
        catch
        {
            // Ignore temp cleanup errors.
        }

        if (string.IsNullOrWhiteSpace(currentExeDir) || !Directory.Exists(currentExeDir))
            return;

        try
        {
            foreach (string stale in Directory.EnumerateFiles(currentExeDir, ".renamer_old_*.tmp"))
                TryDeleteQuietly(stale);
            foreach (string partial in Directory.EnumerateFiles(currentExeDir, "Renamer.exe.update*"))
                TryDeleteQuietly(partial);
        }
        catch
        {
            // Ignore app dir cleanup errors.
        }
    }

    private static string? ExtractSha256Hex(string? digest)
    {
        if (string.IsNullOrWhiteSpace(digest))
            return null;

        string clean = digest.Trim();
        if (clean.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            clean = clean["sha256:".Length..].Trim();

        return clean.Length == 64 && clean.All(Uri.IsHexDigit) ? clean : null;
    }

    private static string BuildOldBinaryBackupPath(string currentExePath)
    {
        string tempRoot = Path.GetTempPath();
        string? exeRoot = Path.GetPathRoot(currentExePath);
        string? tempRootDrive = Path.GetPathRoot(tempRoot);

        if (!string.IsNullOrEmpty(exeRoot) &&
            string.Equals(exeRoot, tempRootDrive, StringComparison.OrdinalIgnoreCase))
        {
            return Path.Combine(tempRoot, $"Renamer_old_{Guid.NewGuid():N}.tmp");
        }

        string exeDir = Path.GetDirectoryName(currentExePath) ?? tempRoot;
        return Path.Combine(exeDir, $".renamer_old_{Guid.NewGuid():N}.tmp");
    }

    private static void ScheduleBackupDeletion(string backupOldPath)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/d /c \"timeout /t 2 /nobreak >nul & del /f /q \"{backupOldPath}\" 2>nul\"",
                WorkingDirectory = Path.GetTempPath(),
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Minimized
            });
        }
        catch
        {
            // Next app launch will clean up Renamer_old_*.tmp from Temp automatically.
        }
    }

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Ignore cleanup errors on locked temporary files.
        }
    }
}
