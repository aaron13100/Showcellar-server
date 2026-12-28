// SlopTank modification notice: added or changed by SlopTank on 2026-12-28.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.ServiceProcess;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Showcellar.Windows;

internal sealed class ServerRuntime : IDisposable
{
    private readonly ServiceController _service;
    private readonly HttpClient _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
    {
        Timeout = TimeSpan.FromSeconds(4),
    };
    private ChildProcess _server;

    public ServerRuntime(bool asService)
    {
        if (asService)
        {
            _service = InstallMaintenance.OpenOwnedService()
                ?? throw new InvalidOperationException("The Showcellar service is missing. Run the installer again.");
        }
    }

    public bool IsRunning
    {
        get
        {
            if (_service == null)
            {
                return _server?.IsRunning == true;
            }

            _service.Refresh();
            return _service.Status != ServiceControllerStatus.Stopped;
        }
    }

    public void Start()
    {
        if (IsRunning)
        {
            return;
        }

        if (_service != null)
        {
            _service.Start();
            return;
        }

        _server?.Dispose();
        _server = new ChildProcess(InstalledPaths.Server,
            "--datadir", InstalledPaths.Data,
            "--configdir", InstalledPaths.Config,
            "--cachedir", InstalledPaths.Cache,
            "--logdir", InstalledPaths.Logs,
            "--webdir", Path.Combine(InstalledPaths.Program, "jellyfin-web"),
            "--ffmpeg", Path.Combine(InstalledPaths.Program, "ffmpeg", "ffmpeg.exe"));
    }

    public async Task StopAsync()
    {
        if (_service != null)
        {
            await Task.Run(() => InstallMaintenance.StopService(_service));
        }
        else if (_server != null)
        {
            var child = _server;
            await child.StopAsync();
            child.Dispose();
            _server = null;
        }
    }

    public async Task WaitForReadinessAsync(ServerNetwork network, CancellationToken cancellation)
    {
        var timer = Stopwatch.StartNew();
        var lastFailure = "The server did not accept a connection.";
        while (timer.Elapsed < TimeSpan.FromMinutes(10))
        {
            cancellation.ThrowIfCancellationRequested();
            if (!IsRunning)
            {
                throw new InvalidOperationException("Showcellar exited before it was ready.");
            }

            try
            {
                using var users = await _http.GetAsync(new Uri(network.Address, "Users/Public"), cancellation);
                if (users.StatusCode == HttpStatusCode.ServiceUnavailable)
                {
                    // The running server is still migrating or initializing its library.
                    timer.Restart();
                }

                users.EnsureSuccessStatusCode();
                using var info = await _http.GetAsync(new Uri(network.Address, "System/Info/Public"), cancellation);
                info.EnsureSuccessStatusCode();
                var body = await info.Content.ReadAsStringAsync();
                var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(body);
                var expected = File.ReadAllText(InstalledPaths.DeviceId).Trim('\uFEFF', ' ', '\r', '\n', '\t');
                if (Guid.TryParseExact(expected, "N", out var expectedId)
                    && data.TryGetValue("Id", out var identity)
                    && Guid.TryParseExact(identity as string, "N", out var receivedId)
                    && receivedId == expectedId)
                {
                    return;
                }

                throw new InvalidOperationException($"The server at {network.Address} has a different identity from this installation.");
            }
            catch (Exception error) when (error is HttpRequestException || error is TaskCanceledException || error is IOException)
            {
                lastFailure = error.Message;
            }

            await Task.Delay(TimeSpan.FromSeconds(1), cancellation);
        }

        throw new System.TimeoutException($"Showcellar did not become ready at {network.Address}. {lastFailure}");
    }

    public string LastError()
    {
        try
        {
            var latest = new DirectoryInfo(InstalledPaths.Logs).EnumerateFiles("log*.log")
                .OrderByDescending(file => file.LastWriteTimeUtc).FirstOrDefault();
            if (latest != null)
            {
                using var stream = latest.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                stream.Seek(Math.Max(0, stream.Length - 24000), SeekOrigin.Begin);
                using var reader = new StreamReader(stream);
                var lines = reader.ReadToEnd().Split('\n');
                var error = lines.LastOrDefault(line => line.Contains("[FTL]") || line.Contains("[ERR]"));
                if (error != null)
                {
                    return error.Trim();
                }
            }
        }
        catch (IOException)
        {
            // A launcher error can still be displayed if the server log has not been written.
        }

        return _server?.Output.Split('\n').LastOrDefault()?.Trim();
    }

    public void Dispose()
    {
        _server?.Dispose();
        _service?.Dispose();
        _http.Dispose();
    }
}
