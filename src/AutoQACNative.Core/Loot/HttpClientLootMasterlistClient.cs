using System.Net;
using System.Reflection;
using AutoQACNative.Core.Abstractions;

namespace AutoQACNative.Core.Loot;

/// <summary>
/// Default HttpClient-backed implementation of <see cref="ILootMasterlistHttpClient"/> supporting
/// ETag / If-None-Match conditional GET requests against raw.githubusercontent.com.
/// </summary>
public sealed class HttpClientLootMasterlistClient : ILootMasterlistHttpClient, IDisposable
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

    public HttpClientLootMasterlistClient(HttpClient? httpClient = null)
    {
        if (httpClient is not null)
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }
        else
        {
            var handler = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(15),
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
            };

            _httpClient = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = DefaultTimeout
            };

            var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";
            _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"AutoQACNative/{version}");
            _ownsHttpClient = true;
        }
    }

    public async Task<LootHttpFetchResponse> FetchMasterlistAsync(
        Uri masterlistUri,
        string? ifNoneMatchETag,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(masterlistUri);

        using var request = new HttpRequestMessage(HttpMethod.Get, masterlistUri);
        if (!string.IsNullOrWhiteSpace(ifNoneMatchETag))
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatchETag.Trim());
        }

        try
        {
            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseContentRead,
                cancellationToken).ConfigureAwait(false);

            var statusCode = (int)response.StatusCode;
            var etag = response.Headers.ETag?.ToString();
            if (string.IsNullOrWhiteSpace(etag)
                && response.Headers.TryGetValues("ETag", out var etagValues))
            {
                etag = etagValues.FirstOrDefault();
            }

            var lastModified = response.Content.Headers.LastModified;

            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                return new LootHttpFetchResponse(
                    StatusCode: statusCode,
                    Content: null,
                    ETag: string.IsNullOrWhiteSpace(etag) ? ifNoneMatchETag : etag,
                    LastModifiedUtc: lastModified);
            }

            if (response.StatusCode == HttpStatusCode.OK)
            {
                var content = await response.Content.ReadAsStringAsync(cancellationToken)
                    .ConfigureAwait(false);
                return new LootHttpFetchResponse(
                    StatusCode: statusCode,
                    Content: content,
                    ETag: etag,
                    LastModifiedUtc: lastModified);
            }

            return new LootHttpFetchResponse(
                StatusCode: statusCode,
                ErrorMessage: $"HTTP {statusCode} ({response.ReasonPhrase}) fetching '{masterlistUri}'.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return new LootHttpFetchResponse(
                StatusCode: 0,
                ErrorMessage: $"Failed to fetch LOOT masterlist from '{masterlistUri}': {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
