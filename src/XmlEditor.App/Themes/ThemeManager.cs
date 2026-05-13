using System;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;

namespace XmlEditor.App.Themes;

/// <summary>
/// Swaps app-wide palette colors at runtime and persists the choice between
/// runs. The brushes in App.xaml are referenced via DynamicResource, so
/// replacing entries in Application.Resources triggers a resource-changed
/// notification and the visual tree redraws automatically.
/// </summary>
public static class ThemeManager
{
    public enum Mode { Light, Dark }

    public static Mode Current { get; private set; } = Mode.Light;

    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "XmlEditor", "settings.json");

    public static void Apply(Mode mode)
    {
        var res = Application.Current?.Resources;
        if (res is null) return;
        if (mode == Mode.Dark) ApplyDark(res);
        else ApplyLight(res);
        Current = mode;
        Save(mode);
    }

    /// <summary>
    /// Called once at app startup to restore the previously-saved theme. We
    /// intentionally don't write on first load — only when the user actually
    /// flips the toggle (Apply does that). Missing or unreadable settings
    /// silently fall back to Light.
    /// </summary>
    public static Mode LoadAndApply()
    {
        var mode = ReadFromDisk();
        var res = Application.Current?.Resources;
        if (res is not null)
        {
            if (mode == Mode.Dark) ApplyDark(res);
            else ApplyLight(res);
        }
        Current = mode;
        return mode;
    }

    private static Mode ReadFromDisk()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return Mode.Light;
            using var fs = File.OpenRead(SettingsPath);
            var doc = JsonDocument.Parse(fs);
            if (doc.RootElement.TryGetProperty("theme", out var v) &&
                v.GetString() is string s &&
                string.Equals(s, "dark", StringComparison.OrdinalIgnoreCase))
                return Mode.Dark;
        }
        catch { /* malformed or locked — fall through to Light */ }
        return Mode.Light;
    }

    private static void Save(Mode mode)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            var json = JsonSerializer.Serialize(new { theme = mode == Mode.Dark ? "dark" : "light" });
            File.WriteAllText(SettingsPath, json);
        }
        catch { /* persistence is best-effort; we don't surface IO errors here */ }
    }

    private static void ApplyLight(ResourceDictionary res)
    {
        Set(res, "BgBrush",             0xF6, 0xF8, 0xFA);
        Set(res, "SurfaceBrush",        0xFF, 0xFF, 0xFF);
        Set(res, "SurfaceAltBrush",     0xF0, 0xF3, 0xF6);
        Set(res, "SurfaceHoverBrush",   0xF0, 0xF3, 0xF6);
        Set(res, "SurfacePressedBrush", 0xE1, 0xE7, 0xEE);
        Set(res, "BorderBrush",         0xD0, 0xD7, 0xDE);
        Set(res, "BorderStrongBrush",   0xAF, 0xB8, 0xC1);
        Set(res, "TextBrush",           0x1F, 0x23, 0x28);
        Set(res, "TextSecondaryBrush",  0x65, 0x6D, 0x76);
        Set(res, "TextDisabledBrush",   0x6E, 0x76, 0x81);
        Set(res, "AccentBrush",         0x09, 0x69, 0xDA);
        Set(res, "AccentHoverBrush",    0x08, 0x60, 0xC7);
        Set(res, "AccentLightBrush",    0xDD, 0xF4, 0xFF);
        Set(res, "DangerBrush",         0xCF, 0x22, 0x2E);
        Set(res, "WarningBrush",        0x9A, 0x67, 0x00);
        Set(res, "SuccessBrush",        0x1A, 0x7F, 0x37);
        Set(res, "HighlightBrush",      0xFF, 0xF5, 0x9D);
        Set(res, "SelectionBrush",      0xD6, 0xE4, 0xFF);
        Set(res, "ValueTextBrush",      0x15, 0x57, 0x99);
        Set(res, "AttributeTextBrush",  0x7F, 0x5A, 0x00);
    }

    private static void ApplyDark(ResourceDictionary res)
    {
        Set(res, "BgBrush",             0x0D, 0x11, 0x17);
        Set(res, "SurfaceBrush",        0x16, 0x1B, 0x22);
        Set(res, "SurfaceAltBrush",     0x1F, 0x26, 0x30);
        Set(res, "SurfaceHoverBrush",   0x26, 0x2D, 0x38);
        Set(res, "SurfacePressedBrush", 0x30, 0x36, 0x3D);
        Set(res, "BorderBrush",         0x30, 0x36, 0x3D);
        Set(res, "BorderStrongBrush",   0x6E, 0x76, 0x81);
        Set(res, "TextBrush",           0xE6, 0xED, 0xF3);
        Set(res, "TextSecondaryBrush",  0x9B, 0xA4, 0xAE);
        Set(res, "TextDisabledBrush",   0x8B, 0x94, 0x9E);
        Set(res, "AccentBrush",         0x2F, 0x81, 0xF7);
        Set(res, "AccentHoverBrush",    0x58, 0xA6, 0xFF);
        Set(res, "AccentLightBrush",    0x1F, 0x2A, 0x4D);
        Set(res, "DangerBrush",         0xF8, 0x51, 0x49);
        Set(res, "WarningBrush",        0xD2, 0x99, 0x22);
        Set(res, "SuccessBrush",        0x3F, 0xB9, 0x50);
        Set(res, "HighlightBrush",      0x5C, 0x4A, 0x14);
        Set(res, "SelectionBrush",      0x1F, 0x3A, 0x6B);
        Set(res, "ValueTextBrush",      0x79, 0xC0, 0xFF);
        Set(res, "AttributeTextBrush",  0xFF, 0xAB, 0x70);
    }

    /// <summary>
    /// Replaces the brush instance in the resource dictionary. We don't
    /// mutate the existing brush because WPF auto-freezes Freezables that
    /// live in sealed Style.Setter values — the brushes from App.xaml's
    /// styles end up immutable. Replacing the dictionary entry triggers a
    /// resource-changed event, and DynamicResource consumers re-bind.
    /// </summary>
    private static void Set(ResourceDictionary res, string key, byte r, byte g, byte b)
    {
        res[key] = new SolidColorBrush(Color.FromRgb(r, g, b));
    }
}
