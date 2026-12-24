// SlopTank modification notice: added or changed by SlopTank on 2026-09-07, 2026-09-09, 2026-10-14, 2026-10-31, 2026-11-15, 2026-12-24.
using System;
using System.Collections.Generic;

namespace MediaBrowser.Model.System;

/// <summary>
/// A named health snapshot for independently observable subsystems.
/// </summary>
public sealed class DeepHealthReport
{
    /// <summary>
    /// Gets or sets the version of this response schema.
    /// </summary>
    public int SchemaVersion { get; set; } = 1;

    /// <summary>
    /// Gets or sets the observation time in UTC.
    /// </summary>
    public DateTime CheckedAtUtc { get; set; }

    /// <summary>
    /// Gets or sets the aggregate state derived from <see cref="Checks"/>.
    /// </summary>
    public string State { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the individual check results.
    /// </summary>
    public IReadOnlyList<DeepHealthCheck> Checks { get; set; } = Array.Empty<DeepHealthCheck>();
}
