// src/Renamer/Models/MediaModels.cs
// C# 12 / WPF .NET 8 / Windows x64 / Renamer.exe

using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Media;

namespace Renamer.Models;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }
}

public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Predicate<object?>? _canExecute;

    public RelayCommand(Action<object?> execute, Predicate<object?>? canExecute = null)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
    }

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute is null ? null : _ => canExecute())
    {
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;

    public void Execute(object? parameter) => _execute(parameter);

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public enum MediaKind
{
    Photo,
    Video
}

public enum MediaItemStatus
{
    Ready,
    Unchanged,
    Executed,
    Error,
    RolledBack
}

public enum RenamePatternStyle
{
    DatePrefixCounter,
    PrefixDateCounter,
    PrefixCounter,
    CleanOriginalName
}

public sealed record RenameStyleOption(RenamePatternStyle Style, string Label);

public sealed class RenameOptions : ObservableObject
{
    private RenamePatternStyle _style = RenamePatternStyle.DatePrefixCounter;
    private string _prefix = string.Empty;
    private string _separator = "_";
    private int _counterDigits = 3;
    private bool _lowercaseOnly = true;
    private bool _stripAccents = true;
    private bool _sortIntoFolders;

    public RenamePatternStyle Style
    {
        get => _style;
        set => SetProperty(ref _style, value);
    }

    public string Prefix
    {
        get => _prefix;
        set => SetProperty(ref _prefix, value);
    }

    public string Separator
    {
        get => _separator;
        set => SetProperty(ref _separator, value);
    }

    public int CounterDigits
    {
        get => _counterDigits;
        set => SetProperty(ref _counterDigits, Math.Clamp(value, 2, 5));
    }

    public bool LowercaseOnly
    {
        get => _lowercaseOnly;
        set => SetProperty(ref _lowercaseOnly, value);
    }

    public bool StripAccents
    {
        get => _stripAccents;
        set => SetProperty(ref _stripAccents, value);
    }

    public bool SortIntoFolders
    {
        get => _sortIntoFolders;
        set => SetProperty(ref _sortIntoFolders, value);
    }
}

public sealed class MediaItem : ObservableObject
{
    private string _sourcePath = string.Empty;
    private string _originalFileName = string.Empty;
    private DateTime _detectedDate = DateTime.Today;
    private string _dateSource = "Fichier";
    private string _customLabel = string.Empty;
    private string _targetFolder = string.Empty;
    private bool _isChecked = true;
    private string _proposedFileName = string.Empty;
    private string _proposedFullPath = string.Empty;
    private MediaItemStatus _status = MediaItemStatus.Ready;
    private string _statusDetail = string.Empty;
    private ImageSource? _thumbnail;

    public string SourcePath
    {
        get => _sourcePath;
        set
        {
            if (SetProperty(ref _sourcePath, value))
            {
                OnPropertyChanged(nameof(DirectoryPath));
                OnPropertyChanged(nameof(RelativeSubFolder));
            }
        }
    }

    public string OriginalFileName
    {
        get => _originalFileName;
        set => SetProperty(ref _originalFileName, value);
    }

    public string Extension { get; init; } = string.Empty;
    public MediaKind MediaKind { get; init; }
    public long FileSizeBytes { get; init; }
    public string RootFolder { get; init; } = string.Empty;

    public string DirectoryPath => Path.GetDirectoryName(SourcePath) ?? string.Empty;

    public string RelativeSubFolder
    {
        get
        {
            if (string.IsNullOrWhiteSpace(RootFolder) || string.IsNullOrWhiteSpace(DirectoryPath))
                return ".";
            string rel = Path.GetRelativePath(RootFolder, DirectoryPath);
            return string.IsNullOrEmpty(rel) ? "." : rel;
        }
    }

    public string FileSizeFormatted => FileSizeBytes switch
    {
        >= 1024 * 1024 => $"{FileSizeBytes / (1024.0 * 1024.0):0.0} Mo",
        >= 1024 => $"{FileSizeBytes / 1024.0:0} Ko",
        _ => $"{FileSizeBytes} o"
    };

    public string MediaKindLabel => MediaKind == MediaKind.Video ? "Vidéo" : "Photo";

    public DateTime DetectedDate
    {
        get => _detectedDate;
        set => SetProperty(ref _detectedDate, value);
    }

    public string DateSource
    {
        get => _dateSource;
        set => SetProperty(ref _dateSource, value);
    }

    public string CustomLabel
    {
        get => _customLabel;
        set => SetProperty(ref _customLabel, value);
    }

    public string TargetFolder
    {
        get => _targetFolder;
        set => SetProperty(ref _targetFolder, value);
    }

    public bool IsChecked
    {
        get => _isChecked;
        set => SetProperty(ref _isChecked, value);
    }

    public string ProposedFileName
    {
        get => _proposedFileName;
        set => SetProperty(ref _proposedFileName, value);
    }

    public string ProposedFullPath
    {
        get => _proposedFullPath;
        set => SetProperty(ref _proposedFullPath, value);
    }

    public MediaItemStatus Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value))
                OnPropertyChanged(nameof(StatusLabel));
        }
    }

    public string StatusLabel => Status switch
    {
        MediaItemStatus.Ready => "Prêt",
        MediaItemStatus.Unchanged => "Inchangé",
        MediaItemStatus.Executed => "Renommé ✓",
        MediaItemStatus.Error => "Erreur",
        MediaItemStatus.RolledBack => "Annulé",
        _ => string.Empty
    };

    public string StatusDetail
    {
        get => _statusDetail;
        set => SetProperty(ref _statusDetail, value);
    }

    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set => SetProperty(ref _thumbnail, value);
    }
}

public sealed class RenameRecord
{
    public string OldPath { get; init; } = string.Empty;
    public string NewPath { get; init; } = string.Empty;
}

public sealed class RenameBatchManifest
{
    public string FolderPath { get; init; } = string.Empty;
    public DateTime ExecutedAtUtc { get; init; } = DateTime.UtcNow;
    public List<RenameRecord> Records { get; } = [];
}
