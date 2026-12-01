// src/Renamer/MainWindow.xaml.cs
// C# 12 / WPF .NET 8 / Windows x64 / Renamer.exe

using System.ComponentModel;
using System.IO;
using System.Windows;
using Renamer.ViewModels;

namespace Renamer;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = new MainViewModel();
        DataContext = _viewModel;

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.BeforeFileMutation += ReleaseVideoHandle;
        Loaded += async (_, _) => await _viewModel.CheckForUpdatesSilentlyAsync();
        Closed += (_, _) =>
        {
            ReleaseVideoHandle();
            _viewModel.Dispose();
        };
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.SelectedMediaItem) or nameof(MainViewModel.SelectedVideoUri))
        {
            ReleaseVideoHandle();
            if (_viewModel is { IsSelectedVideo: true, SelectedVideoUri: not null })
                VideoPlayer.Source = _viewModel.SelectedVideoUri;
        }
    }

    private void ReleaseVideoHandle()
    {
        try
        {
            VideoPlayer.Stop();
            VideoPlayer.Close();
            VideoPlayer.Source = null;
        }
        catch
        {
            // Ignore if MediaElement was uninitialized.
        }
    }

    private void PlayVideo_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel is { IsSelectedVideo: true, SelectedVideoUri: not null })
        {
            if (VideoPlayer.Source is null)
                VideoPlayer.Source = _viewModel.SelectedVideoUri;
            VideoPlayer.Play();
        }
    }

    private void PauseVideo_Click(object sender, RoutedEventArgs e) => VideoPlayer.Pause();

    private void StopVideo_Click(object sender, RoutedEventArgs e) => VideoPlayer.Stop();

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] paths &&
            !string.IsNullOrEmpty(ResolveDroppedFolder(paths)))
        {
            e.Effects = DragDropEffects.Copy;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            string? dir = ResolveDroppedFolder(paths);
            if (!string.IsNullOrEmpty(dir))
                await _viewModel.LoadFolderAsync(dir);
        }
    }

    private static string? ResolveDroppedFolder(string[] paths)
    {
        foreach (string p in paths)
        {
            if (Directory.Exists(p))
                return p;
            if (File.Exists(p))
            {
                string? parent = Path.GetDirectoryName(p);
                if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
                    return parent;
            }
        }
        return null;
    }
}
