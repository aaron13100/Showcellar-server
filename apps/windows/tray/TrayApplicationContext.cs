// Adapted from jellyfin-server-windows, Copyright (c) 2019 Froghut, MIT.
// SlopTank modification notice: added or changed by SlopTank on 2026-12-28.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Showcellar.Windows;

internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly bool _asService;
    private readonly ServerRuntime _server;
    private readonly LauncherAddons _addons = new LauncherAddons();
    private readonly Control _dispatcher = new Control();
    private readonly ContextMenuStrip _menu = new ContextMenuStrip();
    private readonly ToolStripMenuItem _start;
    private readonly ToolStripMenuItem _stop;
    private readonly ToolStripMenuItem _open;
    private readonly ToolStripMenuItem _startupChoice;
    private readonly Icon _art;
    private readonly NotifyIcon _icon;
    private readonly EventWaitHandle _maintenance;
    private readonly RegisteredWaitHandle _maintenanceRegistration;
    private CancellationTokenSource _startup;
    private Task _startTask;
    private ServerNetwork _network;
    private bool _ending;
    private bool _exitRequested;

    public TrayApplicationContext(bool asService)
    {
        _asService = asService;
        _server = new ServerRuntime(asService);
        _dispatcher.CreateControl();
        _ = _dispatcher.Handle;
        // Force creation on this UI thread before maintenance can dispatch a stop from another session.
        _maintenance = InstallMaintenance.CreateTrayStopEvent();
        _maintenanceRegistration = ThreadPool.RegisterWaitForSingleObject(_maintenance,
            (_, _) => _dispatcher.BeginInvoke((Action)RequestMaintenance), null, Timeout.Infinite, false);

        _start = new ToolStripMenuItem("Start", null, (_, _) => Start(false));
        _stop = new ToolStripMenuItem("Stop", null, async (_, _) => await EndAsync(true, false));
        _open = new ToolStripMenuItem("Open Library", null, (_, _) => OpenLibrary());
        _menu.ShowImageMargin = false;
        _menu.Items.AddRange(new ToolStripItem[] { _start, _stop, new ToolStripSeparator(), _open });

        var extra = new List<LauncherAddons.MenuEntry>();
        foreach (var item in _addons.LoadMenu())
        {
            if (item.NeedsServer)
            {
                _menu.Items.Add(MenuItem(item));
            }
            else
            {
                extra.Add(item);
            }
        }

        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(new ToolStripMenuItem("Open Logs", null, (_, _) => Open(InstalledPaths.Logs)));
        if (!_asService)
        {
            _startupChoice = new ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleStartup());
            _menu.Items.Add(_startupChoice);
        }

        _menu.Items.Add(new ToolStripSeparator());
        foreach (var item in extra)
        {
            _menu.Items.Add(MenuItem(item));
        }

        _menu.Items.Add(new ToolStripMenuItem("Quit", null, async (_, _) => await EndAsync(!_asService, true)));
        _menu.Opening += (_, _) => RefreshMenu();
        _art = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        _icon = new NotifyIcon { Icon = _art, ContextMenuStrip = _menu, Visible = true, Text = "Showcellar" };
        _icon.DoubleClick += (_, _) => OpenLibrary();
        Application.Idle += OnFirstIdle;
    }

    private void OnFirstIdle(object sender, EventArgs args)
    {
        Application.Idle -= OnFirstIdle;
        Start(!File.Exists(InstalledPaths.FirstReady));
    }

    private void Start(bool openWhenReady)
    {
        if (_ending || _startTask?.IsCompleted == false || (_network != null && _server.IsRunning))
        {
            return;
        }

        _network = null;
        _startup?.Dispose();
        _startup = new CancellationTokenSource();
        _startTask = StartCoreAsync(openWhenReady, _startup.Token);
    }

    private async Task StartCoreAsync(bool openWhenReady, CancellationToken cancellation)
    {
        var startedHere = false;
        try
        {
            var firstReady = !File.Exists(InstalledPaths.FirstReady);
            var running = _server.IsRunning;
            if (!running)
            {
                InstalledPaths.CheckFolders();
                Directory.CreateDirectory(InstalledPaths.Config);
                Directory.CreateDirectory(InstalledPaths.Cache);
                Directory.CreateDirectory(InstalledPaths.Logs);
                if (firstReady && !await _addons.BeforeAsync())
                {
                    if (!cancellation.IsCancellationRequested)
                    {
                        _icon.ShowBalloonTip(6000, "Setup stopped", "Choose Start in the Showcellar tray menu to try again.", ToolTipIcon.Info);
                    }

                    return;
                }

                cancellation.ThrowIfCancellationRequested();
                if (_asService && firstReady)
                {
                    InstallMaintenance.GrantServiceData(_addons.HasSetup);
                }
            }

            var network = running ? ServerNetwork.Read(InstalledPaths.Network) : ServerNetwork.Prepare(InstalledPaths.Network);
            if (!running)
            {
                _server.Start();
                startedHere = true;
            }

            await _server.WaitForReadinessAsync(network, cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (firstReady)
            {
                if (_asService)
                {
                    InstallMaintenance.EnableServiceStartup();
                }

                File.WriteAllText(InstalledPaths.FirstReady, string.Empty);
            }

            _network = network;
            _ = _addons.AfterAsync();
            if (openWhenReady || firstReady)
            {
                OpenLibrary();
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Stop and Quit use the normal shutdown path below.
        }
        catch (Exception error)
        {
            if (cancellation.IsCancellationRequested)
            {
                return;
            }

            var lastError = startedHere ? _server.LastError() : null;
            if (startedHere && _server.IsRunning)
            {
                try
                {
                    await _server.StopAsync();
                }
                catch (Exception stopError)
                {
                    LauncherLog.Write(stopError.ToString());
                }
            }

            if (!cancellation.IsCancellationRequested)
            {
                ShowError($"Showcellar could not start.\n\n{error.Message}"
                    + (string.IsNullOrEmpty(lastError) ? "" : $"\n\nLast server error\n{lastError}")
                    + $"\n\nLogs are in {InstalledPaths.Logs}.");
            }
        }
    }

    private async void RequestMaintenance() => await EndAsync(true, true);

    private async Task EndAsync(bool stopServer, bool exit)
    {
        _exitRequested |= exit;
        if (_ending)
        {
            return;
        }

        _ending = true;
        try
        {
            _startup?.Cancel();
            await _addons.StopSetupAsync();
            if (_startTask != null)
            {
                await _startTask;
            }

            if (stopServer)
            {
                await _server.StopAsync();
                _network = null;
            }

            if (_exitRequested)
            {
                _addons.StopMenu();
                _icon.Visible = false;
                ExitThread();
            }
        }
        catch (Exception error)
        {
            _exitRequested = false;
            ShowError(error.Message);
        }
        finally
        {
            _ending = false;
        }
    }

    private ToolStripMenuItem MenuItem(LauncherAddons.MenuEntry item)
    {
        return new ToolStripMenuItem(item.Title, null, (_, _) =>
        {
            try
            {
                _addons.RunMenu(item, _network?.Library);
            }
            catch (Exception error)
            {
                ShowError(error.Message);
            }
        }) { Tag = item };
    }

    private void RefreshMenu()
    {
        var running = !_ending && _server.IsRunning;
        var starting = _startTask?.IsCompleted == false;
        _start.Enabled = !_ending && !starting && (!running || _network == null);
        _stop.Enabled = !_ending && (starting || running);
        _open.Enabled = running && _network != null;
        if (_startupChoice != null)
        {
            _startupChoice.Checked = InstallMaintenance.StartupEnabled;
        }

        foreach (ToolStripItem item in _menu.Items)
        {
            if (item.Tag is LauncherAddons.MenuEntry menu && menu.NeedsServer)
            {
                item.Enabled = _open.Enabled;
            }
        }
    }

    private void ToggleStartup()
    {
        try
        {
            InstallMaintenance.StartupEnabled = !InstallMaintenance.StartupEnabled;
        }
        catch (Exception error)
        {
            ShowError(error.Message);
        }
    }

    private void OpenLibrary()
    {
        if (_network != null && _server.IsRunning && !_ending)
        {
            Open(_network.Library.AbsoluteUri);
        }
    }

    private static void Open(string target)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception error)
        {
            ShowError(error.Message);
        }
    }

    private static void ShowError(string message)
    {
        LauncherLog.Write(message);
        MessageBox.Show(message, "Showcellar", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Application.Idle -= OnFirstIdle;
            _maintenanceRegistration.Unregister(null);
            _maintenance.Dispose();
            _startup?.Dispose();
            _icon.Dispose();
            _art?.Dispose();
            _menu.Dispose();
            _dispatcher.Dispose();
            _server.Dispose();
        }

        base.Dispose(disposing);
    }
}
