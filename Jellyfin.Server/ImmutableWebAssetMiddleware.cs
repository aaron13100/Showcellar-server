// SlopTank modification notice: added or changed by SlopTank on 2026-12-26.
using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.FileProviders;
using Microsoft.Net.Http.Headers;

namespace Jellyfin.Server
{
    /// <summary>
    /// Answers hosted web-client assets whose URL changes with their bytes from memory, after their first request.
    /// </summary>
    /// <remarks>
    /// Looking a file up on a busy drive can take seconds even when its contents are cached by the operating
    /// system, and a cold page load asks for about a hundred of them. Only URLs that
    /// <see cref="WebClientCachePolicy"/> calls immutable are kept, so a copy can never shadow a deploy and
    /// nothing has to watch the web root.
    /// </remarks>
    public sealed class ImmutableWebAssetMiddleware : IDisposable
    {
        // Larger files are the downloads a release carries, not parts of a page.
        private const int MaximumAssetBytes = 5_000_000;
        private const long MaximumCachedBytes = 128L * 1024 * 1024;

        private readonly RequestDelegate _next;
        private readonly IFileProvider _files;
        private readonly IContentTypeProvider _contentTypes;

        // Keyed by path alone, so made-up query hashes replace one entry instead of adding entries.
        private readonly MemoryCache _assets = new(new MemoryCacheOptions { SizeLimit = MaximumCachedBytes });

        /// <summary>
        /// Initializes a new instance of the <see cref="ImmutableWebAssetMiddleware"/> class.
        /// </summary>
        /// <param name="next">The next delegate in the request pipeline.</param>
        /// <param name="files">The deployed web client files.</param>
        /// <param name="contentTypes">The content types the web client is served with.</param>
        public ImmutableWebAssetMiddleware(RequestDelegate next, IFileProvider files, IContentTypeProvider contentTypes)
        {
            _next = next;
            _files = files;
            _contentTypes = contentTypes;
        }

        /// <summary>Serves an immutable asset under /web, or passes the request on.</summary>
        /// <param name="context">The request being answered.</param>
        /// <returns>A <see cref="Task"/> that completes once the request has been handled.</returns>
        public async Task Invoke(HttpContext context)
        {
            var request = context.Request;
            if ((!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method))
                || !request.Path.StartsWithSegments("/web", out var remainder)
                || remainder.Value is not { Length: > 1 } path)
            {
                await _next(context).ConfigureAwait(false);
                return;
            }

            var query = request.QueryString.Value ?? string.Empty;
            if (WebClientCachePolicy.Resolve(Path.GetFileName(path), query) != WebClientCachePolicy.Immutable)
            {
                await _next(context).ConfigureAwait(false);
                return;
            }

            if (!_assets.TryGetValue(path, out Asset? asset) || asset is null || asset.Query != query)
            {
                asset = await ReadAsync(path, query, context).ConfigureAwait(false);
                if (asset is null)
                {
                    await _next(context).ConfigureAwait(false);
                    return;
                }

                // No expiry: the first visitor after a quiet day must not pay the lookups again. The size limit drops
                // the least recently used entries, which is where a replaced release's files end up.
                _assets.Set(path, asset, new MemoryCacheEntryOptions { Size = asset.Content.Length });
            }

            context.Response.Headers[HeaderNames.CacheControl] = WebClientCachePolicy.Immutable;
            await Results.File(asset.Content, asset.ContentType, lastModified: asset.LastModified, enableRangeProcessing: true)
                .ExecuteAsync(context)
                .ConfigureAwait(false);
        }

        /// <inheritdoc />
        public void Dispose() => _assets.Dispose();

        private async Task<Asset?> ReadAsync(string path, string query, HttpContext context)
        {
            var file = _files.GetFileInfo(path);
            if (!file.Exists || file.Length > MaximumAssetBytes || !_contentTypes.TryGetContentType(path, out var contentType))
            {
                return null;
            }

            var content = new byte[file.Length];
            var stream = file.CreateReadStream();
            await using (stream.ConfigureAwait(false))
            {
                await stream.ReadExactlyAsync(content, context.RequestAborted).ConfigureAwait(false);
            }

            return new Asset(query, content, contentType, file.LastModified);
        }

        private sealed record Asset(string Query, byte[] Content, string ContentType, DateTimeOffset LastModified);
    }
}
