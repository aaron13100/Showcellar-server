// SlopTank modification notice: added or changed by SlopTank on 2026-12-06, 2026-12-24, 2026-12-27.
namespace MediaBrowser.Controller.PlaybackPreparation;

/// <summary>Which kind of work a claimant is willing to take on.</summary>
/// <remarks>
/// A conversion can run for hours, and a verification of an already compatible file takes seconds.
/// Giving verification its own lane keeps a replaced, already compatible title from waiting
/// behind whatever conversion happens to be first in line.
/// </remarks>
public enum PlaybackPreparationLane
{
    /// <summary>Verify and, when the file needs it, convert. The default for an external worker.</summary>
    Any = 0,

    /// <summary>Only verify. A title whose verification shows it needs conversion is handed back for the <see cref="Any"/> lane.</summary>
    VerifyOnly = 1
}
