// src/Renamer/Converters/UiConverters.cs
// C# 12 / WPF .NET 8 / Windows x64 / Renamer.exe

using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Renamer.Models;
using Renamer.Services;

namespace Renamer.Converters;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool flag = value is bool b && b;
        if (Invert) flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is Visibility v && (Invert ? v != Visibility.Visible : v == Visibility.Visible);
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture)
    {
        bool hasValue = value is not null && (!(value is string s) || !string.IsNullOrWhiteSpace(s));
        if (Invert) hasValue = !hasValue;
        return hasValue ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}

public sealed class StatusToBackgroundConverter : IValueConverter
{
    private static readonly SolidColorBrush ReadyBg = FreezeBrush(237, 242, 223);
    private static readonly SolidColorBrush UnchangedBg = FreezeBrush(241, 245, 249);
    private static readonly SolidColorBrush ExecutedBg = FreezeBrush(220, 252, 231);
    private static readonly SolidColorBrush ErrorBg = FreezeBrush(254, 226, 226);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return value is MediaItemStatus status ? status switch
        {
            MediaItemStatus.Ready => ReadyBg,
            MediaItemStatus.Executed => ExecutedBg,
            MediaItemStatus.Error => ErrorBg,
            _ => UnchangedBg
        } : UnchangedBg;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;

    private static SolidColorBrush FreezeBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

public sealed class StatusToForegroundConverter : IValueConverter
{
    private static readonly SolidColorBrush ReadyFg = FreezeBrush(74, 97, 20);
    private static readonly SolidColorBrush UnchangedFg = FreezeBrush(94, 100, 84);
    private static readonly SolidColorBrush ExecutedFg = FreezeBrush(21, 128, 61);
    private static readonly SolidColorBrush ErrorFg = FreezeBrush(185, 28, 28);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return value is MediaItemStatus status ? status switch
        {
            MediaItemStatus.Ready => ReadyFg,
            MediaItemStatus.Executed => ExecutedFg,
            MediaItemStatus.Error => ErrorFg,
            _ => UnchangedFg
        } : UnchangedFg;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;

    private static SolidColorBrush FreezeBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

public sealed class NonLockingImageConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not string path || string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 720;
            bmp.StreamSource = fs;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return new ShellThumbnailService().GetThumbnail(path, MediaKind.Photo, 720);
        }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}
