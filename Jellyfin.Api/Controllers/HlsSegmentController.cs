// SlopTank modification notice: added or changed by SlopTank on 2026-11-22, 2026-12-24, 2026-12-27.
using System;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Threading.Tasks;
using Jellyfin.Api.Attributes;
using Jellyfin.Api.Extensions;
using Jellyfin.Api.Helpers;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Api.Controllers;

/// <summary>
/// The hls segment controller.
/// </summary>
[Route("")]
[ApiExplorerSettings(IgnoreApi = true)]
public class HlsSegmentController : BaseJellyfinApiController
{
    private readonly IFileSystem _fileSystem;
    private readonly ILibraryManager _libraryManager;
    private readonly IMediaSourceManager _mediaSourceManager;
    private readonly IServerConfigurationManager _serverConfigurationManager;
    private readonly ITranscodeManager _transcodeManager;
    private readonly IUserManager _userManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="HlsSegmentController"/> class.
    /// </summary>
    /// <param name="fileSystem">Instance of the <see cref="IFileSystem"/> interface.</param>
    /// <param name="libraryManager">Instance of the <see cref="ILibraryManager"/> interface.</param>
    /// <param name="mediaSourceManager">Instance of the <see cref="IMediaSourceManager"/> interface.</param>
    /// <param name="serverConfigurationManager">Instance of the <see cref="IServerConfigurationManager"/> interface.</param>
    /// <param name="transcodeManager">Instance of the <see cref="ITranscodeManager"/> interface.</param>
    /// <param name="userManager">Instance of the <see cref="IUserManager"/> interface.</param>
    public HlsSegmentController(
        IFileSystem fileSystem,
        ILibraryManager libraryManager,
        IMediaSourceManager mediaSourceManager,
        IServerConfigurationManager serverConfigurationManager,
        ITranscodeManager transcodeManager,
        IUserManager userManager)
    {
        _fileSystem = fileSystem;
        _libraryManager = libraryManager;
        _mediaSourceManager = mediaSourceManager;
        _serverConfigurationManager = serverConfigurationManager;
        _transcodeManager = transcodeManager;
        _userManager = userManager;
    }

    /// <summary>
    /// Gets the specified audio segment for an audio item.
    /// </summary>
    /// <param name="itemId">The item id.</param>
    /// <param name="segmentId">The segment id.</param>
    /// <response code="200">Hls audio segment returned.</response>
    /// <returns>A <see cref="FileStreamResult"/> containing the audio stream.</returns>
    [Authorize]
    [HttpGet("Audio/{itemId}/hls/{segmentId}/stream.mp3", Name = "GetHlsAudioSegmentLegacyMp3")]
    [HttpGet("Audio/{itemId}/hls/{segmentId}/stream.aac", Name = "GetHlsAudioSegmentLegacyAac")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesAudioFile]
    [SuppressMessage("Microsoft.Performance", "CA1801:ReviewUnusedParameters", MessageId = "itemId", Justification = "Required for ServiceStack")]
    public async Task<ActionResult> GetHlsAudioSegmentLegacy([FromRoute, Required] string itemId, [FromRoute, Required] string segmentId)
    {
        // TODO: Deprecate with new iOS app
        var file = ValidateTranscodePath(string.Concat(segmentId, Path.GetExtension(Request.Path.Value.AsSpan())));
        if (file is null)
        {
            return BadRequest("Invalid segment.");
        }

        return await GetAuthorizedFileResult(itemId, file, file).ConfigureAwait(false);
    }

    /// <summary>
    /// Gets a hls video playlist.
    /// </summary>
    /// <param name="itemId">The video id.</param>
    /// <param name="playlistId">The playlist id.</param>
    /// <response code="200">Hls video playlist returned.</response>
    /// <returns>A <see cref="FileStreamResult"/> containing the playlist.</returns>
    [HttpGet("Videos/{itemId}/hls/{playlistId}/stream.m3u8")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesPlaylistFile]
    [SuppressMessage("Microsoft.Performance", "CA1801:ReviewUnusedParameters", MessageId = "itemId", Justification = "Required for ServiceStack")]
    public async Task<ActionResult> GetHlsPlaylistLegacy([FromRoute, Required] string itemId, [FromRoute, Required] string playlistId)
    {
        var file = ValidateTranscodePath(string.Concat(playlistId, Path.GetExtension(Request.Path.Value.AsSpan())));
        if (file is null
            || !Path.GetExtension(file.AsSpan()).Equals(".m3u8", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest("Invalid segment.");
        }

        var job = await GetAuthorizedJob(itemId, file).ConfigureAwait(false);
        if (job is null)
        {
            return NotFound("Hls playlist not found.");
        }

        RegisterTranscodeRequest(file);
        var playlist = HlsHelpers.GetPlaylistText(file, Request.QueryString);
        return Content(playlist, MimeTypes.GetMimeType(file));
    }

    /// <summary>
    /// Stops an active encoding.
    /// </summary>
    /// <param name="deviceId">The device id of the client requesting. Used to stop encoding processes when needed.</param>
    /// <param name="playSessionId">The play session id.</param>
    /// <response code="204">Encoding stopped successfully.</response>
    /// <returns>A <see cref="NoContentResult"/> indicating success.</returns>
    [HttpDelete("Videos/ActiveEncodings")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult StopEncodingProcess(
        [FromQuery, Required] string deviceId,
        [FromQuery, Required] string playSessionId)
    {
        _transcodeManager.KillTranscodingJobs(deviceId, playSessionId, _ => true);
        return NoContent();
    }

    /// <summary>
    /// Gets a hls video segment.
    /// </summary>
    /// <param name="itemId">The item id.</param>
    /// <param name="playlistId">The playlist id.</param>
    /// <param name="segmentId">The segment id.</param>
    /// <param name="segmentContainer">The segment container.</param>
    /// <response code="200">Hls video segment returned.</response>
    /// <response code="404">Hls segment not found.</response>
    /// <returns>A <see cref="FileStreamResult"/> containing the video segment.</returns>
    [Authorize]
    [HttpGet("Videos/{itemId}/hls/{playlistId}/{segmentId}.{segmentContainer}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesVideoFile]
    [SuppressMessage("Microsoft.Performance", "CA1801:ReviewUnusedParameters", MessageId = "itemId", Justification = "Required for ServiceStack")]
    public async Task<ActionResult> GetHlsVideoSegmentLegacy(
        [FromRoute, Required] string itemId,
        [FromRoute, Required] string playlistId,
        [FromRoute, Required] string segmentId,
        [FromRoute, Required] string segmentContainer)
    {
        var file = ValidateTranscodePath(string.Concat(segmentId, Path.GetExtension(Request.Path.Value.AsSpan())));
        if (file is null)
        {
            return BadRequest("Invalid segment.");
        }

        var playlistPath = ValidateTranscodePath(string.Concat(playlistId, ".m3u8"));
        if (playlistPath is null || !IsPlaylistMember(playlistPath, file, segmentContainer))
        {
            return NotFound("Hls segment not found.");
        }

        return await GetAuthorizedFileResult(itemId, file, playlistPath).ConfigureAwait(false);
    }

    private string? ValidateTranscodePath(string filename)
    {
        var transcodePath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_serverConfigurationManager.GetTranscodePath()));
        var file = Path.GetFullPath(filename, transcodePath);
        // Require a separator after the transcode path so a sibling like "<transcodePath>-evil" can't pass.
        if (!file.StartsWith(transcodePath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return file;
    }

    private ActionResult GetFileResult(string path, string playlistPath)
    {
        RegisterTranscodeRequest(playlistPath);
        return FileStreamResponseHelpers.GetStaticFileResult(path, MimeTypes.GetMimeType(path));
    }

    private void RegisterTranscodeRequest(string playlistPath)
    {
        var transcodingJob = _transcodeManager.OnTranscodeBeginRequest(playlistPath, TranscodingJobType.Hls);

        Response.OnCompleted(() =>
        {
            if (transcodingJob is not null)
            {
                _transcodeManager.OnTranscodeEndRequest(transcodingJob);
            }

            return Task.CompletedTask;
        });
    }

    private async Task<ActionResult> GetAuthorizedFileResult(string itemId, string path, string jobPath)
    {
        return await GetAuthorizedJob(itemId, jobPath).ConfigureAwait(false) is null
            ? NotFound("Hls segment not found.")
            : GetFileResult(path, jobPath);
    }

    private async Task<TranscodingJob?> GetAuthorizedJob(string itemId, string jobPath)
    {
        var job = _transcodeManager.GetTranscodingJob(jobPath, TranscodingJobType.Hls);
        if (job?.MediaSource is null)
        {
            return null;
        }

        var user = _userManager.GetUserOrDefault(User.GetUserId());
        if (!Guid.TryParse(itemId, out var itemGuid))
        {
            return null;
        }

        var item = _libraryManager.GetItemById<BaseItem>(itemGuid, user);
        if (item is null || !job.AuthorizationItemId.Equals(itemGuid) || string.IsNullOrEmpty(job.AuthorizationMediaSourceId))
        {
            return null;
        }

        var permittedSource = await _mediaSourceManager.GetMediaSource(
            item,
            job.AuthorizationMediaSourceId,
            null,
            enablePathSubstitution: false,
            user,
            HttpContext.RequestAborted).ConfigureAwait(false);

        return permittedSource is not null ? job : null;
    }

    private static bool IsPlaylistMember(string playlistPath, string segmentPath, string segmentContainer)
    {
        if (!string.Equals(Path.GetExtension(segmentPath), "." + segmentContainer.TrimStart('.'), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.Equals(Path.GetDirectoryName(playlistPath), Path.GetDirectoryName(segmentPath), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var playlistPrefix = Path.GetFileNameWithoutExtension(playlistPath);
        var segmentName = Path.GetFileNameWithoutExtension(segmentPath);
        if (!segmentName.StartsWith(playlistPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var suffix = segmentName.AsSpan(playlistPrefix.Length);
        if (suffix.SequenceEqual("-1"))
        {
            return true;
        }

        if (suffix.IsEmpty)
        {
            return false;
        }

        foreach (var character in suffix)
        {
            if (character is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }
}
