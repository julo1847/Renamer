// src/Renamer.Setup/MainWindow.xaml.cs
// C# 12 / WPF .NET 8 / Windows x64 / Renamer-Setup.exe

using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;
using Renamer.Services;

namespace Renamer.Setup;

public partial class MainWindow : Window
{
    public static readonly AiModelPreset NoAiPreset = new(
        Id: "none",
        DisplayName: "Ne pas télécharger d'IA maintenant (installer l'app seule, choix plus tard)",
        ModelFile: string.Empty,
        ModelUrl: string.Empty,
        MmprojFile: string.Empty,
        MmprojUrl: string.Empty,
        ApproxSizeMb: 0);

    private readonly HttpClient _downloadClient = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly List<AiModelPreset> _aiChoices;
    private readonly bool _hasAiBundle;
    private CancellationTokenSource? _cts;
    private bool _installed;

    public MainWindow()
    {
        InitializeComponent();
        InstallPathBox.Text = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs",
            "Renamer");

        var (displayPresets, recommended, hw) = AiModelCatalog.BuildDisplayPresetsForCurrentPc();
        _aiChoices = [.. displayPresets, NoAiPreset];
        AiPresetCombo.ItemsSource = _aiChoices;
        AiPresetCombo.SelectedItem = recommended;
        HardwareSummaryText.Text = $"PC détecté : {hw.SummaryLabel} → {recommended.DisplayName.Split('•')[0].Trim()} recommandé";

        string setupExe = Environment.ProcessPath ?? string.Empty;
        _hasAiBundle = PayloadReader.HasEmbeddedAiPayload(setupExe);
        if (_hasAiBundle)
        {
            StatusText.Text = "Prêt à installer hors-ligne (ou autre modèle au choix).";
        }
        else
        {
            StatusText.Text = "Prêt à installer avec le modèle adapté à ce PC.";
        }

        Closed += (_, _) => _downloadClient.Dispose();
    }

    public IReadOnlyList<AiModelPreset> AiChoices => _aiChoices;
    public AiModelPreset SelectedAiChoice => AiPresetCombo.SelectedItem as AiModelPreset ?? NoAiPreset;

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choisir le dossier d'installation",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        };
        if (dialog.ShowDialog() == true)
            InstallPathBox.Text = Path.Combine(dialog.FolderName, "Renamer");
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (_installed)
        {
            Close();
            return;
        }

        string targetDir = InstallPathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(targetDir))
        {
            MessageBox.Show("Indique un dossier d'installation.", "Installation", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string setupExe = Environment.ProcessPath ?? string.Empty;
        bool hasEmbeddedPayload = PayloadReader.HasEmbeddedPayload(setupExe, out _, out _);

        AiModelPreset selectedAi = AiPresetCombo.SelectedItem as AiModelPreset ?? NoAiPreset;

        SetControlsEnabled(false);
        CancelButton.Content = "Annuler";
        _cts = new CancellationTokenSource();

        try
        {
            StopTargetDirProcesses(targetDir);

            bool extractBundledAi = _hasAiBundle && string.Equals(selectedAi.Id, AiModelCatalog.Presets[0].Id, StringComparison.OrdinalIgnoreCase);
            var progress = new Progress<(int Percent, string Message)>(p =>
            {
                InstallProgress.Value = p.Percent;
                StatusText.Text = p.Message;
            });

            string installedVersionLabel = await InstallApplicationExecutableAsync(
                _downloadClient,
                setupExe,
                hasEmbeddedPayload,
                targetDir,
                extractBundledAi,
                offlineOnly: false,
                alwaysPreferRemote: false,
                progress,
                _cts.Token);

            if (!string.Equals(selectedAi.Id, NoAiPreset.Id, StringComparison.OrdinalIgnoreCase))
            {
                string aiDir = Path.Combine(targetDir, "ai");
                if (!AiModelCatalog.IsPresetPresentInDir(aiDir, selectedAi))
                {
                    await AiModelCatalog.EnsurePresetDownloadedAsync(_downloadClient, aiDir, selectedAi, progress, _cts.Token);
                }
            }

            string installedExe = Path.Combine(targetDir, "Renamer.exe");
            CreateShortcuts(
                installedExe,
                targetDir,
                desktop: DesktopShortcutBox.IsChecked == true,
                startMenu: StartMenuShortcutBox.IsChecked == true);

            InstallProgress.Value = 100;
            StatusText.Text = $"Installation terminée avec succès ({installedVersionLabel}) !";
            _installed = true;
            InstallButton.Content = "Terminer";
            InstallButton.IsEnabled = true;
            CancelButton.Content = "Fermer";

            if (LaunchAfterBox.IsChecked == true && File.Exists(installedExe))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = installedExe,
                    WorkingDirectory = targetDir,
                    UseShellExecute = true
                });
                Close();
            }
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Installation annulée.";
            InstallProgress.Value = 0;
            CancelButton.Content = "Fermer";
            SetControlsEnabled(true);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Erreur pendant l'installation :\n{ex.Message}\n\nSi le PC n'a pas internet, sélectionne « Ne pas télécharger d'IA maintenant ».",
                "Erreur",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            CancelButton.Content = "Fermer";
            SetControlsEnabled(true);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_cts is not null && !_cts.IsCancellationRequested && !InstallButton.IsEnabled)
        {
            _cts.Cancel();
            return;
        }
        Close();
    }

    private void SetControlsEnabled(bool enabled)
    {
        InstallPathBox.IsEnabled = enabled;
        BrowseButton.IsEnabled = enabled;
        AiPresetCombo.IsEnabled = enabled;
        DesktopShortcutBox.IsEnabled = enabled;
        StartMenuShortcutBox.IsEnabled = enabled;
        LaunchAfterBox.IsEnabled = enabled;
        InstallButton.IsEnabled = enabled;
    }

    public static async Task<string> InstallApplicationExecutableAsync(
        HttpClient downloadClient,
        string setupExe,
        bool hasEmbeddedPayload,
        string targetDir,
        bool extractBundledAi,
        bool offlineOnly,
        bool alwaysPreferRemote,
        IProgress<(int Percent, string Message)>? progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(targetDir);
        string installedExe = Path.Combine(targetDir, GitHubUpdateService.ExeAssetName);

        ReleaseAssetInfo? remoteRelease = null;
        if (!offlineOnly)
        {
            progress?.Report((5, "Vérification de la dernière version sur GitHub..."));
            ReleaseCheckResult check = await GitHubUpdateService.CheckLatestReleaseAsync(downloadClient, ct);
            if (check.Release is { } rel &&
                (!hasEmbeddedPayload || alwaysPreferRemote || GitHubUpdateService.IsNewerVersion(rel.Version, GitHubUpdateService.CurrentAppVersion)))
            {
                remoteRelease = rel;
            }
        }

        if (remoteRelease is not null)
        {
            if (hasEmbeddedPayload && extractBundledAi)
                await PayloadReader.ExtractPayloadAsync(setupExe, targetDir, includeAiModels: true, progress, ct);

            await GitHubUpdateService.DownloadAndVerifyExeAsync(downloadClient, remoteRelease, installedExe, progress, ct);
            return $"v{remoteRelease.Version.ToString(3)} (GitHub)";
        }

        if (!hasEmbeddedPayload)
            throw new InvalidOperationException("Impossible de joindre GitHub et aucune archive locale n'est embarquée.");

        await PayloadReader.ExtractPayloadAsync(setupExe, targetDir, extractBundledAi, progress, ct);
        return $"v{GitHubUpdateService.CurrentAppVersion.ToString(3)}";
    }

    public static void StopTargetDirProcesses(string targetDir)
    {
        if (string.IsNullOrWhiteSpace(targetDir) || !Directory.Exists(targetDir))
            return;

        string root = Path.GetFullPath(targetDir).TrimEnd('\\') + "\\";
        foreach (string procName in new[] { "Renamer", "llama-server" })
        {
            foreach (var proc in Process.GetProcessesByName(procName))
            {
                try
                {
                    string? modulePath = proc.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(modulePath) &&
                        modulePath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    {
                        proc.Kill(entireProcessTree: true);
                        proc.WaitForExit(3000);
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
    }

    public static void CreateShortcuts(string targetExe, string workingDir, bool desktop, bool startMenu)
    {
        if (desktop)
        {
            string lnk = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                "Renamer.lnk");
            WriteShortcut(lnk, targetExe, workingDir);
        }

        if (startMenu)
        {
            string startDir = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            Directory.CreateDirectory(startDir);
            string lnk = Path.Combine(startDir, "Renamer.lnk");
            WriteShortcut(lnk, targetExe, workingDir);
        }
    }

    private static void WriteShortcut(string shortcutPath, string targetExe, string workingDir)
    {
        Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null) return;

        dynamic? shell = null;
        dynamic? shortcut = null;
        try
        {
            shell = Activator.CreateInstance(shellType);
            if (shell is null) return;
            shortcut = shell.CreateShortcut(shortcutPath);
            shortcut.TargetPath = targetExe;
            shortcut.WorkingDirectory = workingDir;
            shortcut.IconLocation = $"{targetExe},0";
            shortcut.Description = "Renamer — Renommeur photos & vidéos avec IA locale";
            shortcut.Save();
        }
        finally
        {
            if (shortcut is not null && Marshal.IsComObject(shortcut))
                Marshal.ReleaseComObject(shortcut);
            if (shell is not null && Marshal.IsComObject(shell))
                Marshal.ReleaseComObject(shell);
        }
    }
}
