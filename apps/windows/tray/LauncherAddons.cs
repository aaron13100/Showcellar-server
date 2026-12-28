// SlopTank modification notice: added or changed by SlopTank on 2026-12-28.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Showcellar.Windows;

internal sealed class LauncherAddons
{
    private readonly string _setup = Path.Combine(InstalledPaths.Program, "setup", "setup.exe");
    private readonly string _menu = Path.Combine(InstalledPaths.Program, "menu", "menu.exe");
    private readonly Dictionary<MenuEntry, Process> _menuActions = new Dictionary<MenuEntry, Process>();
    private ChildProcess _before;
    private ChildProcess _after;
    private Process _menuStartup;

    public bool HasSetup => File.Exists(_setup);

    public IEnumerable<MenuEntry> LoadMenu()
    {
        if (!File.Exists(_menu))
        {
            return Array.Empty<MenuEntry>();
        }

        try
        {
            _menuStartup = StartMenu();
        }
        catch (Exception error)
        {
            LauncherLog.Write($"Could not run {_menu}: {error.Message}");
        }

        var items = new List<MenuEntry>();
        var manifest = Path.ChangeExtension(_menu, ".json");
        try
        {
            var parser = new JavaScriptSerializer();
            var root = parser.Deserialize<Dictionary<string, object>>(File.ReadAllText(manifest));
            if (root.TryGetValue("SlopTankMenuItems", out var value) && value is System.Collections.IEnumerable entries)
            {
                foreach (var entry in entries)
                {
                    if (entry is Dictionary<string, object> fields
                        && fields.TryGetValue("title", out var titleValue) && titleValue is string title && !string.IsNullOrWhiteSpace(title)
                        && fields.TryGetValue("action", out var actionValue) && actionValue is string action && !string.IsNullOrWhiteSpace(action))
                    {
                        var needsServer = fields.TryGetValue("needsServer", out var needed) && needed is true;
                        items.Add(new MenuEntry(title, action, needsServer));
                    }
                    else
                    {
                        LauncherLog.Write($"Skipped a menu item without a title and action in {manifest}.");
                    }
                }
            }
        }
        catch (Exception error)
        {
            LauncherLog.Write($"Could not read {manifest}: {error.Message}");
        }

        return items;
    }

    public void RunMenu(MenuEntry item, Uri library)
    {
        try
        {
            if (_menuActions.TryGetValue(item, out var previous))
            {
                EndMenu(previous);
                _menuActions.Remove(item);
            }

            _menuActions[item] = item.NeedsServer
                ? StartMenu(item.Action, library.AbsoluteUri)
                : StartMenu(item.Action);
        }
        catch (Exception error)
        {
            throw new InvalidOperationException($"Could not run {_menu}: {error.Message}", error);
        }
    }

    public async Task<bool> BeforeAsync()
    {
        if (!HasSetup)
        {
            return true;
        }

        var process = StartSetup("before");
        _before = process;
        try
        {
            var code = await process.Exit;
            var output = process.Output;
            LauncherLog.Write($"Setup before exited with {code}. {output}");
            return code switch
            {
                0 => true,
                3 => false,
                _ => throw new InvalidOperationException($"{_setup} exited with code {code}.\n\n{output}"),
            };
        }
        finally
        {
            _before = null;
            process.Dispose();
        }
    }

    public async Task AfterAsync()
    {
        if (!HasSetup)
        {
            return;
        }

        try
        {
            if (_after != null)
            {
                await _after.StopAsync();
            }

            var process = StartSetup("after");
            _after = process;
            try
            {
                var code = await process.Exit;
                LauncherLog.Write($"Setup after exited with {code}. {process.Output}");
            }
            finally
            {
                if (_after == process)
                {
                    _after = null;
                }

                process.Dispose();
            }
        }
        catch (Exception error)
        {
            LauncherLog.Write($"Could not run {_setup} after startup: {error.Message}");
        }
    }

    public async Task StopSetupAsync()
    {
        var before = _before;
        var after = _after;
        if (before != null)
        {
            await before.StopAsync();
        }

        if (after != null)
        {
            await after.StopAsync();
        }
    }

    public void StopMenu()
    {
        EndMenu(_menuStartup);
        foreach (var process in _menuActions.Values)
        {
            EndMenu(process);
        }

        _menuActions.Clear();
    }

    private ChildProcess StartSetup(string stage) => new ChildProcess(_setup, stage,
        "--data", InstalledPaths.Data, "--config", InstalledPaths.Config, "--cache", InstalledPaths.Cache);

    private Process StartMenu(params string[] args) => Process.Start(new ProcessStartInfo(_menu, WindowsCommand.Arguments(args))
    {
        WorkingDirectory = Path.GetDirectoryName(_menu),
        UseShellExecute = false,
        CreateNoWindow = true,
    });

    private static void EndMenu(Process process)
    {
        if (process == null)
        {
            return;
        }

        using (process)
        {
            if (!process.HasExited && (!process.CloseMainWindow() || !process.WaitForExit(3000)))
            {
                // A menu process is a replaceable UI helper and never owns the server.
                process.Kill();
                if (!process.WaitForExit(5000))
                {
                    throw new TimeoutException("The Showcellar menu helper did not exit.");
                }
            }
        }
    }

    public sealed class MenuEntry
    {
        public MenuEntry(string title, string action, bool needsServer)
        {
            Title = title;
            Action = action;
            NeedsServer = needsServer;
        }

        public string Title { get; }
        public string Action { get; }
        public bool NeedsServer { get; }
    }
}
