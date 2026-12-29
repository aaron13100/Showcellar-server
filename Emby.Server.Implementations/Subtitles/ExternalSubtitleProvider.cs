// SlopTank modification notice: added or changed by SlopTank on 2026-12-20, 2026-12-21, 2026-12-24, 2026-12-27.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Emby.Server.Implementations.Subtitles;

/// <summary>
/// A subtitle provider that hands every search and download to a separate program shipped beside the server, so
/// subtitle sources need not be linked into the server. The server knows nothing about the source or its accounts.
/// The program is the single file in the <c>subtitle-provider</c> folder next to the server binaries; its file name
/// is the provider's name, and with no such file no provider is registered. It runs in the server's plugin
/// configuration folder, where it may keep its own settings. Protocol: <c>search</c> reads the request as JSON on
/// standard input and prints a JSON array of <see cref="RemoteSubtitleInfo"/>; <c>get &lt;id&gt;</c> prints a JSON
/// object with Language, Format, IsForced, IsHearingImpaired and Text. Exit status 3 means the program's account
/// cannot download now (missing, refused or used up); any other non-zero status is a failure whose standard error
/// is surfaced.
/// </summary>
public sealed class ExternalSubtitleProvider : ISubtitleProvider
{
    /// <summary>The exit status that means "the account cannot download now".</summary>
    internal const int AccountUnavailableExitCode = 3;

    private static readonly JsonSerializerOptions _requestOptions = new() { Converters = { new JsonStringEnumConverter() } };
    private static readonly JsonSerializerOptions _responseOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly string _program;
    private readonly string _workingDirectory;
    private readonly ILogger<ExternalSubtitleProvider> _logger;

    /// <summary>Initializes a new instance of the <see cref="ExternalSubtitleProvider"/> class.</summary>
    /// <param name="programPath">The program that searches and downloads.</param>
    /// <param name="workingDirectory">The folder the program runs in, created when missing.</param>
    /// <param name="logger">The logger.</param>
    public ExternalSubtitleProvider(string programPath, string workingDirectory, ILogger<ExternalSubtitleProvider> logger)
    {
        _program = programPath;
        _workingDirectory = workingDirectory;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => Path.GetFileNameWithoutExtension(_program);

    /// <inheritdoc />
    public IEnumerable<VideoContentType> SupportedMediaTypes => new[] { VideoContentType.Episode, VideoContentType.Movie };

    internal TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>Registers the provider when a subtitle program is shipped beside the server.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="paths">The server's folders.</param>
    /// <param name="logger">The logger for discovery problems.</param>
    public static void Register(IServiceCollection services, IApplicationPaths paths, ILogger logger)
    {
        var program = FindProgram(Path.Combine(AppContext.BaseDirectory, "subtitle-provider"), logger);
        if (program is not null)
        {
            services.AddSingleton<ISubtitleProvider>(provider => new ExternalSubtitleProvider(
                program,
                paths.PluginConfigurationsPath,
                provider.GetRequiredService<ILogger<ExternalSubtitleProvider>>()));
        }
    }

    internal static string? FindProgram(string folder, ILogger logger)
    {
        if (!Directory.Exists(folder))
        {
            return null;
        }

        var files = Directory.GetFiles(folder)
            .Where(file => !Path.GetFileName(file).StartsWith('.'))
            .ToArray();
        if (files.Length > 1)
        {
            logger.LogWarning("No subtitle program is used: {Folder} holds {Count} files and must hold exactly one", folder, files.Length);
        }

        return files.Length == 1 ? files[0] : null;
    }

    /// <inheritdoc />
    public async Task<IEnumerable<RemoteSubtitleInfo>> Search(SubtitleSearchRequest request, CancellationToken cancellationToken)
    {
        var requestJson = JsonSerializer.Serialize(request, _requestOptions);
        var output = await RunAsync(new[] { "search" }, requestJson, cancellationToken).ConfigureAwait(false);
        var results = Deserialize<RemoteSubtitleInfo[]>(output, "search") ?? Array.Empty<RemoteSubtitleInfo>();
        foreach (var result in results)
        {
            result.ProviderName = Name;
        }

        return results;
    }

    /// <inheritdoc />
    public async Task<SubtitleResponse> GetSubtitles(string id, CancellationToken cancellationToken)
    {
        var output = await RunAsync(new[] { "get", id }, null, cancellationToken).ConfigureAwait(false);
        var payload = Deserialize<DownloadedSubtitle>(output, "get")
            ?? throw new ExternalSubtitleProviderException(Name, 0, "The program returned no subtitle.");
        return new SubtitleResponse
        {
            Language = payload.Language,
            Format = payload.Format,
            IsForced = payload.IsForced,
            IsHearingImpaired = payload.IsHearingImpaired,
            Stream = new MemoryStream(Encoding.UTF8.GetBytes(payload.Text ?? string.Empty))
        };
    }

    private T? Deserialize<T>(string json, string operation)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, _responseOptions);
        }
        catch (JsonException exception)
        {
            throw new ExternalSubtitleProviderException(Name, 0, $"'{operation}' printed output that is not the documented JSON ({exception.Message}).", exception);
        }
    }

    private async Task<string> RunAsync(string[] arguments, string? standardInput, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(_program)
        {
            WorkingDirectory = _workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = start };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            Directory.CreateDirectory(_workingDirectory);
            process.Start();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new ExternalSubtitleProviderException(Name, -1, $"The program '{_program}' could not be started: {exception.Message}", exception);
        }

        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                var input = process.StandardInput;
                // Release the pipe even when writing fails before the writer closes it.
                using var inputPipe = input.BaseStream;
                await input.WriteAsync((standardInput ?? string.Empty).AsMemory(), timeout.Token).ConfigureAwait(false);
                input.Close();
            }
            catch (IOException exception)
            {
                // A provider can report its result before it finishes reading the request.
                _logger.LogDebug(exception, "Could not finish sending standard input to {Provider} for '{Operation}'", Name, arguments[0]);
            }

            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var text = await output.ConfigureAwait(false);
            var errorText = (await error.ConfigureAwait(false)).Trim();
            if (process.ExitCode == AccountUnavailableExitCode)
            {
                throw new AuthenticationException(errorText.Length > 0 ? errorText : "The subtitle program's account cannot download now.");
            }

            if (process.ExitCode != 0)
            {
                throw new ExternalSubtitleProviderException(Name, process.ExitCode, errorText);
            }

            return text;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            KillTree(process);
            throw new ExternalSubtitleProviderException(Name, -1, $"The program did not finish within {Timeout.TotalSeconds:0} seconds and was stopped.");
        }
        catch (OperationCanceledException)
        {
            KillTree(process);
            throw;
        }
    }

    private void KillTree(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _logger.LogWarning(exception, "Could not stop the {Provider} subtitle program after it timed out or was cancelled", Name);
        }
    }

    private sealed class DownloadedSubtitle
    {
        public string? Language { get; set; }

        public string? Format { get; set; }

        public bool IsForced { get; set; }

        public bool IsHearingImpaired { get; set; }

        public string? Text { get; set; }
    }
}
