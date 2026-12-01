// src/Renamer/Services/UninstallService.cs
// C# 12 / WPF .NET 8 / Windows x64 / Renamer.exe

using System.Diagnostics;
using System.IO;
using System.Text;

namespace Renamer.Services;

public sealed class UninstallService
{
    public static string StandardInstallDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs",
        "Renamer");

    public static string AppDataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Renamer");

    public static string DesktopShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        "Renamer.lnk");

    public static string StartMenuShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        "Renamer.lnk");

    /// <summary>
    /// Removes AI models, shortcuts, AppData, and the dedicated install directory directly in C#,
    /// then runs a minimal plain post-exit cleanup for the moved temp file and .NET single-file cache.
    /// </summary>
    public void ExecuteCompleteUninstall(LocalAiService aiService, string? overrideExePath = null, bool launchPostExitCleanup = true)
    {
        aiService.StopServer();
        bool isRealAppRun = overrideExePath is null;

        string originalCwd = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = Path.GetTempPath();
        }
        catch
        {
            // Ignore if Temp path is unavailable.
        }

        string? exePath = overrideExePath ?? Environment.ProcessPath;
        string? exeDir = string.IsNullOrEmpty(exePath) ? null : Path.GetDirectoryName(exePath);

        // Terminate any lingering llama-server inside our install or AppData AI folder so files unlock cleanly.
        KillScopedLlamaServers(isRealAppRun
            ? [exeDir, AppDataDirectory, StandardInstallDirectory]
            : [exeDir]);

        if (isRealAppRun)
        {
            TryDeleteFile(DesktopShortcutPath);
            TryDeleteFile(StartMenuShortcutPath);
        }

        bool hadAiDir = false;
        if (!string.IsNullOrEmpty(exeDir))
        {
            string sidecarAi = Path.Combine(exeDir, "ai");
            hadAiDir = Directory.Exists(sidecarAi);
            TryDeleteDirectoryWithRetries(sidecarAi, attempts: 4, delayMs: 80);
        }

        if (isRealAppRun)
        {
            TryDeleteDirectoryWithRetries(AppDataDirectory, attempts: 4, delayMs: 80);
            TryDeleteDirectoryWithRetries(Path.Combine(Path.GetTempPath(), ".net", "Renamer-Setup"), attempts: 2, delayMs: 50);
        }

        string? fileToDeleteAfterExit = exePath;
        if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
        {
            string? movedPath = TryMoveExecutableForRemoval(exePath, exeDir);
            if (!string.IsNullOrEmpty(movedPath))
                fileToDeleteAfterExit = movedPath;
        }

        bool exeDirSafeToRemove = false;
        if (!string.IsNullOrEmpty(exeDir))
        {
            exeDirSafeToRemove = CanRemoveInstallFolder(exeDir, hadAiDir);
            if (exeDirSafeToRemove)
                TryDeleteDirectoryWithRetries(exeDir, attempts: 6, delayMs: 100);
        }

        if (isRealAppRun && CanRemoveInstallFolder(StandardInstallDirectory, hadAiSubfolder: true))
            TryDeleteDirectoryWithRetries(StandardInstallDirectory, attempts: 4, delayMs: 80);

        if (launchPostExitCleanup)
            SchedulePostExitTempCleanup(fileToDeleteAfterExit, exeDirSafeToRemove ? exeDir : null);
        else
        {
            if (!string.IsNullOrEmpty(fileToDeleteAfterExit) &&
                !string.Equals(fileToDeleteAfterExit, exePath, StringComparison.OrdinalIgnoreCase))
            {
                TryDeleteFile(fileToDeleteAfterExit);
            }
            try
            {
                if (Directory.Exists(originalCwd))
                    Environment.CurrentDirectory = originalCwd;
            }
            catch { }
        }
    }

    public static bool IsDedicatedInstallFolder(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || IsProtectedUserOrSystemFolder(folderPath))
            return false;

        string full = Path.GetFullPath(folderPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string stdFull = Path.GetFullPath(StandardInstallDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(full, stdFull, StringComparison.OrdinalIgnoreCase))
            return true;

        string leaf = Path.GetFileName(full);
        return string.Equals(leaf, "Renamer", StringComparison.OrdinalIgnoreCase);
    }

    public static bool CanRemoveInstallFolder(string? folderPath, bool hadAiSubfolder)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || IsProtectedUserOrSystemFolder(folderPath))
            return false;

        if (IsDedicatedInstallFolder(folderPath))
            return true;

        if (!hadAiSubfolder || !Directory.Exists(folderPath))
            return false;

        try
        {
            return !Directory.EnumerateFileSystemEntries(folderPath).Any();
        }
        catch
        {
            return false;
        }
    }

    private static bool IsProtectedUserOrSystemFolder(string folderPath)
    {
        string full = Path.GetFullPath(folderPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string? root = Path.GetPathRoot(full)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            return true;

        var protectedDirs = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            Path.GetTempPath()
        };

        return protectedDirs
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Select(d => Path.GetFullPath(d).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            .Any(d => string.Equals(full, d, StringComparison.OrdinalIgnoreCase));
    }

    public static string BuildPostExitCleanupCommand(string? fileToDelete, string? emptyInstallDirToPrune)
    {
        var steps = new List<string> { "timeout /t 2 /nobreak >nul" };

        if (!string.IsNullOrWhiteSpace(fileToDelete))
            steps.Add($"del /f /q \"{fileToDelete}\" 2>nul");

        string netAppDir = Path.Combine(Path.GetTempPath(), ".net", "Renamer");
        string netSetupDir = Path.Combine(Path.GetTempPath(), ".net", "Renamer-Setup");
        steps.Add($"if exist \"{netAppDir}\" rd /s /q \"{netAppDir}\" 2>nul");
        steps.Add($"if exist \"{netSetupDir}\" rd /s /q \"{netSetupDir}\" 2>nul");

        if (!string.IsNullOrWhiteSpace(emptyInstallDirToPrune) && !IsProtectedUserOrSystemFolder(emptyInstallDirToPrune))
            steps.Add($"if exist \"{emptyInstallDirToPrune}\" rd \"{emptyInstallDirToPrune}\" 2>nul");

        return "/d /c \"" + string.Join(" & ", steps) + "\"";
    }

    private static string? TryMoveExecutableForRemoval(string exePath, string? exeDir)
    {
        string tempRoot = Path.GetTempPath();
        string? exeRoot = Path.GetPathRoot(exePath);
        string? tempRootDrive = Path.GetPathRoot(tempRoot);

        if (!string.IsNullOrEmpty(exeRoot) &&
            string.Equals(exeRoot, tempRootDrive, StringComparison.OrdinalIgnoreCase))
        {
            string dst = Path.Combine(tempRoot, $"Renamer_cleanup_{Guid.NewGuid():N}.tmp");
            try
            {
                File.Move(exePath, dst);
                return dst;
            }
            catch
            {
                // Fall through to parent attempt.
            }
        }

        string? parentDir = string.IsNullOrEmpty(exeDir) ? null : Path.GetDirectoryName(exeDir);
        if (!string.IsNullOrEmpty(parentDir) && Directory.Exists(parentDir))
        {
            string dst = Path.Combine(parentDir, $".renamer_cleanup_{Guid.NewGuid():N}.tmp");
            try
            {
                File.Move(exePath, dst);
                return dst;
            }
            catch
            {
                // Fall back to deleting original path post-exit.
            }
        }

        return null;
    }

    private static void SchedulePostExitTempCleanup(string? fileToDelete, string? emptyInstallDirToPrune)
    {
        string args = BuildPostExitCleanupCommand(fileToDelete, emptyInstallDirToPrune);

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = args,
                WorkingDirectory = Path.GetTempPath(),
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Minimized
            };
            Process.Start(psi);
        }
        catch
        {
            // Install files and shortcuts were already removed natively in C#.
        }
    }

    private static void KillScopedLlamaServers(IEnumerable<string?> folders)
    {
        var roots = folders
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => Path.GetFullPath(f!).TrimEnd('\\') + "\\")
            .ToList();

        foreach (var proc in Process.GetProcessesByName("llama-server"))
        {
            try
            {
                string? modulePath = proc.MainModule?.FileName;
                if (!string.IsNullOrEmpty(modulePath) &&
                    roots.Any(r => modulePath.StartsWith(r, StringComparison.OrdinalIgnoreCase)))
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(2000);
                }
            }
            catch
            {
                // Access denied or already exited.
            }
            finally
            {
                proc.Dispose();
            }
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Ignore locked non-critical files.
        }
    }

    private static void TryDeleteDirectoryWithRetries(string path, int attempts, int delayMs)
    {
        for (int i = 0; i < attempts; i++)
        {
            try
            {
                if (!Directory.Exists(path))
                    return;

                ClearReadOnlyAttributes(path);
                Directory.Delete(path, recursive: true);
                if (!Directory.Exists(path))
                    return;
            }
            catch
            {
                if (i + 1 < attempts)
                    Thread.Sleep(delayMs);
            }
        }
    }

    private static void ClearReadOnlyAttributes(string rootDir)
    {
        try
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(rootDir, "*", SearchOption.AllDirectories))
            {
                FileAttributes attrs = File.GetAttributes(entry);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(entry, attrs & ~FileAttributes.ReadOnly);
            }

            FileAttributes dirAttrs = File.GetAttributes(rootDir);
            if ((dirAttrs & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(rootDir, dirAttrs & ~FileAttributes.ReadOnly);
        }
        catch
        {
            // Ignore attribute errors.
        }
    }
}
