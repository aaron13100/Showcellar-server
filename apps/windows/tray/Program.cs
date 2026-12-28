// Adapted from jellyfin-server-windows, Copyright (c) 2019 Froghut, MIT.
// SlopTank modification notice: added or changed by SlopTank on 2026-12-28.
using System;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;

namespace Showcellar.Windows;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 0 && args[0] != "--enable-startup" && args[0] != "--service")
        {
            try
            {
                return InstallMaintenance.Run(args);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error.Message);
                return 1;
            }
        }

        try
        {
            var service = InstalledPaths.InstalledAsService();
            if (service && !InstallMaintenance.IsAdministrator())
            {
                using var process = Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--service")
                {
                    UseShellExecute = true,
                    Verb = "runas",
                });
                return 0;
            }

            if (!service)
            {
                InstallMaintenance.CheckBasicUser();
            }

            using var mutex = new Mutex(true, @"Global\Showcellar.Tray", out var created);
            if (!created)
            {
                return 0;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (!service && Array.IndexOf(args, "--enable-startup") >= 0)
            {
                InstallMaintenance.StartupEnabled = true;
            }

            using var tray = new TrayApplicationContext(service);
            Application.Run(tray);
            GC.KeepAlive(mutex);
            return 0;
        }
        catch (Exception error)
        {
            LauncherLog.Write(error.ToString());
            MessageBox.Show(error.Message, "Showcellar", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
