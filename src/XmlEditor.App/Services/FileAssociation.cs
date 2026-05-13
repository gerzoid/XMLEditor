using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace XmlEditor.App.Services;

/// <summary>
/// Registers the app under HKCU so that .xml files can be opened with it.
/// Windows 10/11 still requires the user to confirm the default via the
/// "Open with" dialog (UserChoice is hash-protected), so we register the
/// ProgID and Applications entry, then nudge the user to that dialog.
/// </summary>
public static class FileAssociation
{
    private const string ProgId = "XmlEditor.App.xml";
    private const string AppRegName = "XmlEditor.App.exe";
    private const string FriendlyName = "XML Editor";
    private const string FileTypeDescription = "XML Document (XML Editor)";

    public static string ExecutablePath
    {
        get
        {
            var path = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(path) && File.Exists(path)) return path;
            // Fallback for older runtimes / odd hosting scenarios.
            return Process.GetCurrentProcess().MainModule?.FileName
                ?? throw new InvalidOperationException("Cannot resolve executable path.");
        }
    }

    public static void Register()
    {
        var exe = ExecutablePath;
        var command = $"\"{exe}\" \"%1\"";

        // 1. The ProgID itself — describes how to open files of this type.
        using (var progId = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}"))
        {
            progId.SetValue("", FileTypeDescription);
            progId.SetValue("FriendlyTypeName", FileTypeDescription);
            using var defaultIcon = progId.CreateSubKey("DefaultIcon");
            defaultIcon.SetValue("", $"\"{exe}\",0");
            using var openCmd = progId.CreateSubKey(@"shell\open\command");
            openCmd.SetValue("", command);
        }

        // 2. Attach the ProgID to .xml's OpenWithProgIds list. We don't
        //    overwrite the .xml default — Windows guards that via UserChoice
        //    — we just make sure our handler shows up in "Open with".
        using (var ext = Registry.CurrentUser.CreateSubKey(@"Software\Classes\.xml"))
        using (var openWith = ext.CreateSubKey("OpenWithProgIds"))
        {
            openWith.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.None);
        }

        // 3. The Applications entry — populates the "Open with" dialog and
        //    gives the app a friendly name there.
        using (var app = Registry.CurrentUser.CreateSubKey($@"Software\Classes\Applications\{AppRegName}"))
        {
            app.SetValue("FriendlyAppName", FriendlyName);
            using var openCmd = app.CreateSubKey(@"shell\open\command");
            openCmd.SetValue("", command);
            using var supported = app.CreateSubKey("SupportedTypes");
            supported.SetValue(".xml", "");
        }

        // Tell Explorer to pick up the new associations without a reboot.
        NotifyShellAssocChanged();
    }

    public static void Unregister()
    {
        SafeDelete($@"Software\Classes\{ProgId}");
        SafeDelete($@"Software\Classes\Applications\{AppRegName}");

        using (var openWith = Registry.CurrentUser.OpenSubKey(
            @"Software\Classes\.xml\OpenWithProgIds", writable: true))
        {
            openWith?.DeleteValue(ProgId, throwOnMissingValue: false);
        }

        NotifyShellAssocChanged();
    }

    /// <summary>Opens the Windows Settings page for choosing default apps by
    /// file type, so the user can finish making us the default .xml handler.</summary>
    public static void OpenDefaultAppsSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true });
        }
        catch
        {
            // ignore — settings URI is best-effort.
        }
    }

    private static void SafeDelete(string subkey)
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(subkey, throwOnMissingSubKey: false); }
        catch { /* best-effort */ }
    }

    private static void NotifyShellAssocChanged()
    {
        // SHCNE_ASSOCCHANGED = 0x08000000, SHCNF_IDLIST = 0
        NativeMethods.SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
    }

    private static class NativeMethods
    {
        [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
        public static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);
    }
}
