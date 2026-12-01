// src/Renamer.Setup/App.xaml.cs
// C# 12 / WPF .NET 8 / Windows x64 / Renamer-Setup.exe

using System.IO;
using System.Net.Http;
using System.Windows;
using Renamer.Services;

namespace Renamer.Setup;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Contains("--silent", StringComparer.OrdinalIgnoreCase))
        {
            string targetDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs",
                "Renamer");
            string? requestedAiId = null;

            for (int i = 0; i < e.Args.Length - 1; i++)
            {
                if (e.Args[i].Equals("--dir", StringComparison.OrdinalIgnoreCase))
                    targetDir = e.Args[i + 1];
                else if (e.Args[i].Equals("--ai", StringComparison.OrdinalIgnoreCase))
                    requestedAiId = e.Args[i + 1];
            }

            bool includeBundledAi = !e.Args.Contains("--no-ai", StringComparer.OrdinalIgnoreCase);
            bool shortcuts = !e.Args.Contains("--no-shortcuts", StringComparer.OrdinalIgnoreCase);
            bool offlineOnly = e.Args.Contains("--offline", StringComparer.OrdinalIgnoreCase);
            bool alwaysPreferRemote = e.Args.Contains("--always-remote", StringComparer.OrdinalIgnoreCase);

            try
            {
                Renamer.Setup.MainWindow.StopTargetDirProcesses(targetDir);
                string exePath = Environment.ProcessPath!;
                bool hasEmbeddedPayload = PayloadReader.HasEmbeddedPayload(exePath, out _, out _);

                using var dl = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
                await Renamer.Setup.MainWindow.InstallApplicationExecutableAsync(
                    dl,
                    exePath,
                    hasEmbeddedPayload,
                    targetDir,
                    includeBundledAi,
                    offlineOnly,
                    alwaysPreferRemote,
                    null,
                    CancellationToken.None);

                if (!string.IsNullOrWhiteSpace(requestedAiId) &&
                    !requestedAiId.Equals("none", StringComparison.OrdinalIgnoreCase))
                {
                    var preset = AiModelCatalog.Presets.FirstOrDefault(p => p.Id.Equals(requestedAiId, StringComparison.OrdinalIgnoreCase));
                    if (preset is not null && !AiModelCatalog.IsPresetPresentInDir(Path.Combine(targetDir, "ai"), preset))
                    {
                        await AiModelCatalog.EnsurePresetDownloadedAsync(dl, Path.Combine(targetDir, "ai"), preset, null, CancellationToken.None);
                    }
                }

                if (shortcuts)
                    Renamer.Setup.MainWindow.CreateShortcuts(Path.Combine(targetDir, "Renamer.exe"), targetDir, desktop: true, startMenu: true);
                Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                Shutdown(1);
            }
            return;
        }

        var win = new Renamer.Setup.MainWindow();
        win.Show();
    }
}
