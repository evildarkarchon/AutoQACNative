using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using AutoQACNative.Core.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AutoQACNative.Core.Updates;

/// <summary>
/// Notify-only GitHub Releases update-check service implementing <see cref="IAppUpdateChecker"/>.
/// Queries <c>/releases/latest</c> for stable builds and <c>/releases</c> for prerelease builds,
/// enforces a 24-hour launch throttle, fails silently on launch errors, and never downloads or executes binaries.
/// </summary>
public sealed class GitHubReleasesUpdateChecker : IAppUpdateChecker, IDisposable
{
    private const int MaxSummaryLength = 160;
    private const string GitHubAcceptHeader = "application/vnd.github+json";
    private const string GitHubApiVersionHeader = "2022-11-28";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly ISettingsService _settingsService;
    private readonly AppUpdateCheckerOptions _options;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly ILogger<GitHubReleasesUpdateChecker> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly SemanticVersion _currentVersion;
    private readonly string _userAgent;

    public GitHubReleasesUpdateChecker(
        ISettingsService settingsService,
        AppUpdateCheckerOptions? options = null,
        HttpClient? httpClient = null,
        ILogger<GitHubReleasesUpdateChecker>? logger = null,
        TimeProvider? timeProvider = null)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _options = ValidateOptions(options ?? AppUpdateCheckerOptions.Default);
        _logger = logger ?? NullLogger<GitHubReleasesUpdateChecker>.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _currentVersion = ResolveCurrentVersion(_options.CurrentVersionOverride);
        _userAgent = $"AutoQACNative/{_currentVersion.NormalizedString}";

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
                Timeout = _options.Timeout
            };
            _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", _userAgent);
            _ownsHttpClient = true;
        }
    }

    public string CurrentVersion => _currentVersion.NormalizedString;

    public bool IsPrereleaseBuild => _currentVersion.IsPrerelease;

    public Task<AppUpdateCheckResult> CheckOnLaunchAsync(CancellationToken cancellationToken = default)
        => CheckForUpdatesAsync(AppUpdateCheckMode.Launch, cancellationToken);

    public Task<AppUpdateCheckResult> CheckManuallyAsync(CancellationToken cancellationToken = default)
        => CheckForUpdatesAsync(AppUpdateCheckMode.Manual, cancellationToken);

    public async Task<AppUpdateCheckResult> CheckForUpdatesAsync(
        AppUpdateCheckMode mode,
        CancellationToken cancellationToken = default)
    {
        var currentSettings = _settingsService.Current;
        var nowUtc = _timeProvider.GetUtcNow();

        if (mode == AppUpdateCheckMode.Launch)
        {
            if (!currentSettings.CheckForAppUpdatesOnLaunch)
            {
                return new AppUpdateCheckResult(
                    Status: AppUpdateCheckStatus.SkippedDisabled,
                    Mode: mode,
                    CurrentVersion: CurrentVersion,
                    CurrentBuildIsPrerelease: IsPrereleaseBuild,
                    CheckedAtUtc: currentSettings.LastAppUpdateCheckUtc);
            }

            if (currentSettings.LastAppUpdateCheckUtc is { } lastCheckUtc)
            {
                var elapsed = nowUtc - lastCheckUtc;
                if (elapsed >= TimeSpan.Zero && elapsed < _options.LaunchThrottleInterval)
                {
                    return new AppUpdateCheckResult(
                        Status: AppUpdateCheckStatus.SkippedThrottled,
                        Mode: mode,
                        CurrentVersion: CurrentVersion,
                        CurrentBuildIsPrerelease: IsPrereleaseBuild,
                        CheckedAtUtc: lastCheckUtc);
                }
            }
        }

        var endpointUri = BuildEndpointUri();
        using var request = new HttpRequestMessage(HttpMethod.Get, endpointUri);
        request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        request.Headers.TryAddWithoutValidation("Accept", GitHubAcceptHeader);
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", GitHubApiVersionHeader);

        using var timeoutCts = new CancellationTokenSource(_options.Timeout, _timeProvider);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseContentRead,
                linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            return CreateFailureResult(
                mode,
                AppUpdateCheckStatus.Failed,
                nowUtc,
                manualMessage: "Update check timed out. Check your internet connection and try again.",
                diagnosticDetail: $"Timed out after {_options.Timeout.TotalSeconds:0.#}s requesting '{endpointUri}': {ex.Message}",
                exception: ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return CreateFailureResult(
                mode,
                AppUpdateCheckStatus.Failed,
                nowUtc,
                manualMessage: "Could not reach GitHub Releases. Check your internet connection and try again.",
                diagnosticDetail: $"Network error requesting '{endpointUri}': {ex.Message}",
                exception: ex);
        }

        using (response)
        {
            var statusCode = (int)response.StatusCode;
            string payload;
            try
            {
                payload = await response.Content.ReadAsStringAsync(linkedCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or IOException)
            {
                return CreateFailureResult(
                    mode,
                    AppUpdateCheckStatus.Failed,
                    nowUtc,
                    manualMessage: "Update check timed out while reading the GitHub Releases response.",
                    diagnosticDetail: $"Error reading response body from '{endpointUri}': {ex.Message}",
                    httpStatusCode: statusCode,
                    exception: ex);
            }

            if (IsRateLimited(response, payload, out var resetUtc))
            {
                var manualRateLimitMessage = resetUtc is { } reset
                    ? $"GitHub API rate limit reached. Try again after {reset.ToLocalTime():t}."
                    : "GitHub API rate limit reached. Please try again later.";

                return CreateFailureResult(
                    mode,
                    AppUpdateCheckStatus.RateLimited,
                    nowUtc,
                    manualMessage: manualRateLimitMessage,
                    diagnosticDetail: $"GitHub Releases API rate limited (HTTP {statusCode}) at '{endpointUri}'.",
                    httpStatusCode: statusCode,
                    rateLimitResetUtc: resetUtc);
            }

            if (response.StatusCode != HttpStatusCode.OK)
            {
                return CreateFailureResult(
                    mode,
                    AppUpdateCheckStatus.Failed,
                    nowUtc,
                    manualMessage: $"Could not check for updates (GitHub returned HTTP {statusCode}).",
                    diagnosticDetail: $"Unexpected HTTP {statusCode} ({response.ReasonPhrase}) from '{endpointUri}'.",
                    httpStatusCode: statusCode);
            }

            AppUpdateReleaseInfo? candidate;
            SemanticVersion candidateVersion;
            try
            {
                (candidate, candidateVersion) = IsPrereleaseBuild
                    ? ParsePrereleaseChannelCandidate(payload)
                    : ParseStableChannelCandidate(payload);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            {
                return CreateFailureResult(
                    mode,
                    AppUpdateCheckStatus.Failed,
                    nowUtc,
                    manualMessage: "Could not parse the GitHub Releases response.",
                    diagnosticDetail: $"Invalid JSON payload from '{endpointUri}': {ex.Message}",
                    httpStatusCode: statusCode,
                    exception: ex);
            }

            await TryPersistLastCheckTimestampAsync(nowUtc, cancellationToken).ConfigureAwait(false);

            if (candidate is not null && candidateVersion > _currentVersion)
            {
                var isDismissed = IsVersionDismissed(
                    _settingsService.Current.DismissedUpdateVersion,
                    candidateVersion,
                    candidate.Version);

                var statusMessage = mode == AppUpdateCheckMode.Manual
                    ? (isDismissed
                        ? $"Update v{candidate.Version} is available (dismissed)."
                        : $"Update v{candidate.Version} is available.")
                    : (!isDismissed ? $"Update v{candidate.Version} available." : null);

                return new AppUpdateCheckResult(
                    Status: AppUpdateCheckStatus.UpdateAvailable,
                    Mode: mode,
                    CurrentVersion: CurrentVersion,
                    CurrentBuildIsPrerelease: IsPrereleaseBuild,
                    AvailableUpdate: candidate,
                    IsDismissed: isDismissed,
                    StatusMessage: statusMessage,
                    CheckedAtUtc: nowUtc,
                    HttpStatusCode: statusCode);
            }

            return new AppUpdateCheckResult(
                Status: AppUpdateCheckStatus.UpToDate,
                Mode: mode,
                CurrentVersion: CurrentVersion,
                CurrentBuildIsPrerelease: IsPrereleaseBuild,
                StatusMessage: mode == AppUpdateCheckMode.Manual
                    ? $"You are up to date (v{CurrentVersion})."
                    : null,
                CheckedAtUtc: nowUtc,
                HttpStatusCode: statusCode);
        }
    }

    public async Task DismissVersionAsync(string version, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);

        var normalized = SemanticVersion.TryParse(version, out var parsed)
            ? parsed.NormalizedString
            : version.Trim().TrimStart('v', 'V');

        if (string.IsNullOrWhiteSpace(normalized))
        {
            throw new ArgumentException("Version must contain a non-empty version identifier.", nameof(version));
        }

        await _settingsService
            .UpdateAsync(s => s with { DismissedUpdateVersion = normalized }, cancellationToken)
            .ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    private Uri BuildEndpointUri()
    {
        var baseUri = _options.ApiBaseUri.AbsoluteUri.EndsWith('/')
            ? _options.ApiBaseUri
            : new Uri(_options.ApiBaseUri.AbsoluteUri + "/", UriKind.Absolute);

        var relativePath = IsPrereleaseBuild
            ? $"repos/{_options.RepositoryOwner}/{_options.RepositoryName}/releases"
            : $"repos/{_options.RepositoryOwner}/{_options.RepositoryName}/releases/latest";

        return new Uri(baseUri, relativePath);
    }

    private (AppUpdateReleaseInfo? Info, SemanticVersion Version) ParseStableChannelCandidate(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("Expected a JSON object from GitHub /releases/latest.");
        }

        var dto = document.RootElement.Deserialize<GitHubReleaseDto>(JsonOptions);
        if (dto is null || dto.Draft || dto.Prerelease)
        {
            return (null, default);
        }

        if (!TryBuildReleaseInfo(dto, allowPrereleaseSemVer: false, out var info, out var semVer))
        {
            return (null, default);
        }

        return (info, semVer);
    }

    private (AppUpdateReleaseInfo? Info, SemanticVersion Version) ParsePrereleaseChannelCandidate(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Expected a JSON array from GitHub /releases.");
        }

        var releases = document.RootElement.Deserialize<List<GitHubReleaseDto>>(JsonOptions);
        if (releases is null || releases.Count == 0)
        {
            return (null, default);
        }

        AppUpdateReleaseInfo? bestInfo = null;
        SemanticVersion bestVersion = default;

        foreach (var dto in releases)
        {
            if (dto is null || dto.Draft)
            {
                continue;
            }

            if (!TryBuildReleaseInfo(dto, allowPrereleaseSemVer: true, out var info, out var semVer))
            {
                continue;
            }

            if (bestInfo is null || CompareCandidates(semVer, info, bestVersion, bestInfo) > 0)
            {
                bestInfo = info;
                bestVersion = semVer;
            }
        }

        return (bestInfo, bestVersion);
    }

    private static int CompareCandidates(
        SemanticVersion leftVersion,
        AppUpdateReleaseInfo leftInfo,
        SemanticVersion rightVersion,
        AppUpdateReleaseInfo rightInfo)
    {
        var cmp = leftVersion.CompareTo(rightVersion);
        if (cmp != 0)
        {
            return cmp;
        }

        // Tie-breaker: prefer non-prerelease flag, then newer publication date.
        if (leftInfo.IsPrerelease != rightInfo.IsPrerelease)
        {
            return leftInfo.IsPrerelease ? -1 : 1;
        }

        return Nullable.Compare(leftInfo.PublishedAtUtc, rightInfo.PublishedAtUtc);
    }

    private bool TryBuildReleaseInfo(
        GitHubReleaseDto dto,
        bool allowPrereleaseSemVer,
        out AppUpdateReleaseInfo info,
        out SemanticVersion version)
    {
        info = null!;
        version = default;

        if (string.IsNullOrWhiteSpace(dto.TagName)
            || !SemanticVersion.TryParse(dto.TagName, out version))
        {
            return false;
        }

        if (!allowPrereleaseSemVer && version.IsPrerelease)
        {
            return false;
        }

        if (!TryResolveSafeReleaseUrl(dto.HtmlUrl, dto.TagName.Trim(), out var releaseUrl))
        {
            return false;
        }

        var trimmedTitle = string.IsNullOrWhiteSpace(dto.Name) ? null : dto.Name.Trim();
        var summary = BuildSummary(trimmedTitle);
        var isPrerelease = dto.Prerelease || version.IsPrerelease;

        info = new AppUpdateReleaseInfo(
            Version: version.NormalizedString,
            TagName: dto.TagName.Trim(),
            ReleaseUrl: releaseUrl,
            Title: trimmedTitle,
            Summary: summary,
            IsPrerelease: isPrerelease,
            PublishedAtUtc: dto.PublishedAt);
        return true;
    }

    private bool TryResolveSafeReleaseUrl(string? htmlUrl, string tagName, out Uri releaseUrl)
    {
        if (!string.IsNullOrWhiteSpace(htmlUrl))
        {
            if (Uri.TryCreate(htmlUrl.Trim(), UriKind.Absolute, out var parsed)
                && string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                releaseUrl = parsed;
                return true;
            }

            releaseUrl = null!;
            return false;
        }

        releaseUrl = new Uri(
            $"https://github.com/{_options.RepositoryOwner}/{_options.RepositoryName}/releases/tag/{Uri.EscapeDataString(tagName)}",
            UriKind.Absolute);
        return true;
    }

    private static string? BuildSummary(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var singleLine = title
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Trim();

        if (singleLine.Length <= MaxSummaryLength)
        {
            return singleLine;
        }

        return string.Concat(singleLine.AsSpan(0, MaxSummaryLength - 1).TrimEnd(), "…");
    }

    private bool IsRateLimited(HttpResponseMessage response, string payload, out DateTimeOffset? resetUtc)
    {
        resetUtc = TryParseRateLimitReset(response);

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return true;
        }

        if (response.StatusCode != HttpStatusCode.Forbidden)
        {
            return false;
        }

        if (response.Headers.TryGetValues("X-RateLimit-Remaining", out var remainingValues)
            && remainingValues.Any(v => string.Equals(v.Trim(), "0", StringComparison.Ordinal)))
        {
            return true;
        }

        if (response.Headers.RetryAfter is not null)
        {
            return true;
        }

        return payload.Contains("rate limit", StringComparison.OrdinalIgnoreCase);
    }

    private DateTimeOffset? TryParseRateLimitReset(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues("X-RateLimit-Reset", out var resetValues))
        {
            foreach (var raw in resetValues)
            {
                if (long.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var epochSeconds)
                    && epochSeconds > 0)
                {
                    return DateTimeOffset.FromUnixTimeSeconds(epochSeconds);
                }
            }
        }

        if (response.Headers.RetryAfter is { } retryAfter)
        {
            if (retryAfter.Date is { } date)
            {
                return date.ToUniversalTime();
            }

            if (retryAfter.Delta is { } delta && delta >= TimeSpan.Zero)
            {
                return _timeProvider.GetUtcNow() + delta;
            }
        }

        return null;
    }

    private static bool IsVersionDismissed(
        string? dismissedVersion,
        SemanticVersion candidateSemVer,
        string candidateNormalizedVersion)
    {
        if (string.IsNullOrWhiteSpace(dismissedVersion))
        {
            return false;
        }

        if (SemanticVersion.TryParse(dismissedVersion, out var dismissedSemVer))
        {
            return dismissedSemVer.CompareTo(candidateSemVer) == 0;
        }

        return string.Equals(
            dismissedVersion.Trim().TrimStart('v', 'V'),
            candidateNormalizedVersion.Trim().TrimStart('v', 'V'),
            StringComparison.OrdinalIgnoreCase);
    }

    private async Task TryPersistLastCheckTimestampAsync(
        DateTimeOffset checkedAtUtc,
        CancellationToken cancellationToken)
    {
        try
        {
            await _settingsService
                .UpdateAsync(s => s with { LastAppUpdateCheckUtc = checkedAtUtc }, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist LastAppUpdateCheckUtc after GitHub Releases update check.");
        }
    }

    private AppUpdateCheckResult CreateFailureResult(
        AppUpdateCheckMode mode,
        AppUpdateCheckStatus status,
        DateTimeOffset checkedAtUtc,
        string manualMessage,
        string diagnosticDetail,
        int? httpStatusCode = null,
        DateTimeOffset? rateLimitResetUtc = null,
        Exception? exception = null)
    {
        if (mode == AppUpdateCheckMode.Launch)
        {
            _logger.LogDebug(exception, "Silent launch update check did not complete: {Detail}", diagnosticDetail);
        }
        else
        {
            _logger.LogWarning(exception, "Manual update check failed: {Detail}", diagnosticDetail);
        }

        return new AppUpdateCheckResult(
            Status: status,
            Mode: mode,
            CurrentVersion: CurrentVersion,
            CurrentBuildIsPrerelease: IsPrereleaseBuild,
            StatusMessage: mode == AppUpdateCheckMode.Manual ? manualMessage : null,
            CheckedAtUtc: checkedAtUtc,
            HttpStatusCode: httpStatusCode,
            RateLimitResetUtc: rateLimitResetUtc,
            DiagnosticDetail: diagnosticDetail);
    }

    private static AppUpdateCheckerOptions ValidateOptions(AppUpdateCheckerOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.RepositoryOwner))
        {
            throw new ArgumentException("RepositoryOwner must not be empty.", nameof(options));
        }

        if (string.IsNullOrWhiteSpace(options.RepositoryName))
        {
            throw new ArgumentException("RepositoryName must not be empty.", nameof(options));
        }

        if (options.ApiBaseUri is null || !options.ApiBaseUri.IsAbsoluteUri)
        {
            throw new ArgumentException("ApiBaseUri must be an absolute URI.", nameof(options));
        }

        if (options.Timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Timeout must be positive.");
        }

        if (options.LaunchThrottleInterval < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "LaunchThrottleInterval must not be negative.");
        }

        return options;
    }

    private static SemanticVersion ResolveCurrentVersion(string? versionOverride)
    {
        if (!string.IsNullOrWhiteSpace(versionOverride))
        {
            return SemanticVersion.Parse(versionOverride);
        }

        var entryAssembly = Assembly.GetEntryAssembly();
        var assembly = entryAssembly is not null
            && (entryAssembly.GetName().Name?.StartsWith("AutoQACNative", StringComparison.OrdinalIgnoreCase) ?? false)
            ? entryAssembly
            : typeof(GitHubReleasesUpdateChecker).Assembly;

        var informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;

        if (SemanticVersion.TryParse(informational, out var parsedInfo))
        {
            return parsedInfo;
        }

        var assemblyVersion = assembly.GetName().Version;
        if (assemblyVersion is not null)
        {
            var threePart = $"{Math.Max(0, assemblyVersion.Major)}.{Math.Max(0, assemblyVersion.Minor)}.{Math.Max(0, assemblyVersion.Build)}";
            if (SemanticVersion.TryParse(threePart, out var parsedAssemblyVersion))
            {
                return parsedAssemblyVersion;
            }
        }

        return SemanticVersion.Parse("0.0.0");
    }

    private sealed class GitHubReleaseDto
    {
        [JsonPropertyName("tag_name")]
        public string? TagName { get; init; }

        [JsonPropertyName("name")]
        public string? Name { get; init; }

        [JsonPropertyName("html_url")]
        public string? HtmlUrl { get; init; }

        [JsonPropertyName("draft")]
        public bool Draft { get; init; }

        [JsonPropertyName("prerelease")]
        public bool Prerelease { get; init; }

        [JsonPropertyName("published_at")]
        public DateTimeOffset? PublishedAt { get; init; }
    }
}
