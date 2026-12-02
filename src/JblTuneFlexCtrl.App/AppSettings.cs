using System;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace JblTuneFlexCtrl.App;

/// <summary>User prefs + HKCU Run entry for logon autostart (launches with --minimized).</summary>
internal static class AppSettings
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "JblTuneFlexCtrl";

    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "JblTuneFlexCtrl", "settings.json");

    public static bool CloseToTrayHintShown { get; set; }

    public static void Load()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(SettingsPath));
            if (doc.RootElement.TryGetProperty("closeToTrayHintShown", out var v))
                CloseToTrayHintShown = v.GetBoolean();
        }
        catch { /* keep defaults */ }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath,
                JsonSerializer.Serialize(new { closeToTrayHintShown = CloseToTrayHintShown }));
        }
        catch { /* ignore */ }
    }

    /// <summary>True when a Run entry points at this (or any) JblTuneFlexCtrl.exe with --minimized.</summary>
    public static bool IsStartWithWindowsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var value = key?.GetValue(RunValueName) as string;
            return !string.IsNullOrWhiteSpace(value);
        }
        catch { return false; }
    }

    public static void SetStartWithWindows(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, true)
            ?? throw new InvalidOperationException("Could not open the Windows Run registry key.");

        if (!enabled)
        {
            key.DeleteValue(RunValueName, throwOnMissingValue: false);
            return;
        }

        var exe = Environment.ProcessPath
            ?? throw new InvalidOperationException("Could not resolve the current executable path.");
        key.SetValue(RunValueName, $"\"{exe}\" --minimized");
    }
}
