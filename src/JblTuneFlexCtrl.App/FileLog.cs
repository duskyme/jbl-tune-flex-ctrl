using System;
using System.IO;
using JblTuneFlexCtrl.Core.Protocol;

namespace JblTuneFlexCtrl.App;

/// <summary>Appends every protocol/session log entry to %LOCALAPPDATA%\JblTuneFlexCtrl\app.log.</summary>
internal static class FileLog
{
    private static readonly object Gate = new();
    public static readonly string Path = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JblTuneFlexCtrl", "app.log");

    public static void Write(LogEntry e)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                File.AppendAllText(Path, $"{e.Time:yyyy-MM-dd HH:mm:ss.fff} {e.Direction.ToString().ToUpperInvariant(),-4} {e.Text}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
