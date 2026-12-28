// SlopTank modification notice: added or changed by SlopTank on 2026-12-28.
using System;
using System.IO;

namespace Showcellar.Windows;

internal static class LauncherLog
{
    public static void Write(string message)
    {
        try
        {
            if (Directory.Exists(InstalledPaths.Logs))
            {
                InstalledPaths.CheckAncestors(InstalledPaths.Logs);
                File.AppendAllText(Path.Combine(InstalledPaths.Logs, "launcher.log"), $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
            }
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
        {
            // The caller can still show the original failure when the log is unavailable.
        }
    }
}
