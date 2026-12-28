// SlopTank modification notice: added or changed by SlopTank on 2026-12-28.
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;
using Microsoft.Win32;

namespace Showcellar.Windows;

internal static class InstallMaintenance
{
    private const string StopEvent = @"Global\Showcellar.Tray.Stop";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ServiceKey = @"SYSTEM\CurrentControlSet\Services\" + InstalledPaths.ServiceName;
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(90);
    private static readonly SecurityIdentifier NetworkService = new SecurityIdentifier(WellKnownSidType.NetworkServiceSid, null);

    public static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static bool StartupEnabled
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey);
            return run?.GetValue(InstalledPaths.TrayName) != null;
        }

        set
        {
            using var run = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value)
            {
                run.SetValue(InstalledPaths.TrayName, WindowsCommand.Arguments(InstalledPaths.Tray));
            }
            else
            {
                run.DeleteValue(InstalledPaths.TrayName, false);
            }
        }
    }

    public static void CheckBasicUser()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (BasicUser() is string owner && !string.Equals(owner, identity.User?.Value, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Start Showcellar from the Windows account that installed it.");
        }

        const int tokenElevationType = 18;
        const int elevatedSplitToken = 2;
        if (GetTokenInformation(identity.Token, tokenElevationType, out var elevation, sizeof(int), out _)
            && elevation == elevatedSplitToken)
        {
            throw new InvalidOperationException("Open Showcellar from Start to run it with your normal Windows permissions.");
        }
    }

    public static int Run(string[] args)
    {
        if (!IsAdministrator())
        {
            throw new InvalidOperationException("Windows administrator permission is required for installation maintenance.");
        }

        switch (args[0])
        {
            case "--check-paths":
                InstalledPaths.CheckFolders();
                InstalledPaths.CheckTree(InstalledPaths.Program);
                using (OpenOwnedService()) { }
                return 0;
            case "--check-delete-data":
                InstalledPaths.CheckDeletableData();
                return 0;
            case "--stop-installed":
                return StopInstalled();
            case "--prepare-data" when args.Length == 2:
                return PrepareData(args[1]);
            case "--remove-startup":
                RemoveStartup();
                return 0;
            default:
                throw new ArgumentException("Unknown installation operation.");
        }
    }

    public static EventWaitHandle CreateTrayStopEvent()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var acl = new EventWaitHandleSecurity();
        foreach (var sid in new[] { identity.User, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) })
        {
            acl.AddAccessRule(new EventWaitHandleAccessRule(sid, EventWaitHandleRights.FullControl, AccessControlType.Allow));
        }

        return new EventWaitHandle(false, EventResetMode.AutoReset, StopEvent, out _, acl);
    }

    public static ServiceController OpenOwnedService()
    {
        using var registration = Registry.LocalMachine.OpenSubKey(ServiceKey);
        if (registration == null)
        {
            return null;
        }

        using var parameters = registration.OpenSubKey("Parameters");
        if (!InstalledPaths.SamePath(registration.GetValue("ImagePath") as string, InstalledPaths.Nssm)
            || !InstalledPaths.SamePath(parameters?.GetValue("Application") as string, InstalledPaths.Server))
        {
            throw new InvalidOperationException("The ShowcellarServer service points outside Showcellar's program folder.");
        }

        return new ServiceController(InstalledPaths.ServiceName);
    }

    public static void StopService(ServiceController service)
    {
        service.Refresh();
        if (service.Status == ServiceControllerStatus.StartPending)
        {
            service.WaitForStatus(ServiceControllerStatus.Running, StopTimeout);
        }

        service.Refresh();
        if (service.Status == ServiceControllerStatus.Stopped)
        {
            return;
        }

        if (service.Status != ServiceControllerStatus.StopPending)
        {
            service.Stop();
        }

        service.WaitForStatus(ServiceControllerStatus.Stopped, StopTimeout);
    }

    public static void EnableServiceStartup() => RunSystem("sc.exe", "config", InstalledPaths.ServiceName, "start=", "auto");

    public static void GrantServiceData(bool includeImportedFiles)
    {
        InstalledPaths.CheckFolders();
        var root = Directory.CreateDirectory(InstalledPaths.Data);
        GrantDirectory(root, NetworkService);
        if (includeImportedFiles)
        {
            GrantProtectedChildren(root);
        }
    }

    private static int StopInstalled()
    {
        InstalledPaths.CheckFolders();
        using var service = OpenOwnedService();
        var wasRunning = service != null && service.Status != ServiceControllerStatus.Stopped
            && service.Status != ServiceControllerStatus.StopPending;

        var tray = FindProgram(InstalledPaths.Tray);
        if (tray.Length != 0)
        {
            using var signal = EventWaitHandle.OpenExisting(StopEvent, EventWaitHandleRights.Modify);
            signal.Set();
            WaitForPrograms(tray, "the Showcellar tray");
        }

        if (service != null)
        {
            StopService(service);
        }

        WaitForPrograms(FindProgram(InstalledPaths.Server), "the Showcellar server");
        return wasRunning ? 10 : 0;
    }

    private static Process[] FindProgram(string path) => Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path))
        .Where(process =>
        {
            try
            {
                if (InstalledPaths.SamePath(process.MainModule?.FileName, path))
                {
                    return true;
                }
            }
            catch (Exception error) when (error is InvalidOperationException || error is Win32Exception)
            {
                // The candidate exited or does not permit reading its executable path.
            }

            process.Dispose();
            return false;
        }).ToArray();

    private static void WaitForPrograms(Process[] processes, string description)
    {
        var elapsed = Stopwatch.StartNew();
        try
        {
            foreach (var process in processes)
            {
                if (!process.WaitForExit(Math.Max(0, (int)(StopTimeout - elapsed.Elapsed).TotalMilliseconds)))
                {
                    throw new System.TimeoutException($"Windows is still waiting for {description} to shut down.");
                }
            }
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    private static int PrepareData(string mode)
    {
        InstalledPaths.CheckFolders();
        if (mode == "Service")
        {
            GrantServiceData(false);
            return 0;
        }

        if (mode != "Basic")
        {
            throw new ArgumentException("Installation mode must be Basic or Service.");
        }

        var sid = BasicUser() is string user ? new SecurityIdentifier(user) : DesktopUser();
        if (sid == null)
        {
            return 11;
        }

        GrantDirectory(Directory.CreateDirectory(InstalledPaths.Data), sid);
        using var machine = Microsoft.Win32.RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
        using var registration = machine.CreateSubKey(InstalledPaths.RegistryKey);
        registration.SetValue("BasicUserSid", sid.Value);
        return 0;
    }

    private static void GrantDirectory(DirectoryInfo directory, SecurityIdentifier sid)
    {
        var acl = directory.GetAccessControl(AccessControlSections.Access);
        acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.Modify,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        directory.SetAccessControl(acl);
    }

    private static void GrantProtectedChildren(DirectoryInfo directory)
    {
        foreach (var child in directory.EnumerateFileSystemInfos())
        {
            if ((child.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }

            if (child is DirectoryInfo subdirectory)
            {
                if (subdirectory.GetAccessControl(AccessControlSections.Access).AreAccessRulesProtected)
                {
                    GrantDirectory(subdirectory, NetworkService);
                }

                GrantProtectedChildren(subdirectory);
            }
            else if (child is FileInfo file)
            {
                var acl = file.GetAccessControl(AccessControlSections.Access);
                if (acl.AreAccessRulesProtected)
                {
                    acl.AddAccessRule(new FileSystemAccessRule(NetworkService, FileSystemRights.Modify, AccessControlType.Allow));
                    file.SetAccessControl(acl);
                }
            }
        }
    }

    private static string BasicUser()
    {
        using var machine = Microsoft.Win32.RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
        using var registration = machine.OpenSubKey(InstalledPaths.RegistryKey);
        return registration?.GetValue("BasicUserSid") as string;
    }

    private static void RemoveStartup()
    {
        var sid = BasicUser();
        if (sid == null)
        {
            return;
        }

        using (var loaded = Registry.Users.OpenSubKey(sid))
        {
            if (loaded != null)
            {
                DeleteStartupValue(sid);
                return;
            }
        }

        using var profile = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + sid);
        if (profile?.GetValue("ProfileImagePath") is string home && File.Exists(Path.Combine(home, "NTUSER.DAT")))
        {
            // An uninstaller run under a different administrator can also clean a signed-out user's entry.
            const string temporaryHive = "ShowcellarUninstall";
            RunSystem("reg.exe", "load", @"HKU\" + temporaryHive, Path.Combine(home, "NTUSER.DAT"));
            try
            {
                DeleteStartupValue(temporaryHive);
            }
            finally
            {
                RunSystem("reg.exe", "unload", @"HKU\" + temporaryHive);
            }
        }
    }

    private static void DeleteStartupValue(string hive)
    {
        using var run = Registry.Users.OpenSubKey(hive + "\\" + RunKey, true);
        run?.DeleteValue(InstalledPaths.TrayName, false);
    }

    private static void RunSystem(string name, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, name), WindowsCommand.Arguments(arguments))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{name} {arguments[0]} returned Windows exit code {process.ExitCode}.");
        }
    }

    private static SecurityIdentifier DesktopUser()
    {
        GetWindowThreadProcessId(GetShellWindow(), out var shell);
        if (shell != 0)
        {
            return ProcessUser(shell);
        }

        var session = WTSGetActiveConsoleSessionId();
        foreach (var process in Process.GetProcessesByName("explorer"))
        {
            using (process)
            {
                if (process.SessionId == session && ProcessUser((uint)process.Id) is SecurityIdentifier sid)
                {
                    return sid;
                }
            }
        }

        return null;
    }

    private static SecurityIdentifier ProcessUser(uint processId)
    {
        var process = OpenProcess(0x1000, false, processId);
        if (process == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            if (!OpenProcessToken(process, 8, out var token))
            {
                return null;
            }

            try
            {
                using var identity = new WindowsIdentity(token);
                return identity.User;
            }
            finally
            {
                CloseHandle(token);
            }
        }
        finally
        {
            CloseHandle(process);
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint rights, bool inherit, uint processId);

    [DllImport("advapi32.dll")]
    private static extern bool OpenProcessToken(IntPtr process, uint rights, out IntPtr token);

    [DllImport("advapi32.dll")]
    private static extern bool GetTokenInformation(IntPtr token, int informationClass, out int information, int length, out int returnedLength);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
