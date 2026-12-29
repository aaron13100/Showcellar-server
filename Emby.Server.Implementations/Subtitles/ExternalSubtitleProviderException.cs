// SlopTank modification notice: added or changed by SlopTank on 2026-12-20, 2026-12-21, 2026-12-24, 2026-12-27.
using System;

namespace Emby.Server.Implementations.Subtitles;

/// <summary>A subtitle program failed; carries its exit status and the text it wrote to standard error.</summary>
public sealed class ExternalSubtitleProviderException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="ExternalSubtitleProviderException"/> class.</summary>
    /// <param name="provider">The provider name.</param>
    /// <param name="exitCode">The program's exit status, or -1 when it did not run to completion.</param>
    /// <param name="detail">What the program said (standard error) or what went wrong around it.</param>
    /// <param name="cause">The underlying exception, when there is one.</param>
    public ExternalSubtitleProviderException(string provider, int exitCode, string detail, Exception? cause = null)
        : base($"The {provider} subtitle program failed (exit {exitCode}): {detail}", cause)
    {
        Provider = provider;
        ExitCode = exitCode;
    }

    /// <summary>Gets the provider name.</summary>
    public string Provider { get; }

    /// <summary>Gets the program's exit status, or -1 when it did not run to completion.</summary>
    public int ExitCode { get; }
}
