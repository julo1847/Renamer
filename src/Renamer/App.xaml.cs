// src/Renamer/App.xaml.cs
// C# 12 / WPF .NET 8 / Windows x64 / Renamer.exe

using System.Windows;
using System.Windows.Threading;

namespace Renamer;

public partial class App : Application
{
    public App()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(
            $"Une erreur inattendue est survenue :\n{e.Exception.Message}",
            "Renamer — Erreur",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }
}
