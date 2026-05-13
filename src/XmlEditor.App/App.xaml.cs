using System;
using System.IO;
using System.Windows;
using XmlEditor.App.Mvvm;
using XmlEditor.App.Services;
using XmlEditor.App.Themes;

namespace XmlEditor.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Handle one-shot registration commands (used when the user clicks
        // "Make default XML viewer" — we relaunch ourselves with the flag so
        // registration succeeds even if the running exe is locked).
        if (TryHandleRegistrationArgs(e.Args)) return;

        // Restore the previously-chosen theme before the main window opens
        // so users don't see a light → dark flash on launch.
        ThemeManager.LoadAndApply();

        var window = new MainWindow();
        MainWindow = window;

        var pendingFile = FindFileArg(e.Args);
        if (pendingFile is not null)
        {
            // Defer until the window is loaded and its view-model is wired.
            window.Loaded += async (_, _) =>
            {
                if (window.DataContext is MainViewModel vm)
                    await vm.LoadAsync(pendingFile);
            };
        }

        window.Show();
    }

    private bool TryHandleRegistrationArgs(string[] args)
    {
        foreach (var arg in args)
        {
            if (string.Equals(arg, "--register", StringComparison.OrdinalIgnoreCase))
            {
                try { FileAssociation.Register(); Shutdown(0); }
                catch (Exception ex) { Console.Error.WriteLine(ex.Message); Shutdown(1); }
                return true;
            }
            if (string.Equals(arg, "--unregister", StringComparison.OrdinalIgnoreCase))
            {
                try { FileAssociation.Unregister(); Shutdown(0); }
                catch (Exception ex) { Console.Error.WriteLine(ex.Message); Shutdown(1); }
                return true;
            }
        }
        return false;
    }

    private static string? FindFileArg(string[] args)
    {
        foreach (var arg in args)
        {
            if (string.IsNullOrWhiteSpace(arg)) continue;
            if (arg.StartsWith("-")) continue;
            if (File.Exists(arg)) return arg;
        }
        return null;
    }
}
