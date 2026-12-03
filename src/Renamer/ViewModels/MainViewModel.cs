// src/Renamer/ViewModels/MainViewModel.cs
// C# 12 / WPF .NET 8 / Windows x64 / Renamer.exe

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using Microsoft.Win32;
using Renamer.Models;
using Renamer.Services;

namespace Renamer.ViewModels;

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly NamingService _naming = new();
    private readonly ShellThumbnailService _thumbnails = new();
    private readonly FileExecutionService _executor = new();
    private readonly LocalAiService _ai = new();
    private readonly UninstallService _uninstaller = new();
    private readonly HttpClient _updateClient = new() { Timeout = Timeout.InfiniteTimeSpan };

    private readonly IReadOnlyList<AiModelPreset> _aiPresets;
    private string _selectedFolder = string.Empty;
    private string _lastAutoFolderSlug = string.Empty;
    private bool _includeSubfolders;
    private RenameStyleOption _selectedStyleOption;
    private AiModelPreset _selectedAiPreset;
    private string _aiCategoriesHint = string.Empty;
    private string _newFolderName = string.Empty;
    private MediaItem? _selectedMediaItem;
    private bool _isBusy;
    private int _progressValue;
    private int _progressMax = 100;
    private string _statusMessage = "Prêt.";
    private RenameBatchManifest? _lastManifest;
    private ReleaseAssetInfo? _availableRelease;
    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _execCts;
    private CancellationTokenSource? _aiCts;
    private CancellationTokenSource? _updateCts;
    private bool _suppressRecompute;
    private bool _userChangedStyle;
    private bool _disposed;

    public event Action? BeforeFileMutation;

    public MainViewModel()
    {
        StyleOptions =
        [
            new RenameStyleOption(RenamePatternStyle.DatePrefixCounter, "Date + mot + 001"),
            new RenameStyleOption(RenamePatternStyle.PrefixDateCounter, "Mot + date + 001"),
            new RenameStyleOption(RenamePatternStyle.PrefixCounter, "Mot + 001"),
            new RenameStyleOption(RenamePatternStyle.CleanOriginalName, "Nettoyer les noms")
        ];
        _aiPresets = AiModelCatalog.BuildDisplayPresetsForCurrentPc().Items;
        _selectedStyleOption = StyleOptions[0];
        _selectedAiPreset = _ai.GetPreferredStartupPreset(_aiPresets);

        Options.PropertyChanged += (_, _) =>
        {
            if (!_suppressRecompute)
                RecomputeAllTargets();
        };

        BrowseFolderCommand = new RelayCommand(async () => await BrowseAndScanFolderAsync(), () => !IsBusy);
        ScanFolderCommand = new RelayCommand(async () => await ScanSelectedFolderAsync(), () => !IsBusy && Directory.Exists(SelectedFolder));
        SelectAllCommand = new RelayCommand(() => SetAllChecked(true), () => MediaItems.Count > 0);
        UnselectAllCommand = new RelayCommand(() => SetAllChecked(false), () => MediaItems.Count > 0);
        AnalyzeWithAiCommand = new RelayCommand(async () => await AnalyzeWithAiAsync(), () => !IsBusy && MediaItems.Any(m => m.IsChecked));
        CancelBusyCommand = new RelayCommand(CancelActiveWork, () => IsBusy);
        RenameInPlaceCommand = new RelayCommand(async () => await RenameInPlaceAsync(), () => !IsBusy && ReadyCount > 0);
        RollbackCommand = new RelayCommand(async () => await RollbackLastBatchAsync(), () => CanRollback);
        OpenFolderCommand = new RelayCommand(OpenSelectedFolder, () => Directory.Exists(SelectedFolder));
        OpenExternalCommand = new RelayCommand(OpenSelectedExternal, () => SelectedMediaItem is not null && File.Exists(SelectedMediaItem.SourcePath));
        PreviousItemCommand = new RelayCommand(() => StepSelection(-1), () => MediaItems.Count > 0);
        NextItemCommand = new RelayCommand(() => StepSelection(1), () => MediaItems.Count > 0);
        CheckOrApplyUpdateCommand = new RelayCommand(async () => await CheckOrApplyUpdateAsync(), () => !IsBusy);
        UninstallCompletelyCommand = new RelayCommand(UninstallCompletely, () => !IsBusy);
        CreateSubfolderCommand = new RelayCommand(CreateSubfolder, () => !IsBusy && Directory.Exists(SelectedFolder) && !string.IsNullOrWhiteSpace(NewFolderName));
        RemoveTargetFolderCommand = new RelayCommand(p => RemoveTargetFolder(p as string), p => !IsBusy && p is string s && !string.IsNullOrEmpty(s));
    }

    public RenameOptions Options { get; } = new();
    public ObservableCollection<MediaItem> MediaItems { get; } = [];
    public ObservableCollection<string> TargetFolders { get; } = [];
    public IReadOnlyList<RenameStyleOption> StyleOptions { get; }
    public IReadOnlyList<AiModelPreset> AiPresets => _aiPresets;
    public IReadOnlyList<string> SeparatorOptions { get; } = ["_", "-"];
    public IReadOnlyList<int> CounterDigitOptions { get; } = [2, 3, 4];

    public AiModelPreset SelectedAiPreset
    {
        get => _selectedAiPreset;
        set => SetProperty(ref _selectedAiPreset, value);
    }

    public string AiCategoriesHint
    {
        get => _aiCategoriesHint;
        set => SetProperty(ref _aiCategoriesHint, value);
    }

    public string NewFolderName
    {
        get => _newFolderName;
        set
        {
            if (SetProperty(ref _newFolderName, value))
                CreateSubfolderCommand.RaiseCanExecuteChanged();
        }
    }

    public string SelectedFolder
    {
        get => _selectedFolder;
        set
        {
            if (SetProperty(ref _selectedFolder, value))
                RaiseCommandStates();
        }
    }

    public bool IncludeSubfolders
    {
        get => _includeSubfolders;
        set
        {
            if (SetProperty(ref _includeSubfolders, value) && Directory.Exists(SelectedFolder) && !IsBusy)
                _ = ScanSelectedFolderAsync();
        }
    }

    public RenameStyleOption SelectedStyleOption
    {
        get => _selectedStyleOption;
        set
        {
            if (SetProperty(ref _selectedStyleOption, value) && value is not null)
            {
                _userChangedStyle = true;
                Options.Style = value.Style;
            }
        }
    }

    public MediaItem? SelectedMediaItem
    {
        get => _selectedMediaItem;
        set
        {
            if (SetProperty(ref _selectedMediaItem, value))
            {
                OnPropertyChanged(nameof(IsSelectedPhoto));
                OnPropertyChanged(nameof(IsSelectedVideo));
                OnPropertyChanged(nameof(SelectedVideoUri));
                RaiseCommandStates();
            }
        }
    }

    public bool IsSelectedPhoto => SelectedMediaItem is { MediaKind: MediaKind.Photo };
    public bool IsSelectedVideo => SelectedMediaItem is { MediaKind: MediaKind.Video };
    public Uri? SelectedVideoUri => SelectedMediaItem is { MediaKind: MediaKind.Video } item && File.Exists(item.SourcePath)
        ? new Uri(item.SourcePath)
        : null;

    public bool IsIdle => !IsBusy;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsIdle));
                OnPropertyChanged(nameof(CanRollback));
                RaiseCommandStates();
            }
        }
    }

    public int ProgressValue
    {
        get => _progressValue;
        private set => SetProperty(ref _progressValue, value);
    }

    public int ProgressMax
    {
        get => _progressMax;
        private set => SetProperty(ref _progressMax, Math.Max(1, value));
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public bool CanRollback => _lastManifest is { Records.Count: > 0 } && !IsBusy;

    public int TotalCount => MediaItems.Count;
    public int ReadyCount => MediaItems.Count(m => m.IsChecked && m.Status == MediaItemStatus.Ready);
    public int ExecutedCount => MediaItems.Count(m => m.Status == MediaItemStatus.Executed);

    public string RenameButtonLabel => ReadyCount > 0
        ? $"Renommer ({ReadyCount} fichier{(ReadyCount > 1 ? "s" : "")})"
        : "Renommer";

    public bool HasAvailableUpdate => _availableRelease is not null;
    public string UpdateButtonLabel => _availableRelease is not null
        ? $"MAJ → {_availableRelease.TagName}"
        : $"MAJ v{GitHubUpdateService.CurrentAppVersion.ToString(3)}";

    public RelayCommand BrowseFolderCommand { get; }
    public RelayCommand ScanFolderCommand { get; }
    public RelayCommand SelectAllCommand { get; }
    public RelayCommand UnselectAllCommand { get; }
    public RelayCommand AnalyzeWithAiCommand { get; }
    public RelayCommand CancelBusyCommand { get; }
    public RelayCommand RenameInPlaceCommand { get; }
    public RelayCommand RollbackCommand { get; }
    public RelayCommand OpenFolderCommand { get; }
    public RelayCommand OpenExternalCommand { get; }
    public RelayCommand PreviousItemCommand { get; }
    public RelayCommand NextItemCommand { get; }
    public RelayCommand CheckOrApplyUpdateCommand { get; }
    public RelayCommand UninstallCompletelyCommand { get; }
    public RelayCommand CreateSubfolderCommand { get; }
    public RelayCommand RemoveTargetFolderCommand { get; }

    public async Task LoadFolderAsync(string folderPath)
    {
        folderPath = (folderPath ?? string.Empty).Trim();
        if (IsBusy || string.IsNullOrEmpty(folderPath) || !Directory.Exists(folderPath))
            return;

        SelectedFolder = folderPath;

        string folderName = Path.GetFileName(folderPath.TrimEnd('\\', '/'));
        string folderSlug = _naming.SanitizeSlug(folderName, "-");
        if (string.IsNullOrWhiteSpace(Options.Prefix) ||
            string.Equals(Options.Prefix, _lastAutoFolderSlug, StringComparison.OrdinalIgnoreCase))
        {
            _suppressRecompute = true;
            Options.Prefix = string.IsNullOrEmpty(folderSlug) ? "media" : folderSlug;
            _lastAutoFolderSlug = Options.Prefix;
            _suppressRecompute = false;
        }

        await ScanSelectedFolderAsync();
    }

    private async Task BrowseAndScanFolderAsync()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Dossier à renommer",
            InitialDirectory = Directory.Exists(SelectedFolder)
                ? SelectedFolder
                : Environment.GetFolderPath(Environment.SpecialFolder.Desktop)
        };

        if (dialog.ShowDialog() == true)
            await LoadFolderAsync(dialog.FolderName);
    }

    private async Task ScanSelectedFolderAsync()
    {
        if (!Directory.Exists(SelectedFolder))
        {
            StatusMessage = "Dossier introuvable.";
            return;
        }

        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _scanCts = new CancellationTokenSource();
        var ct = _scanCts.Token;

        IsBusy = true;
        if (_lastManifest is not null &&
            (string.IsNullOrWhiteSpace(_lastManifest.FolderPath) ||
             !string.Equals(Path.GetFullPath(_lastManifest.FolderPath), Path.GetFullPath(SelectedFolder), StringComparison.OrdinalIgnoreCase)))
        {
            _lastManifest = null;
            OnPropertyChanged(nameof(CanRollback));
        }
        MediaItems.Clear();
        SelectedMediaItem = null;
        StatusMessage = "Scan...";
        RefreshTargetFoldersFromDisk();

        try
        {
            var enumOptions = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = IncludeSubfolders
            };
            var foundFiles = await Task.Run(() =>
            {
                return Directory.EnumerateFiles(SelectedFolder, "*", enumOptions)
                    .Where(p => NamingService.IsSupportedMediaExtension(Path.GetExtension(p)))
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }, ct);

            ProgressMax = Math.Max(1, foundFiles.Count);
            ProgressValue = 0;

            string root = SelectedFolder;
            var scanned = new List<MediaItem>(foundFiles.Count);
            await Task.Run(() =>
            {
                for (int i = 0; i < foundFiles.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    string path = foundFiles[i];
                    var fi = new FileInfo(path);
                    var kind = NamingService.ClassifyMediaKind(fi.Extension) ?? MediaKind.Photo;
                    var (date, dateSrc) = _naming.ExtractMediaDate(path);

                    scanned.Add(new MediaItem
                    {
                        SourcePath = path,
                        RootFolder = root,
                        OriginalFileName = fi.Name,
                        Extension = fi.Extension.ToLowerInvariant(),
                        MediaKind = kind,
                        FileSizeBytes = fi.Exists ? fi.Length : 0,
                        DetectedDate = date,
                        DateSource = dateSrc,
                        IsChecked = true
                    });

                    if ((i + 1) % 20 == 0 || i == foundFiles.Count - 1)
                    {
                        int done = i + 1;
                        Application.Current?.Dispatcher.InvokeAsync(() => ProgressValue = done);
                    }
                }
            }, ct);

            RunOnUi(() =>
            {
                _suppressRecompute = true;
                try
                {
                    foreach (var item in scanned)
                    {
                        HookMediaItemEvents(item);
                        MediaItems.Add(item);
                    }
                }
                finally
                {
                    _suppressRecompute = false;
                }

                RecomputeAllTargets();
                SelectedMediaItem = MediaItems.FirstOrDefault();

                StatusMessage = MediaItems.Count == 0
                    ? "Aucun média trouvé."
                    : $"{MediaItems.Count} fichier(s) ({ReadyCount} prêt(s))";
            });

            if (scanned.Count > 0)
                _ = LoadThumbnailsAsync(scanned, ct);
        }
        catch (OperationCanceledException)
        {
            RunOnUi(() => StatusMessage = "Scan annulé.");
        }
        catch (Exception ex)
        {
            RunOnUi(() => StatusMessage = $"Erreur : {ex.Message}");
        }
        finally
        {
            RunOnUi(() =>
            {
                IsBusy = false;
                ProgressValue = 0;
            });
        }
    }

    private async Task LoadThumbnailsAsync(IReadOnlyList<MediaItem> items, CancellationToken ct)
    {
        using var gate = new SemaphoreSlim(4, 4);
        var tasks = items.Select(async item =>
        {
            await gate.WaitAsync(ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                var thumb = await Task.Run(() => _thumbnails.GetThumbnail(item.SourcePath, item.MediaKind, 144), ct);
                if (thumb is not null && !ct.IsCancellationRequested)
                {
                    var app = Application.Current;
                    if (app is not null)
                        await app.Dispatcher.InvokeAsync(() => item.Thumbnail = thumb);
                }
            }
            catch
            {
                // Ignore individual thumbnail failures.
            }
            finally
            {
                gate.Release();
            }
        });

        try
        {
            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException)
        {
            // Expected on cancellation.
        }
    }

    private void HookMediaItemEvents(MediaItem item)
    {
        item.PropertyChanged += (_, e) =>
        {
            if (_suppressRecompute) return;
            if (e.PropertyName is nameof(MediaItem.IsChecked) or
                nameof(MediaItem.DetectedDate) or
                nameof(MediaItem.CustomLabel) or
                nameof(MediaItem.TargetFolder))
            {
                RecomputeAllTargets();
            }
        };
    }

    public void RecomputeAllTargets()
    {
        if (_suppressRecompute) return;
        _suppressRecompute = true;
        try
        {
            _naming.RecomputeInPlaceTargets(MediaItems, Options);
        }
        finally
        {
            _suppressRecompute = false;
        }

        UpdateCounters();
    }

    private void SetAllChecked(bool isChecked)
    {
        _suppressRecompute = true;
        try
        {
            foreach (var item in MediaItems)
                item.IsChecked = isChecked;
        }
        finally
        {
            _suppressRecompute = false;
        }
        RecomputeAllTargets();
    }

    private void StepSelection(int delta)
    {
        if (MediaItems.Count == 0) return;
        int idx = SelectedMediaItem is null ? 0 : MediaItems.IndexOf(SelectedMediaItem);
        int next = Math.Clamp(idx + delta, 0, MediaItems.Count - 1);
        SelectedMediaItem = MediaItems[next];
    }

    private async Task RenameInPlaceAsync()
    {
        if (ReadyCount == 0) return;

        _execCts?.Cancel();
        _execCts?.Dispose();
        _execCts = new CancellationTokenSource();

        IsBusy = true;
        BeforeFileMutation?.Invoke();
        ProgressMax = Math.Max(1, ReadyCount * 2);
        ProgressValue = 0;

        _suppressRecompute = true;
        try
        {
            var progress = new Progress<(int Done, int Total, string CurrentName)>(p =>
            {
                ProgressMax = Math.Max(1, p.Total);
                ProgressValue = p.Done;
                StatusMessage = $"Renommage : {p.CurrentName}";
            });

            var (manifest, errors) = await _executor.RenameInPlaceAsync(MediaItems, SelectedFolder, progress, _execCts.Token);
            RunOnUi(() =>
            {
                if (manifest.Records.Count > 0)
                    _lastManifest = manifest;

                UpdateCounters();
                OnPropertyChanged(nameof(CanRollback));
                OnPropertyChanged(nameof(SelectedVideoUri));

                StatusMessage = errors.Count == 0
                    ? $"{manifest.Records.Count} renommé(s)."
                    : $"{manifest.Records.Count} renommé(s), {errors.Count} erreur(s).";
            });
        }
        catch (OperationCanceledException)
        {
            RunOnUi(() => StatusMessage = "Renommage interrompu.");
        }
        catch (Exception ex)
        {
            RunOnUi(() => StatusMessage = $"Erreur : {ex.Message}");
        }
        finally
        {
            _suppressRecompute = false;
            RunOnUi(() =>
            {
                IsBusy = false;
                ProgressValue = 0;
                OnPropertyChanged(nameof(CanRollback));
                RaiseCommandStates();
            });
        }
    }

    private async Task RollbackLastBatchAsync()
    {
        if (_lastManifest is null || _lastManifest.Records.Count == 0)
            return;

        IsBusy = true;
        BeforeFileMutation?.Invoke();
        _suppressRecompute = true;
        try
        {
            var (reverted, errors) = await _executor.RollbackBatchAsync(_lastManifest, MediaItems);
            RunOnUi(() =>
            {
                _lastManifest = null;
                UpdateCounters();
                OnPropertyChanged(nameof(CanRollback));
                OnPropertyChanged(nameof(SelectedVideoUri));

                StatusMessage = errors.Count == 0
                    ? $"{reverted} rétabli(s)."
                    : $"{reverted} rétabli(s), {errors.Count} erreur(s).";
            });
        }
        catch (Exception ex)
        {
            RunOnUi(() => StatusMessage = $"Erreur annulation : {ex.Message}");
        }
        finally
        {
            _suppressRecompute = false;
            RunOnUi(() =>
            {
                IsBusy = false;
                OnPropertyChanged(nameof(CanRollback));
                RaiseCommandStates();
            });
        }
    }

    private async Task AnalyzeWithAiAsync()
    {
        var targets = MediaItems.Where(m => m.IsChecked).ToList();
        if (targets.Count == 0)
            return;

        if (!_ai.IsPresetInstalled(SelectedAiPreset))
        {
            string targetAiDir = LocalAiService.ResolveActiveAiDirectory(SelectedAiPreset);
            var confirm = MessageBox.Show(
                $"Télécharger « {SelectedAiPreset.DisplayName} » ?\n\nDossier : {targetAiDir}",
                "IA locale",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes)
                return;
        }

        _aiCts?.Cancel();
        _aiCts?.Dispose();
        _aiCts = new CancellationTokenSource();
        var ct = _aiCts.Token;

        IsBusy = true;
        ProgressMax = 100;
        ProgressValue = 0;

        try
        {
            var setupProgress = new Progress<(int Percent, string Message)>(p =>
            {
                ProgressMax = 100;
                ProgressValue = p.Percent;
                StatusMessage = p.Message;
            });

            await _ai.EnsureInstalledAsync(SelectedAiPreset, setupProgress, ct);
            await _ai.EnsureServerRunningAsync(SelectedAiPreset, setupProgress, ct);

            RunOnUi(() =>
            {
                if (!_userChangedStyle || Options.Style == RenamePatternStyle.CleanOriginalName)
                {
                    _selectedStyleOption = StyleOptions[2];
                    OnPropertyChanged(nameof(SelectedStyleOption));
                    Options.Style = StyleOptions[2].Style;
                }

                if (string.Equals(Options.Prefix, _lastAutoFolderSlug, StringComparison.OrdinalIgnoreCase))
                    Options.Prefix = string.Empty;
            });

            IReadOnlyList<string>? foldersForAi = Options.SortIntoFolders && TargetFolders.Count > 0
                ? TargetFolders.ToList()
                : null;

            int done = 0;
            int updated = 0;
            int itemErrors = 0;
            ProgressMax = targets.Count;
            ProgressValue = 0;

            foreach (var item in targets)
            {
                ct.ThrowIfCancellationRequested();
                done++;
                RunOnUi(() =>
                {
                    ProgressMax = targets.Count;
                    ProgressValue = done - 1;
                    StatusMessage = $"IA ({done}/{targets.Count}) : {item.OriginalFileName}";
                });

                try
                {
                    var result = await _ai.ClassifyAndDescribeMediaAsync(item, foldersForAi, AiCategoriesHint, ct);
                    bool changed = !string.IsNullOrEmpty(result.Slug) || foldersForAi is not null;
                    if (changed)
                    {
                        if (!string.IsNullOrEmpty(result.Slug) || !string.IsNullOrEmpty(result.TargetFolder))
                            updated++;

                        RunOnUi(() =>
                        {
                            _suppressRecompute = true;
                            try
                            {
                                if (!string.IsNullOrEmpty(result.Slug))
                                    item.CustomLabel = result.Slug;
                                if (foldersForAi is not null)
                                    item.TargetFolder = result.TargetFolder ?? string.Empty;
                            }
                            finally
                            {
                                _suppressRecompute = false;
                            }
                            RecomputeAllTargets();
                            SelectedMediaItem = item;
                        });
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    itemErrors++;
                    RunOnUi(() =>
                    {
                        item.Status = MediaItemStatus.Error;
                        item.StatusDetail = ex.Message;
                    });
                    if (!_ai.IsServerRunning)
                        throw new InvalidOperationException("Le moteur IA s'est arrêté.");
                }

                RunOnUi(() => ProgressValue = done);
            }

            RunOnUi(() => StatusMessage = itemErrors == 0
                ? $"IA : {updated}/{targets.Count} analysé(s)."
                : $"IA : {updated}/{targets.Count} analysé(s), {itemErrors} erreur(s).");
        }
        catch (OperationCanceledException)
        {
            RunOnUi(() => StatusMessage = "Analyse IA annulée.");
        }
        catch (Exception ex)
        {
            RunOnUi(() => StatusMessage = $"Erreur IA : {ex.Message}");
        }
        finally
        {
            RunOnUi(() =>
            {
                IsBusy = false;
                ProgressValue = 0;
                RaiseCommandStates();
            });
        }
    }

    private void UninstallCompletely()
    {
        var confirm = MessageBox.Show(
            "Supprimer Renamer, ses modèles IA et ses raccourcis ?\n(Tes photos et vidéos ne sont pas touchées.)",
            "Tout supprimer",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
            return;

        BeforeFileMutation?.Invoke();
        CancelActiveWork();
        SelectedMediaItem = null;
        MediaItems.Clear();
        TargetFolders.Clear();
        SelectedFolder = string.Empty;
        _uninstaller.ExecuteCompleteUninstall(_ai);
        Application.Current?.Shutdown(0);
    }

    private CancellationToken ResetUpdateToken()
    {
        var fresh = new CancellationTokenSource();
        CancellationTokenSource? previous = Interlocked.Exchange(ref _updateCts, fresh);
        if (previous is not null)
        {
            try { previous.Cancel(); } catch { }
            previous.Dispose();
        }
        return fresh.Token;
    }

    public async Task CheckForUpdatesSilentlyAsync()
    {
        if (_disposed)
            return;

        GitHubUpdateService.CleanupStaleUpdateArtifacts(Path.GetDirectoryName(Environment.ProcessPath));

        CancellationToken ct = ResetUpdateToken();

        try
        {
            ReleaseCheckResult result = await GitHubUpdateService.CheckLatestReleaseAsync(_updateClient, ct);
            if (_disposed || ct.IsCancellationRequested || result.Release is null)
                return;

            if (GitHubUpdateService.IsNewerVersion(result.Release.Version, GitHubUpdateService.CurrentAppVersion))
            {
                RunOnUi(() =>
                {
                    _availableRelease = result.Release;
                    OnPropertyChanged(nameof(HasAvailableUpdate));
                    OnPropertyChanged(nameof(UpdateButtonLabel));
                    if (!IsBusy && MediaItems.Count == 0)
                        StatusMessage = $"MAJ {result.Release.TagName} disponible.";
                });
            }
        }
        catch
        {
            // Offline or cancelled during shutdown.
        }
    }

    private async Task CheckOrApplyUpdateAsync()
    {
        if (IsBusy || _disposed)
            return;

        CancellationToken ct = ResetUpdateToken();

        try
        {
            if (_availableRelease is null)
            {
                IsBusy = true;
                ProgressMax = 100;
                ProgressValue = 15;
                StatusMessage = "Vérification MAJ...";

                ReleaseCheckResult result = await GitHubUpdateService.CheckLatestReleaseAsync(_updateClient, ct);
                IsBusy = false;
                ProgressValue = 0;

                if (!result.NetworkReachable)
                {
                    StatusMessage = "Hors-ligne.";
                    return;
                }

                if (result.Release is null)
                {
                    StatusMessage = "Aucune release en ligne.";
                    return;
                }

                if (!GitHubUpdateService.IsNewerVersion(result.Release.Version, GitHubUpdateService.CurrentAppVersion))
                {
                    StatusMessage = $"À jour (v{GitHubUpdateService.CurrentAppVersion.ToString(3)}).";
                    return;
                }

                _availableRelease = result.Release;
                OnPropertyChanged(nameof(HasAvailableUpdate));
                OnPropertyChanged(nameof(UpdateButtonLabel));
            }

            ReleaseAssetInfo targetRelease = _availableRelease;
            var confirm = MessageBox.Show(
                $"Installer la mise à jour {targetRelease.TagName} ?\n(Tes modèles IA sont conservés.)",
                "Mise à jour Renamer",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);

            if (confirm != MessageBoxResult.Yes)
            {
                StatusMessage = $"MAJ {targetRelease.TagName} prête.";
                return;
            }

            string? currentExe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(currentExe) || !File.Exists(currentExe))
            {
                StatusMessage = "Renamer.exe introuvable.";
                return;
            }

            IsBusy = true;
            ProgressMax = 100;
            ProgressValue = 5;
            StatusMessage = $"Téléchargement {targetRelease.TagName}...";

            string stagedUpdateExe = currentExe + ".update";
            var progress = new Progress<(int Percent, string Message)>(p =>
                RunOnUi(() =>
                {
                    ProgressValue = p.Percent;
                    StatusMessage = p.Message;
                }));

            await GitHubUpdateService.DownloadAndVerifyExeAsync(_updateClient, targetRelease, stagedUpdateExe, progress, ct);

            BeforeFileMutation?.Invoke();
            _scanCts?.Cancel();
            _execCts?.Cancel();
            _aiCts?.Cancel();
            _ai.StopServer();

            GitHubUpdateService.ApplySelfUpdateAndRelaunch(currentExe, stagedUpdateExe);
            Application.Current?.Shutdown(0);
        }
        catch (OperationCanceledException)
        {
            RunOnUi(() => StatusMessage = "Vérification / mise à jour annulée.");
        }
        catch (Exception ex)
        {
            RunOnUi(() => StatusMessage = $"Erreur mise à jour : {ex.Message}");
        }
        finally
        {
            RunOnUi(() =>
            {
                IsBusy = false;
                ProgressValue = 0;
                RaiseCommandStates();
            });
        }
    }

    private void CancelActiveWork()
    {
        _scanCts?.Cancel();
        _execCts?.Cancel();
        _aiCts?.Cancel();
        _updateCts?.Cancel();
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            action();
        else
            dispatcher.Invoke(action);
    }

    private void UpdateCounters()
    {
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(ReadyCount));
        OnPropertyChanged(nameof(ExecutedCount));
        OnPropertyChanged(nameof(RenameButtonLabel));
        RaiseCommandStates();
    }

    private void OpenSelectedFolder()
    {
        if (!Directory.Exists(SelectedFolder)) return;
        Process.Start(new ProcessStartInfo { FileName = SelectedFolder, UseShellExecute = true });
    }

    private void OpenSelectedExternal()
    {
        if (SelectedMediaItem is null || !File.Exists(SelectedMediaItem.SourcePath)) return;
        Process.Start(new ProcessStartInfo { FileName = SelectedMediaItem.SourcePath, UseShellExecute = true });
    }

    private void RaiseCommandStates()
    {
        BrowseFolderCommand.RaiseCanExecuteChanged();
        ScanFolderCommand.RaiseCanExecuteChanged();
        SelectAllCommand.RaiseCanExecuteChanged();
        UnselectAllCommand.RaiseCanExecuteChanged();
        AnalyzeWithAiCommand.RaiseCanExecuteChanged();
        CancelBusyCommand.RaiseCanExecuteChanged();
        RenameInPlaceCommand.RaiseCanExecuteChanged();
        RollbackCommand.RaiseCanExecuteChanged();
        OpenFolderCommand.RaiseCanExecuteChanged();
        OpenExternalCommand.RaiseCanExecuteChanged();
        PreviousItemCommand.RaiseCanExecuteChanged();
        NextItemCommand.RaiseCanExecuteChanged();
        CheckOrApplyUpdateCommand.RaiseCanExecuteChanged();
        UninstallCompletelyCommand.RaiseCanExecuteChanged();
        CreateSubfolderCommand.RaiseCanExecuteChanged();
        RemoveTargetFolderCommand.RaiseCanExecuteChanged();
    }

    public void RefreshTargetFoldersFromDisk()
    {
        TargetFolders.Clear();
        if (string.IsNullOrWhiteSpace(SelectedFolder) || !Directory.Exists(SelectedFolder))
            return;

        try
        {
            var dirs = Directory.EnumerateDirectories(SelectedFolder)
                .Select(d => new DirectoryInfo(d))
                .Where(di => (di.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                .Select(di => di.Name)
                .Where(n => !n.StartsWith('.') && !n.Equals("ai", StringComparison.OrdinalIgnoreCase))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase);

            foreach (string name in dirs)
                TargetFolders.Add(name);
        }
        catch
        {
            // Ignore unreadable folders.
        }
    }

    public void CreateSubfolder()
    {
        if (IsBusy || string.IsNullOrWhiteSpace(SelectedFolder) || !Directory.Exists(SelectedFolder) || string.IsNullOrWhiteSpace(NewFolderName))
            return;

        var parts = NewFolderName.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries);
        var created = new List<string>();

        foreach (string raw in parts)
        {
            string clean = NamingService.SanitizeFolderSegment(raw);
            if (string.IsNullOrEmpty(clean))
                continue;

            string fullTarget = Path.GetFullPath(Path.Combine(SelectedFolder, clean));
            string rootFull = Path.GetFullPath(SelectedFolder).TrimEnd('\\', '/') + '\\';
            if (!fullTarget.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
                continue;

            Directory.CreateDirectory(fullTarget);
            if (!TargetFolders.Any(f => string.Equals(f, clean, StringComparison.OrdinalIgnoreCase)))
                TargetFolders.Add(clean);
            created.Add(clean);
        }

        if (created.Count > 0)
        {
            NewFolderName = string.Empty;
            Options.SortIntoFolders = true;
            StatusMessage = $"Dossier(s) : {string.Join(", ", created)}.";
            RaiseCommandStates();
        }
        else
        {
            StatusMessage = "Nom de dossier invalide.";
        }
    }

    private void RemoveTargetFolder(string? folderName)
    {
        if (string.IsNullOrEmpty(folderName))
            return;

        string? existing = TargetFolders.FirstOrDefault(f => string.Equals(f, folderName, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            TargetFolders.Remove(existing);
            RaiseCommandStates();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _execCts?.Cancel();
        _execCts?.Dispose();
        _aiCts?.Cancel();
        _aiCts?.Dispose();
        _updateCts?.Cancel();
        _updateCts?.Dispose();
        _updateClient.Dispose();
        _ai.Dispose();
    }
}
