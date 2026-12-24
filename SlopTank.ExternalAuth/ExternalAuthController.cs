// SlopTank modification notice: added or changed by SlopTank on 2026-10-08, 2026-10-13, 2026-11-15, 2026-12-24.

using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace SlopTank.ExternalAuth;

/// <summary>
/// The provider-neutral external-login surface: discovery of active
/// providers, anonymous login-flow begin, and authenticated link-flow begin.
/// Callbacks stay in the provider plugin; this controller only starts flows
/// and never sees authorization codes or tokens.
/// </summary>
[ApiController]
[Route("Auth/External")]
public sealed class ExternalAuthController : ControllerBase
{
    private readonly IExternalLoginProviderRegistry _registry;
    private readonly IExternalAuthFlowService _flows;
    private readonly IExternalAuthSessionAuthority _sessionAuthority;
    private readonly ExternalAuthEndpointsOptions _options;
    private readonly ILogger<ExternalAuthController> _logger;
    private readonly IReadOnlyList<IExternalAccountLinkStatusProvider> _linkStatusProviders;

    /// <summary>Initializes the controller.</summary>
    /// <param name="registry">The provider registry.</param>
    /// <param name="flows">The per-flow correlation service.</param>
    /// <param name="sessionAuthority">The session capture authority.</param>
    /// <param name="options">Endpoint options.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="linkStatusProviders">Optional plugin-owned link readers.</param>
    public ExternalAuthController(
        IExternalLoginProviderRegistry registry,
        IExternalAuthFlowService flows,
        IExternalAuthSessionAuthority sessionAuthority,
        ExternalAuthEndpointsOptions options,
        ILogger<ExternalAuthController> logger,
        IEnumerable<IExternalAccountLinkStatusProvider>? linkStatusProviders = null)
    {
        _registry = registry;
        _flows = flows;
        _sessionAuthority = sessionAuthority;
        _options = options;
        _logger = logger;
        _linkStatusProviders = linkStatusProviders?.ToArray() ?? [];
    }

    /// <summary>
    /// Lists the active external-login providers for the login page. Only
    /// id, displayName and order ever cross this boundary; the envelope is
    /// additive-only from schemaVersion 1.
    /// </summary>
    /// <returns>The discovery document.</returns>
    [HttpGet("Providers")]
    public ActionResult<ExternalProviderDiscoveryDocument> GetProviders()
    {
        var providers = _registry.GetActiveProviders()
            .Select(static r => new ExternalProviderInfo(r.Descriptor.Id, r.Descriptor.DisplayName, r.Descriptor.Order))
            .ToList();
        // Discovery is a versioned browser contract. The host's default
        // formatter emits Pascal-case JSON; use the documented camel-case
        // names explicitly for this endpoint and all nested provider fields.
        return new JsonResult(
            new ExternalProviderDiscoveryDocument(1, providers),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    /// <summary>Reads actual account-link state for the authenticated
    /// requesting user. A URL outcome parameter never supplies this state.</summary>
    /// <returns>Versioned linked provider IDs, or an authentication refusal.</returns>
    [HttpGet("Links")]
    public async Task<IActionResult> GetLinks()
    {
        Response.Headers.CacheControl = "no-store";
        Guid userId;
        if (HttpContext.Items.TryGetValue(ExternalAuthCookieTransportMiddleware.CookieSessionItemKey, out var authenticatedCookie))
        {
            // The middleware already resolved and validated this native user
            // session. Reading its user ID does not classify it as local consent.
            if (authenticatedCookie is not ExternalAuthMintedSession session)
            {
                return Unauthorized();
            }

            userId = session.UserId;
        }
        else
        {
            var captured = await _sessionAuthority.CaptureAsync(HttpContext, HttpContext.RequestAborted).ConfigureAwait(false);
            if (!captured.IsCaptured || captured.Reference is null)
            {
                return Unauthorized();
            }

            userId = captured.Reference.UserId;
        }

        if (_linkStatusProviders.Count == 0)
        {
            return StatusCode(StatusCodes.Status501NotImplemented,
                new { schemaVersion = 1, errorCode = "LinkStateUnavailable" });
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var reader in _linkStatusProviders)
        {
            var linked = await reader.GetLinkedProviderIdsAsync(userId, HttpContext.RequestAborted).ConfigureAwait(false);
            ids.UnionWith(linked);
        }

        return new JsonResult(new ExternalAccountLinksDocument(1, ids.Order(StringComparer.Ordinal).ToArray()),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    /// <summary>
    /// Begins an anonymous login flow: binds the browser with a fresh
    /// per-flow correlation cookie, asks the provider for its challenge
    /// (awaiting the real preparation with cancellation), and redirects.
    /// </summary>
    /// <param name="providerId">The provider instance id.</param>
    /// <param name="appName">Optional client app name.</param>
    /// <param name="appVersion">Optional client app version.</param>
    /// <param name="deviceId">Optional client device id.</param>
    /// <param name="deviceName">Optional client device name.</param>
    /// <returns>A redirect to the provider, or to the sanitized error
    /// target.</returns>
    [HttpGet("Begin/{providerId}")]
    public async Task<IActionResult> Begin(
        [FromRoute] string providerId,
        [FromQuery] string? appName,
        [FromQuery] string? appVersion,
        [FromQuery] string? deviceId,
        [FromQuery] string? deviceName)
    {
        var registration = _registry.GetActive(providerId);
        if (registration is null)
        {
            return ErrorRedirect(ExternalAuthErrorCode.ProviderUnknown);
        }

        var client = new ExternalLoginClient(appName, appVersion, deviceId, deviceName);
        return await BeginFlowAndChallengeAsync(registration, ExternalLoginFlowMode.Login, sessionReference: null, client)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Begins an explicit link flow. The request must carry an authenticated
    /// LOCAL session over an explicit credential transport; a presented but
    /// rejected credential is refused and never falls back to an anonymous or
    /// cookie identity. The captured session reference is retained in the
    /// pending flow and re-resolved at completion.
    /// </summary>
    /// <param name="providerId">The provider instance id.</param>
    /// <param name="appName">Optional client app name.</param>
    /// <param name="appVersion">Optional client app version.</param>
    /// <param name="deviceId">Optional client device id.</param>
    /// <param name="deviceName">Optional client device name.</param>
    /// <returns>A redirect to the provider, or to the sanitized error
    /// target.</returns>
    [HttpPost("BeginLink/{providerId}")]
    public async Task<IActionResult> BeginLink(
        [FromRoute] string providerId,
        [FromQuery] string? appName,
        [FromQuery] string? appVersion,
        [FromQuery] string? deviceId,
        [FromQuery] string? deviceName)
    {
        var registration = _registry.GetActive(providerId);
        if (registration is null)
        {
            return ErrorRedirect(ExternalAuthErrorCode.ProviderUnknown);
        }

        // This marker exists only when middleware supplied the credential
        // from a cookie. Explicit credentials take precedence before it is set.
        if (HttpContext.Items.ContainsKey(ExternalAuthCookieTransportMiddleware.CookieSessionItemKey))
        {
            return ErrorRedirect(ExternalAuthErrorCode.LinkSessionInvalid);
        }

        var capture = await _sessionAuthority.CaptureAsync(HttpContext, HttpContext.RequestAborted).ConfigureAwait(false);
        if (!capture.IsCaptured)
        {
            // A refused explicit credential (or no credential at all) ends
            // here; there is no fallback transport to try.
            return ErrorRedirect(capture.RefusalCode == ExternalAuthErrorCode.None
                ? ExternalAuthErrorCode.LinkSessionInvalid
                : capture.RefusalCode);
        }

        var client = new ExternalLoginClient(appName, appVersion, deviceId, deviceName);
        return await BeginFlowAndChallengeAsync(
            registration,
            ExternalLoginFlowMode.Link,
            capture.Reference,
            client).ConfigureAwait(false);
    }

    private async Task<IActionResult> BeginFlowAndChallengeAsync(
        ExternalLoginProviderRegistration registration,
        ExternalLoginFlowMode mode,
        ExternalAuthSessionReference? sessionReference,
        ExternalLoginClient client)
    {
        var begin = _flows.BeginFlow(
            HttpContext,
            registration.Descriptor.Id,
            registration.Descriptor.Epoch,
            mode,
            sessionReference,
            client);
        if (!begin.IsStarted)
        {
            return ErrorRedirect(begin.RefusalCode);
        }

        ExternalLoginChallengeResult challenge;
        try
        {
            var context = new ExternalLoginContext(
                begin.Flow!.FlowReference,
                mode,
                begin.CorrelationSecret!,
                client,
                ReturnUrl: null);
            challenge = await registration.Provider.CreateChallengeAsync(context, HttpContext.RequestAborted)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
        {
            return StatusCode(499);
        }
#pragma warning disable CA1031 // a misbehaving provider must not crash the auth surface
        catch (Exception ex)
#pragma warning restore CA1031
        {
            // The sanitized redirect must not leak provider internals, but
            // the failure itself has to reach the log or a broken provider
            // becomes undiagnosable in production.
            _logger.LogError(
                ex,
                "External-login provider {ProviderId} threw while creating a challenge",
                registration.Descriptor.Id);
            return ErrorRedirect(ExternalAuthErrorCode.ChallengeFailed);
        }

        if (!challenge.IsSuccess || challenge.RedirectUrl is null)
        {
            return ErrorRedirect(challenge.ErrorCode == ExternalAuthErrorCode.None
                ? ExternalAuthErrorCode.ChallengeFailed
                : challenge.ErrorCode);
        }

        if (WantsJsonChallenge())
        {
            // An authenticated browser cannot top-level POST its explicit
            // header credential to an IdP. Return only the public challenge
            // URL, then let it navigate normally. Tokens stay in headers.
            return new JsonResult(
                new ExternalLoginChallengeDocument(1, challenge.RedirectUrl, null),
                new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }

        return Redirect(challenge.RedirectUrl);
    }

    private IActionResult ErrorRedirect(ExternalAuthErrorCode code)
    {
        if (WantsJsonChallenge())
        {
            return new JsonResult(
                new ExternalLoginChallengeDocument(1, null, code.ToString()),
                new JsonSerializerOptions(JsonSerializerDefaults.Web))
            {
                StatusCode = StatusCodes.Status400BadRequest,
            };
        }

        // The wire value is the stable enum member name; it is part of the
        // additive-only version 1 contract.
        var target = _options.ErrorRedirectBase;
        if (target == ExternalAuthEndpointsOptions.DefaultErrorRedirectBase)
        {
            target = Request.PathBase.Value + target;
        }

        return Redirect(target + code.ToString());
    }

    private bool WantsJsonChallenge() => HttpMethods.IsPost(Request.Method)
        && string.Equals(Request.Query["responseMode"].ToString(), "json", StringComparison.Ordinal);
}

/// <summary>The additive version 1 response to a link challenge with the
/// optional responseMode=json query parameter. Existing requests still redirect.
/// It contains no credential or claims.</summary>
/// <param name="SchemaVersion">Wire schema version.</param>
/// <param name="RedirectUrl">The public provider challenge URL on success.</param>
/// <param name="ErrorCode">The stable refusal code on failure.</param>
public sealed record ExternalLoginChallengeDocument(int SchemaVersion, string? RedirectUrl, string? ErrorCode);

/// <summary>Version 1 authenticated link-state document, containing no
/// identity claims or credentials.</summary>
/// <param name="SchemaVersion">Wire schema version.</param>
/// <param name="ProviderIds">The requesting user's actual linked providers.</param>
public sealed record ExternalAccountLinksDocument(int SchemaVersion, IReadOnlyList<string> ProviderIds);

/// <summary>Discovery document of active providers.</summary>
/// <param name="SchemaVersion">The envelope schema version.</param>
/// <param name="Providers">The active providers.</param>
public sealed record ExternalProviderDiscoveryDocument(
    int SchemaVersion,
    IReadOnlyList<ExternalProviderInfo> Providers);

/// <summary>One active provider entry. Additive-only from version 1.</summary>
/// <param name="Id">The stable provider instance id.</param>
/// <param name="DisplayName">The display name.</param>
/// <param name="Order">The discovery ordering.</param>
public sealed record ExternalProviderInfo(
    string Id,
    string DisplayName,
    int Order);
