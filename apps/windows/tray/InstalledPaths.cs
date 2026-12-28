// SlopTank modification notice: added or changed by SlopTank on 2026-12-28.
using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Showcellar.Windows;

internal static class InstalledPaths
{
    public const string RegistryKey = @"Software\Showcellar\Server";
    public const string ServiceName = "ShowcellarServer";
    public const string TrayName = "ShowcellarTray";

    public static string Program { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Showcellar", "Server");
    public static string Data { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Showcellar", "Server");
    public static string Config => Path.Combine(Data, "config");
    public static string Cache => Path.Combine(Data, "cache");
    public static string Logs => Path.Combine(Data, "log");
    public static string Server => Path.Combine(Program, "jellyfin.exe");
    public static string Tray => Path.Combine(Program, TrayName + ".exe");
    public static string Nssm => Path.Combine(Program, "nssm.exe");
    public static string Network => Path.Combine(Config, "network.xml");
    public static string DeviceId => Path.Combine(Data, "data", "device.txt");
    public static string FirstReady => Path.Combine(Data, ".showcellar-ready");

    public static bool InstalledAsService()
    {
        using var machine = Microsoft.Win32.RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
        using var registration = machine.OpenSubKey(RegistryKey);
        if (registration == null
            || !SamePath(registration.GetValue("InstallFolder") as string, Program)
            || !SamePath(registration.GetValue("DataFolder") as string, Data))
        {
            throw new InvalidOperationException("Showcellar's installation record is missing or points outside its fixed folders. Run the installer again.");
        }

        CheckFolders();
        return registration.GetValue("Mode") switch
        {
            "Basic" => false,
            "Service" => true,
            _ => throw new InvalidOperationException("Showcellar's installation mode is missing. Run the installer again."),
        };
    }

    public static void CheckFolders()
    {
        if (string.IsNullOrEmpty(Path.GetPathRoot(Program)) || string.IsNullOrEmpty(Path.GetPathRoot(Data)))
        {
            throw new IOException("Windows did not provide the standard installation folders.");
        }

        using var machine = Microsoft.Win32.RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
        using var jellyfin = machine.OpenSubKey(@"Software\Jellyfin\Server");
        if (Overlaps(jellyfin?.GetValue("DataFolder") as string, Data)
            || Overlaps(jellyfin?.GetValue("InstallFolder") as string, Program))
        {
            throw new IOException("The Showcellar program or data folder overlaps Jellyfin's installation. Choose a separate folder for Jellyfin before continuing.");
        }

        CheckAncestors(Program);
        CheckAncestors(Data);
        CheckAncestors(Config);
        CheckAncestors(Cache);
        CheckAncestors(Logs);
    }

    public static void CheckAncestors(string path)
    {
        for (var directory = new DirectoryInfo(path); directory != null; directory = directory.Parent)
        {
            RejectLink(directory);
        }
    }

    public static void CheckTree(string path)
    {
        var directory = new DirectoryInfo(path);
        RejectLink(directory);
        if (!directory.Exists)
        {
            return;
        }

        foreach (var child in directory.EnumerateFileSystemInfos())
        {
            RejectLink(child);
            if (child is DirectoryInfo subdirectory)
            {
                CheckTree(subdirectory.FullName);
            }
        }
    }

    public static void CheckDeletableData()
    {
        CheckFolders();
        CheckTree(Data);
        var libraries = Path.Combine(Data, "root");
        if (!Directory.Exists(libraries))
        {
            return;
        }

        var locations = Directory.EnumerateFiles(libraries, "options.xml", SearchOption.AllDirectories)
            .SelectMany(file => XDocument.Load(file).Descendants("PathInfos").Descendants("Path").Select(path => path.Value))
            .Concat(Directory.EnumerateFiles(libraries, "*.mblink", SearchOption.AllDirectories).Select(File.ReadAllText));
        if (locations.Any(path => Overlaps(path.Trim(), Data)))
        {
            throw new IOException("A media library overlaps Showcellar's data folder. The uninstaller must keep the data to protect that library.");
        }
    }

    public static bool SamePath(string first, string second) => !string.IsNullOrWhiteSpace(first)
        && string.Equals(FullPath(first), FullPath(second), StringComparison.OrdinalIgnoreCase);

    private static bool Overlaps(string first, string second)
    {
        if (string.IsNullOrWhiteSpace(first) || !Path.IsPathRooted(first))
        {
            return false;
        }

        var left = FullPath(first) + Path.DirectorySeparatorChar;
        var right = FullPath(second) + Path.DirectorySeparatorChar;
        return left.StartsWith(right, StringComparison.OrdinalIgnoreCase)
            || right.StartsWith(left, StringComparison.OrdinalIgnoreCase);
    }

    private static string FullPath(string path) => Path.GetFullPath(path.Trim('"')).TrimEnd('\\', '/');

    private static void RejectLink(FileSystemInfo node)
    {
        // Missing paths report attributes of -1 on .NET Framework.
        var attributes = node.Attributes;
        if (attributes != (FileAttributes)(-1) && (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException($"Showcellar will not follow the link at {node.FullName}.");
        }
    }
}
