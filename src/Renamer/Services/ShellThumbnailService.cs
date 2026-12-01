// src/Renamer/Services/ShellThumbnailService.cs
// C# 12 / WPF .NET 8 / Windows x64 / Renamer.exe

using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Renamer.Models;

namespace Renamer.Services;

public sealed class ShellThumbnailService
{
    private const uint S_OK = 0;
    private const uint RPC_E_CHANGED_MODE = 0x80010106;
    private const uint COINIT_APARTMENTTHREADED = 0x2;

    [Flags]
    private enum SIIGBF : uint
    {
        SIIGBF_RESIZETOFIT = 0x00000000,
        SIIGBF_BIGGERSIZEOK = 0x00000001
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int cx;
        public int cy;
    }

    [ComImport]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        uint GetImage(SIZE size, SIIGBF flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern uint SHCreateItemFromParsingName(
        string pszPath,
        IntPtr pbc,
        [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? ppv);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("ole32.dll")]
    private static extern uint CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    public ImageSource? GetThumbnail(string filePath, MediaKind kind, int pixelSize = 160)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return null;

        if (kind == MediaKind.Photo)
        {
            var decoded = TryLoadPhotoThumbnail(filePath, pixelSize);
            if (decoded is not null)
                return decoded;
        }

        return TryLoadShellThumbnail(filePath, pixelSize);
    }

    private static BitmapSource? TryLoadPhotoThumbnail(string filePath, int pixelSize)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = pixelSize;
            bmp.StreamSource = fs;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? TryLoadShellThumbnail(string filePath, int pixelSize)
    {
        uint coInit = CoInitializeEx(IntPtr.Zero, COINIT_APARTMENTTHREADED);
        bool shouldUninit = coInit == S_OK || coInit == 1;
        if (coInit != S_OK && coInit != 1 && coInit != RPC_E_CHANGED_MODE)
            return null;

        IShellItemImageFactory? factory = null;
        IntPtr hBitmap = IntPtr.Zero;

        try
        {
            Guid iid = typeof(IShellItemImageFactory).GUID;
            uint hr = SHCreateItemFromParsingName(filePath, IntPtr.Zero, iid, out factory);
            if (hr != S_OK || factory is null)
                return null;

            var sz = new SIZE { cx = pixelSize, cy = pixelSize };
            hr = factory.GetImage(sz, SIIGBF.SIIGBF_RESIZETOFIT | SIIGBF.SIIGBF_BIGGERSIZEOK, out hBitmap);
            if (hr != S_OK || hBitmap == IntPtr.Zero)
                return null;

            var source = Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hBitmap != IntPtr.Zero)
                _ = DeleteObject(hBitmap);

            if (factory is not null && Marshal.IsComObject(factory))
                Marshal.ReleaseComObject(factory);

            if (shouldUninit)
                CoUninitialize();
        }
    }
}
