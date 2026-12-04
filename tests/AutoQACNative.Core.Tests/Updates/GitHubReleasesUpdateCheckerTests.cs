using System.Net;
using System.Text;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Settings;
using AutoQACNative.Core.Updates;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Updates;

public sealed class GitHubReleasesUpdateCheckerTests
{
    private static readonly DateTimeOffset BaselineUtc = new(2026, 12, 3, 18, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task StableBuild_QueriesReleasesLatestWithUserAgent_AndReportsNewerRelease()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new InMemorySettingsService(AppSettings.Default);
        var time = new ControllableTimeProvider(BaselineUtc);
        var handler = new StubHttpMessageHandler(_ => JsonResponse(
            """
            {
              "tag_name": "v1.2.0",
              "name": "AutoQACNative v1.2.0",
              "html_url": "https://github.com/evildarkarchon/AutoQACNative/releases/tag/v1.2.0",
              "draft": false,
              "prerelease": false,
              "published_at": "2026-12-03T12:00:00Z"
            }
            """));

        using var httpClient = new HttpClient(handler);
        using var checker = CreateChecker(settings, "1.1.0", httpClient, time);

        var result = await checker.CheckManuallyAsync(ct);

        checker.CurrentVersion.ShouldBe("1.1.0");
        checker.IsPrereleaseBuild.ShouldBeFalse();

        handler.Requests.Count.ShouldBe(1);
        handler.Requests[0].Method.ShouldBe(HttpMethod.Get);
        handler.Requests[0].RequestUri.ShouldBe(new Uri("https://api.github.com/repos/evildarkarchon/AutoQACNative/releases/latest"));
        handler.Requests[0].UserAgent.ShouldBe("AutoQACNative/1.1.0");

        result.Status.ShouldBe(AppUpdateCheckStatus.UpdateAvailable);
        result.Mode.ShouldBe(AppUpdateCheckMode.Manual);
        result.CurrentVersion.ShouldBe("1.1.0");
        result.CurrentBuildIsPrerelease.ShouldBeFalse();
        result.ShouldNotify.ShouldBeTrue();
        result.IsDismissed.ShouldBeFalse();
        result.AvailableUpdate.ShouldNotBeNull();
        result.AvailableUpdate.Version.ShouldBe("1.2.0");
        result.AvailableUpdate.TagName.ShouldBe("v1.2.0");
        result.AvailableUpdate.ReleaseUrl.ShouldBe(new Uri("https://github.com/evildarkarchon/AutoQACNative/releases/tag/v1.2.0"));
        result.AvailableUpdate.Title.ShouldBe("AutoQACNative v1.2.0");
        result.AvailableUpdate.IsPrerelease.ShouldBeFalse();
        result.StatusMessage.ShouldNotBeNullOrWhiteSpace();
        result.StatusMessage.ShouldContain("1.2.0");
        settings.Current.LastAppUpdateCheckUtc.ShouldBe(BaselineUtc);
    }

    [Theory]
    [InlineData("v1.1.0")]
    [InlineData("v1.0.9")]
    public async Task StableBuild_SameOrOlderRelease_ReturnsUpToDate(string releaseTag)
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new InMemorySettingsService(AppSettings.Default);
        var time = new ControllableTimeProvider(BaselineUtc);
        var handler = new StubHttpMessageHandler(_ => JsonResponse(
            $$"""
            {
              "tag_name": "{{releaseTag}}",
              "name": "AutoQACNative {{releaseTag}}",
              "html_url": "https://github.com/evildarkarchon/AutoQACNative/releases/tag/{{releaseTag}}",
              "draft": false,
              "prerelease": false
            }
            """));

        using var httpClient = new HttpClient(handler);
        using var checker = CreateChecker(settings, "1.1.0", httpClient, time);

        var result = await checker.CheckManuallyAsync(ct);

        result.Status.ShouldBe(AppUpdateCheckStatus.UpToDate);
        result.ShouldNotify.ShouldBeFalse();
        result.AvailableUpdate.ShouldBeNull();
        result.StatusMessage.ShouldNotBeNullOrWhiteSpace();
        result.StatusMessage.ShouldContain("1.1.0");
        settings.Current.LastAppUpdateCheckUtc.ShouldBe(BaselineUtc);
    }

    [Theory]
    [InlineData(true, false, "v2.0.0")]
    [InlineData(false, true, "v2.0.0-rc.1")]
    [InlineData(false, false, "v2.0.0-beta.1")]
    public async Task StableBuild_IgnoresDraftAndPrereleasePayloadsFromLatestEndpoint(
        bool isDraft,
        bool isPrereleaseFlag,
        string tagName)
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new InMemorySettingsService(AppSettings.Default);
        var time = new ControllableTimeProvider(BaselineUtc);
        var handler = new StubHttpMessageHandler(_ => JsonResponse(
            $$"""
            {
              "tag_name": "{{tagName}}",
              "name": "Ignored Release",
              "html_url": "https://github.com/evildarkarchon/AutoQACNative/releases/tag/{{tagName}}",
              "draft": {{(isDraft ? "true" : "false")}},
              "prerelease": {{(isPrereleaseFlag ? "true" : "false")}}
            }
            """));

        using var httpClient = new HttpClient(handler);
        using var checker = CreateChecker(settings, "1.1.0", httpClient, time);

        var result = await checker.CheckManuallyAsync(ct);

        result.Status.ShouldBe(AppUpdateCheckStatus.UpToDate);
        result.AvailableUpdate.ShouldBeNull();
    }

    [Fact]
    public async Task PrereleaseBuild_QueriesReleasesArray_AndSelectsHighestNewerPrereleaseOrStable()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new InMemorySettingsService(AppSettings.Default);
        var time = new ControllableTimeProvider(BaselineUtc);
        var handler = new StubHttpMessageHandler(_ => JsonResponse(
            """
            [
              {
                "tag_name": "v2.0.0",
                "name": "Draft Release",
                "html_url": "https://github.com/evildarkarchon/AutoQACNative/releases/tag/v2.0.0",
                "draft": true,
                "prerelease": false
              },
              {
                "tag_name": "nightly-build",
                "name": "Non-SemVer Tag",
                "html_url": "https://github.com/evildarkarchon/AutoQACNative/releases/tag/nightly-build",
                "draft": false,
                "prerelease": true
              },
              {
                "tag_name": "v1.2.0-beta.2",
                "name": "Beta 2",
                "html_url": "https://github.com/evildarkarchon/AutoQACNative/releases/tag/v1.2.0-beta.2",
                "draft": false,
                "prerelease": true
              },
              {
                "tag_name": "v1.2.0-beta.10",
                "name": "Beta 10",
                "html_url": "https://github.com/evildarkarchon/AutoQACNative/releases/tag/v1.2.0-beta.10",
                "draft": false,
                "prerelease": true
              },
              {
                "tag_name": "v1.1.0",
                "name": "Older Stable",
                "html_url": "https://github.com/evildarkarchon/AutoQACNative/releases/tag/v1.1.0",
                "draft": false,
                "prerelease": false
              }
            ]
            """));

        using var httpClient = new HttpClient(handler);
        using var checker = CreateChecker(settings, "1.2.0-beta.1", httpClient, time);

        var result = await checker.CheckManuallyAsync(ct);

        checker.CurrentVersion.ShouldBe("1.2.0-beta.1");
        checker.IsPrereleaseBuild.ShouldBeTrue();

        handler.Requests.Count.ShouldBe(1);
        handler.Requests[0].RequestUri.ShouldBe(new Uri("https://api.github.com/repos/evildarkarchon/AutoQACNative/releases"));
        handler.Requests[0].UserAgent.ShouldBe("AutoQACNative/1.2.0-beta.1");

        result.Status.ShouldBe(AppUpdateCheckStatus.UpdateAvailable);
        result.CurrentBuildIsPrerelease.ShouldBeTrue();
        result.AvailableUpdate.ShouldNotBeNull();
        result.AvailableUpdate.Version.ShouldBe("1.2.0-beta.10");
        result.AvailableUpdate.IsPrerelease.ShouldBeTrue();
    }

    [Fact]
    public async Task PrereleaseBuild_DetectsNextStableReleaseAsNewerThanPrerelease()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new InMemorySettingsService(AppSettings.Default);
        var time = new ControllableTimeProvider(BaselineUtc);
        var handler = new StubHttpMessageHandler(_ => JsonResponse(
            """
            [
              {
                "tag_name": "v1.2.0-rc.2",
                "name": "RC 2",
                "html_url": "https://github.com/evildarkarchon/AutoQACNative/releases/tag/v1.2.0-rc.2",
                "draft": false,
                "prerelease": true
              },
              {
                "tag_name": "v1.2.0",
                "name": "AutoQACNative 1.2.0 Stable",
                "html_url": "https://github.com/evildarkarchon/AutoQACNative/releases/tag/v1.2.0",
                "draft": false,
                "prerelease": false
              }
            ]
            """));

        using var httpClient = new HttpClient(handler);
        using var checker = CreateChecker(settings, "1.2.0-rc.1", httpClient, time);

        var result = await checker.CheckManuallyAsync(ct);

        result.Status.ShouldBe(AppUpdateCheckStatus.UpdateAvailable);
        result.AvailableUpdate.ShouldNotBeNull();
        result.AvailableUpdate.Version.ShouldBe("1.2.0");
        result.AvailableUpdate.IsPrerelease.ShouldBeFalse();
    }

    [Fact]
    public async Task PrereleaseBuild_EmptyOrUnsafeUrlReleases_ReturnsUpToDate()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new InMemorySettingsService(AppSettings.Default);
        var time = new ControllableTimeProvider(BaselineUtc);
        var handler = new StubHttpMessageHandler(_ => JsonResponse(
            """
            [
              {
                "tag_name": "v9.0.0",
                "name": "Unsafe File URI",
                "html_url": "file:///C:/Windows/System32/calc.exe",
                "draft": false,
                "prerelease": false
              },
              {
                "tag_name": "v8.0.0",
                "name": "Unsafe HTTP URI",
                "html_url": "http://example.com/release",
                "draft": false,
                "prerelease": false
              }
            ]
            """));

        using var httpClient = new HttpClient(handler);
        using var checker = CreateChecker(settings, "1.0.0-beta.1", httpClient, time);

        var result = await checker.CheckManuallyAsync(ct);

        result.Status.ShouldBe(AppUpdateCheckStatus.UpToDate);
        result.AvailableUpdate.ShouldBeNull();
    }

    [Fact]
    public async Task LaunchCheck_RespectsCheckForAppUpdatesOnLaunchDisabled_WhileManualCheckBypassesIt()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new InMemorySettingsService(AppSettings.Default with { CheckForAppUpdatesOnLaunch = false });
        var time = new ControllableTimeProvider(BaselineUtc);
        var handler = new StubHttpMessageHandler(_ => JsonResponse(
            """
            {
              "tag_name": "v1.5.0",
              "name": "v1.5.0",
              "html_url": "https://github.com/evildarkarchon/AutoQACNative/releases/tag/v1.5.0",
              "draft": false,
              "prerelease": false
            }
            """));

        using var httpClient = new HttpClient(handler);
        using var checker = CreateChecker(settings, "1.0.0", httpClient, time);

        var launchResult = await checker.CheckOnLaunchAsync(ct);
        launchResult.Status.ShouldBe(AppUpdateCheckStatus.SkippedDisabled);
        launchResult.ShouldNotify.ShouldBeFalse();
        launchResult.StatusMessage.ShouldBeNull();
        handler.Requests.Count.ShouldBe(0);
        settings.Current.LastAppUpdateCheckUtc.ShouldBeNull();

        var manualResult = await checker.CheckManuallyAsync(ct);
        manualResult.Status.ShouldBe(AppUpdateCheckStatus.UpdateAvailable);
        manualResult.ShouldNotify.ShouldBeTrue();
        handler.Requests.Count.ShouldBe(1);
        settings.Current.LastAppUpdateCheckUtc.ShouldBe(BaselineUtc);
    }

    [Fact]
    public async Task LaunchCheck_Enforces24HourThrottle_AndManualCheckBypassesThrottle()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new InMemorySettingsService(AppSettings.Default);
        var time = new ControllableTimeProvider(BaselineUtc);
        var handler = new StubHttpMessageHandler(_ => JsonResponse(
            """
            {
              "tag_name": "v1.0.0",
              "name": "v1.0.0",
              "html_url": "https://github.com/evildarkarchon/AutoQACNative/releases/tag/v1.0.0",
              "draft": false,
              "prerelease": false
            }
            """));

        using var httpClient = new HttpClient(handler);
        using var checker = CreateChecker(settings, "1.0.0", httpClient, time);

        // First launch check runs and persists LastAppUpdateCheckUtc.
        var first = await checker.CheckOnLaunchAsync(ct);
        first.Status.ShouldBe(AppUpdateCheckStatus.UpToDate);
        handler.Requests.Count.ShouldBe(1);
        settings.Current.LastAppUpdateCheckUtc.ShouldBe(BaselineUtc);

        // 23h 59m 59s later -> throttled, zero HTTP calls.
        time.Advance(TimeSpan.FromHours(24) - TimeSpan.FromSeconds(1));
        var throttled = await checker.CheckOnLaunchAsync(ct);
        throttled.Status.ShouldBe(AppUpdateCheckStatus.SkippedThrottled);
        throttled.CheckedAtUtc.ShouldBe(BaselineUtc);
        handler.Requests.Count.ShouldBe(1);

        // Manual check bypasses throttle and updates LastAppUpdateCheckUtc.
        var manualCheckTime = time.GetUtcNow();
        var manual = await checker.CheckManuallyAsync(ct);
        manual.Status.ShouldBe(AppUpdateCheckStatus.UpToDate);
        handler.Requests.Count.ShouldBe(2);
        settings.Current.LastAppUpdateCheckUtc.ShouldBe(manualCheckTime);

        // 23h later -> still throttled relative to the manual check.
        time.Advance(TimeSpan.FromHours(23));
        var stillThrottled = await checker.CheckOnLaunchAsync(ct);
        stillThrottled.Status.ShouldBe(AppUpdateCheckStatus.SkippedThrottled);
        handler.Requests.Count.ShouldBe(2);

        // Exactly 24h after manual check -> allowed again.
        time.Advance(TimeSpan.FromHours(1));
        var afterWindow = await checker.CheckOnLaunchAsync(ct);
        afterWindow.Status.ShouldBe(AppUpdateCheckStatus.UpToDate);
        handler.Requests.Count.ShouldBe(3);
        settings.Current.LastAppUpdateCheckUtc.ShouldBe(time.GetUtcNow());
    }

    [Fact]
    public async Task LaunchCheck_BackwardsClockSkew_DoesNotFreezeThrottleForever()
    {
        var ct = TestContext.Current.CancellationToken;
        var futureLastCheck = BaselineUtc + TimeSpan.FromDays(30);
        var settings = new InMemorySettingsService(AppSettings.Default with { LastAppUpdateCheckUtc = futureLastCheck });
        var time = new ControllableTimeProvider(BaselineUtc);
        var handler = new StubHttpMessageHandler(_ => JsonResponse(
            """
            {
              "tag_name": "v1.0.0",
              "html_url": "https://github.com/evildarkarchon/AutoQACNative/releases/tag/v1.0.0",
              "draft": false,
              "prerelease": false
            }
            """));

        using var httpClient = new HttpClient(handler);
        using var checker = CreateChecker(settings, "1.0.0", httpClient, time);

        var result = await checker.CheckOnLaunchAsync(ct);

        result.Status.ShouldBe(AppUpdateCheckStatus.UpToDate);
        handler.Requests.Count.ShouldBe(1);
        settings.Current.LastAppUpdateCheckUtc.ShouldBe(BaselineUtc);
    }

    [Fact]
    public async Task NetworkFailure_IsSilentOnLaunch_AndReturnsInlineStatusOnManualCheck()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new InMemorySettingsService(AppSettings.Default);
        var time = new ControllableTimeProvider(BaselineUtc);
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("DNS lookup failed")));

        using var httpClient = new HttpClient(handler);
        using var checker = CreateChecker(settings, "1.0.0", httpClient, time);

        var launchResult = await checker.CheckOnLaunchAsync(ct);
        launchResult.Status.ShouldBe(AppUpdateCheckStatus.Failed);
        launchResult.IsSilentFailure.ShouldBeTrue();
        launchResult.StatusMessage.ShouldBeNull();
        launchResult.ShouldNotify.ShouldBeFalse();
        launchResult.DiagnosticDetail.ShouldNotBeNullOrWhiteSpace();
        settings.Current.LastAppUpdateCheckUtc.ShouldBeNull();

        var manualResult = await checker.CheckManuallyAsync(ct);
        manualResult.Status.ShouldBe(AppUpdateCheckStatus.Failed);
        manualResult.IsSilentFailure.ShouldBeFalse();
        manualResult.StatusMessage.ShouldNotBeNullOrWhiteSpace();
        manualResult.StatusMessage.ShouldContain("GitHub Releases");
        settings.Current.LastAppUpdateCheckUtc.ShouldBeNull();
    }

    [Fact]
    public async Task RateLimit403WithHeaders_IsSilentOnLaunch_AndReportsRateLimitStatusOnManualCheck()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new InMemorySettingsService(AppSettings.Default);
        var time = new ControllableTimeProvider(BaselineUtc);
        var resetAt = BaselineUtc.AddMinutes(45);
        var handler = new StubHttpMessageHandler(_ =>
        {
            var response = JsonResponse("""{"message":"API rate limit exceeded"}""", HttpStatusCode.Forbidden);
            response.Headers.TryAddWithoutValidation("X-RateLimit-Remaining", "0");
            response.Headers.TryAddWithoutValidation("X-RateLimit-Reset", resetAt.ToUnixTimeSeconds().ToString());
            return response;
        });

        using var httpClient = new HttpClient(handler);
        using var checker = CreateChecker(settings, "1.0.0", httpClient, time);

        var launchResult = await checker.CheckOnLaunchAsync(ct);
        launchResult.Status.ShouldBe(AppUpdateCheckStatus.RateLimited);
        launchResult.IsSilentFailure.ShouldBeTrue();
        launchResult.StatusMessage.ShouldBeNull();
        launchResult.HttpStatusCode.ShouldBe(403);
        launchResult.RateLimitResetUtc.ShouldBe(resetAt);

        var manualResult = await checker.CheckManuallyAsync(ct);
        manualResult.Status.ShouldBe(AppUpdateCheckStatus.RateLimited);
        manualResult.IsSilentFailure.ShouldBeFalse();
        manualResult.HttpStatusCode.ShouldBe(403);
        manualResult.RateLimitResetUtc.ShouldBe(resetAt);
        manualResult.StatusMessage.ShouldNotBeNullOrWhiteSpace();
        manualResult.StatusMessage.ShouldContain("rate limit", Case.Insensitive);
    }

    [Fact]
    public async Task RateLimit429WithRetryAfter_ReturnsRateLimitedWithResetTimestamp()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new InMemorySettingsService(AppSettings.Default);
        var time = new ControllableTimeProvider(BaselineUtc);
        var handler = new StubHttpMessageHandler(_ =>
        {
            var response = JsonResponse("""{"message":"Too Many Requests"}""", HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(120));
            return response;
        });

        using var httpClient = new HttpClient(handler);
        using var checker = CreateChecker(settings, "1.0.0", httpClient, time);

        var result = await checker.CheckManuallyAsync(ct);

        result.Status.ShouldBe(AppUpdateCheckStatus.RateLimited);
        result.HttpStatusCode.ShouldBe(429);
        result.RateLimitResetUtc.ShouldBe(BaselineUtc.AddSeconds(120));
        result.StatusMessage.ShouldNotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, 500)]
    [InlineData(HttpStatusCode.NotFound, 404)]
    [InlineData(HttpStatusCode.Forbidden, 403)]
    public async Task NonRateLimitHttpErrors_ReturnFailedWithStatusCode(HttpStatusCode statusCode, int expectedCode)
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new InMemorySettingsService(AppSettings.Default);
        var time = new ControllableTimeProvider(BaselineUtc);
        var handler = new StubHttpMessageHandler(_ => JsonResponse("""{"message":"Error"}""", statusCode));

        using var httpClient = new HttpClient(handler);
        using var checker = CreateChecker(settings, "1.0.0", httpClient, time);

        var result = await checker.CheckManuallyAsync(ct);

        result.Status.ShouldBe(AppUpdateCheckStatus.Failed);
        result.HttpStatusCode.ShouldBe(expectedCode);
        result.StatusMessage.ShouldNotBeNullOrWhiteSpace();
        result.StatusMessage.ShouldContain(expectedCode.ToString());
    }

    [Fact]
    public async Task CorruptJsonPayload_IsSilentOnLaunch_AndReturnsInlineErrorOnManualCheck()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new InMemorySettingsService(AppSettings.Default);
        var time = new ControllableTimeProvider(BaselineUtc);
        var handler = new StubHttpMessageHandler(_ => JsonResponse("{ not valid json"));

        using var httpClient = new HttpClient(handler);
        using var checker = CreateChecker(settings, "1.0.0", httpClient, time);

        var launchResult = await checker.CheckOnLaunchAsync(ct);
        launchResult.Status.ShouldBe(AppUpdateCheckStatus.Failed);
        launchResult.IsSilentFailure.ShouldBeTrue();
        launchResult.StatusMessage.ShouldBeNull();

        var manualResult = await checker.CheckManuallyAsync(ct);
        manualResult.Status.ShouldBe(AppUpdateCheckStatus.Failed);
        manualResult.IsSilentFailure.ShouldBeFalse();
        manualResult.StatusMessage.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Timeout_EnforcesConfiguredFiveSecondWindow_SilentOnLaunch_InlineOnManual()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new InMemorySettingsService(AppSettings.Default);
        var time = new ControllableTimeProvider(BaselineUtc);
        var requestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new StubHttpMessageHandler(async (_, token) =>
        {
            requestStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return JsonResponse("{}");
        });

        using var httpClient = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var checker = CreateChecker(settings, "1.0.0", httpClient, time);

        var manualTask = checker.CheckManuallyAsync(ct);
        await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        // Advancing 4s should not time out yet.
        time.Advance(TimeSpan.FromSeconds(4));
        manualTask.IsCompleted.ShouldBeFalse();

        // Advancing the final 1s (5s total) triggers the timeout.
        time.Advance(TimeSpan.FromSeconds(1));
        var manualResult = await manualTask.WaitAsync(TimeSpan.FromSeconds(5), ct);

        manualResult.Status.ShouldBe(AppUpdateCheckStatus.Failed);
        manualResult.IsSilentFailure.ShouldBeFalse();
        manualResult.StatusMessage.ShouldNotBeNullOrWhiteSpace();
        manualResult.StatusMessage.ShouldContain("timed out", Case.Insensitive);

        // Verify silent behavior in launch mode on timeout as well.
        var launchStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var launchHandler = new StubHttpMessageHandler(async (_, token) =>
        {
            launchStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return JsonResponse("{}");
        });

        using var launchHttpClient = new HttpClient(launchHandler) { Timeout = Timeout.InfiniteTimeSpan };
        using var launchChecker = CreateChecker(settings, "1.0.0", launchHttpClient, time);

        var launchTask = launchChecker.CheckOnLaunchAsync(ct);
        await launchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        time.Advance(AppUpdateCheckerOptions.DefaultTimeout);
        var launchResult = await launchTask.WaitAsync(TimeSpan.FromSeconds(5), ct);

        launchResult.Status.ShouldBe(AppUpdateCheckStatus.Failed);
        launchResult.IsSilentFailure.ShouldBeTrue();
        launchResult.StatusMessage.ShouldBeNull();
    }

    [Fact]
    public async Task CallerCancellation_ThrowsOperationCanceledException_InBothModes()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new InMemorySettingsService(AppSettings.Default);
        var time = new ControllableTimeProvider(BaselineUtc);
        var handler = new StubHttpMessageHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return JsonResponse("{}");
        });

        using var httpClient = new HttpClient(handler);
        using var checker = CreateChecker(settings, "1.0.0", httpClient, time);

        using var launchCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        launchCts.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => checker.CheckOnLaunchAsync(launchCts.Token));

        using var manualCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        manualCts.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => checker.CheckManuallyAsync(manualCts.Token));
    }

    [Fact]
    public async Task Dismissal_PersistsNormalizedVersion_SuppressesFooterOnLaunch_StillSurfacesOnManual_AndResetsOnNewerRelease()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new InMemorySettingsService(AppSettings.Default);
        var time = new ControllableTimeProvider(BaselineUtc);
        var currentLatestTag = "v1.2.0";

        var handler = new StubHttpMessageHandler(_ => JsonResponse(
            $$"""
            {
              "tag_name": "{{currentLatestTag}}",
              "name": "AutoQACNative {{currentLatestTag}}",
              "html_url": "https://github.com/evildarkarchon/AutoQACNative/releases/tag/{{currentLatestTag}}",
              "draft": false,
              "prerelease": false
            }
            """));

        using var httpClient = new HttpClient(handler);
        using var checker = CreateChecker(settings, "1.1.0", httpClient, time);

        // Initial launch check surfaces update.
        var initial = await checker.CheckOnLaunchAsync(ct);
        initial.Status.ShouldBe(AppUpdateCheckStatus.UpdateAvailable);
        initial.IsDismissed.ShouldBeFalse();
        initial.ShouldNotify.ShouldBeTrue();

        // Dismiss with 'v' prefix and build metadata -> stored normalized.
        await checker.DismissVersionAsync("v1.2.0+sha.deadbeef", ct);
        settings.Current.DismissedUpdateVersion.ShouldBe("1.2.0");

        // Advance past 24h throttle: launch check still knows update exists, marks IsDismissed=true and ShouldNotify=false.
        time.Advance(TimeSpan.FromHours(25));
        var afterDismissLaunch = await checker.CheckOnLaunchAsync(ct);
        afterDismissLaunch.Status.ShouldBe(AppUpdateCheckStatus.UpdateAvailable);
        afterDismissLaunch.IsDismissed.ShouldBeTrue();
        afterDismissLaunch.ShouldNotify.ShouldBeFalse();
        afterDismissLaunch.StatusMessage.ShouldBeNull();

        // Manual check still surfaces the release URL & notes that it was dismissed.
        var afterDismissManual = await checker.CheckManuallyAsync(ct);
        afterDismissManual.Status.ShouldBe(AppUpdateCheckStatus.UpdateAvailable);
        afterDismissManual.IsDismissed.ShouldBeTrue();
        afterDismissManual.ShouldNotify.ShouldBeFalse();
        afterDismissManual.AvailableUpdate.ShouldNotBeNull();
        afterDismissManual.AvailableUpdate.ReleaseUrl.ShouldBe(new Uri("https://github.com/evildarkarchon/AutoQACNative/releases/tag/v1.2.0"));
        afterDismissManual.StatusMessage.ShouldNotBeNullOrWhiteSpace();
        afterDismissManual.StatusMessage.ShouldContain("1.2.0");
        afterDismissManual.StatusMessage.ShouldContain("dismissed", Case.Insensitive);

        // Newer release v1.3.0 ships -> no longer dismissed, ShouldNotify becomes true again!
        currentLatestTag = "v1.3.0";
        time.Advance(TimeSpan.FromHours(25));
        var newerLaunch = await checker.CheckOnLaunchAsync(ct);
        newerLaunch.Status.ShouldBe(AppUpdateCheckStatus.UpdateAvailable);
        newerLaunch.IsDismissed.ShouldBeFalse();
        newerLaunch.ShouldNotify.ShouldBeTrue();
        newerLaunch.AvailableUpdate.ShouldNotBeNull();
        newerLaunch.AvailableUpdate.Version.ShouldBe("1.3.0");
    }

    [Fact]
    public async Task EndToEndPersistence_WithJsonSettingsService_PersistsThrottleAndDismissalAcrossReloads()
    {
        var ct = TestContext.Current.CancellationToken;
        var sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"UpdateChecker_{Guid.NewGuid():N}");
        Directory.CreateDirectory(sandboxRoot);

        try
        {
            var appPaths = AutoQACNative.Core.Runtime.AppPathsResolver.Resolve(new AutoQACNative.Core.Runtime.AppPathResolutionOptions
            {
                AppBaseDirectory = Path.Combine(sandboxRoot, "app"),
                CliConfigDir = Path.Combine(sandboxRoot, "config"),
                LocalAppDataDirectory = Path.Combine(sandboxRoot, "local"),
                TempDirectory = Path.Combine(sandboxRoot, "temp")
            });

            var time = new ControllableTimeProvider(BaselineUtc);
            var handler = new StubHttpMessageHandler(_ => JsonResponse(
                """
                {
                  "tag_name": "v2.1.0",
                  "name": "AutoQACNative v2.1.0",
                  "html_url": "https://github.com/evildarkarchon/AutoQACNative/releases/tag/v2.1.0",
                  "draft": false,
                  "prerelease": false
                }
                """));

            using var httpClient = new HttpClient(handler);

            using (var settings1 = new JsonSettingsService(appPaths, timeProvider: time))
            using (var checker1 = CreateChecker(settings1, "2.0.0", httpClient, time))
            {
                await settings1.LoadAsync(ct);
                var result = await checker1.CheckOnLaunchAsync(ct);
                result.ShouldNotify.ShouldBeTrue();
                await checker1.DismissVersionAsync(result.AvailableUpdate!.Version, ct);
            }

            // Simulate next app launch with fresh JsonSettingsService reading settings.json from disk.
            using (var settings2 = new JsonSettingsService(appPaths, timeProvider: time))
            using (var checker2 = CreateChecker(settings2, "2.0.0", httpClient, time))
            {
                await settings2.LoadAsync(ct);
                settings2.Current.LastAppUpdateCheckUtc.ShouldBe(BaselineUtc);
                settings2.Current.DismissedUpdateVersion.ShouldBe("2.1.0");

                // Within 24h -> throttled.
                time.Advance(TimeSpan.FromHours(12));
                var throttled = await checker2.CheckOnLaunchAsync(ct);
                throttled.Status.ShouldBe(AppUpdateCheckStatus.SkippedThrottled);
                handler.Requests.Count.ShouldBe(1);

                // Past 24h -> runs again, remains dismissed for v2.1.0.
                time.Advance(TimeSpan.FromHours(13));
                var rechecked = await checker2.CheckOnLaunchAsync(ct);
                rechecked.Status.ShouldBe(AppUpdateCheckStatus.UpdateAvailable);
                rechecked.IsDismissed.ShouldBeTrue();
                rechecked.ShouldNotify.ShouldBeFalse();
                handler.Requests.Count.ShouldBe(2);
            }
        }
        finally
        {
            if (Directory.Exists(sandboxRoot))
            {
                Directory.Delete(sandboxRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task MissingHtmlUrl_FallsBackToCanonicalGitHubReleaseTagUrl()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new InMemorySettingsService(AppSettings.Default);
        var time = new ControllableTimeProvider(BaselineUtc);
        var handler = new StubHttpMessageHandler(_ => JsonResponse(
            """
            {
              "tag_name": "v1.4.0",
              "name": "v1.4.0",
              "draft": false,
              "prerelease": false
            }
            """));

        using var httpClient = new HttpClient(handler);
        using var checker = CreateChecker(settings, "1.0.0", httpClient, time);

        var result = await checker.CheckManuallyAsync(ct);

        result.Status.ShouldBe(AppUpdateCheckStatus.UpdateAvailable);
        result.AvailableUpdate.ShouldNotBeNull();
        result.AvailableUpdate.ReleaseUrl.ShouldBe(
            new Uri("https://github.com/evildarkarchon/AutoQACNative/releases/tag/v1.4.0"));
    }

    [Fact]
    public async Task SettingsTimestampPersistenceFailure_DoesNotLoseAvailableUpdateResult()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new FailingUpdateSettingsService(AppSettings.Default);
        var time = new ControllableTimeProvider(BaselineUtc);
        var handler = new StubHttpMessageHandler(_ => JsonResponse(
            """
            {
              "tag_name": "v1.4.0",
              "name": "AutoQACNative v1.4.0",
              "html_url": "https://github.com/evildarkarchon/AutoQACNative/releases/tag/v1.4.0",
              "draft": false,
              "prerelease": false
            }
            """));

        using var httpClient = new HttpClient(handler);
        using var checker = CreateChecker(settings, "1.0.0", httpClient, time);

        var result = await checker.CheckOnLaunchAsync(ct);

        result.Status.ShouldBe(AppUpdateCheckStatus.UpdateAvailable);
        result.ShouldNotify.ShouldBeTrue();
        result.AvailableUpdate!.Version.ShouldBe("1.4.0");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("v")]
    [InlineData("V   ")]
    public async Task DismissVersionAsync_InvalidVersionInput_ThrowsArgumentException(string invalidVersion)
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new InMemorySettingsService(AppSettings.Default);
        var time = new ControllableTimeProvider(BaselineUtc);
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ => JsonResponse("{}")));
        using var checker = CreateChecker(settings, "1.0.0", httpClient, time);

        await Should.ThrowAsync<ArgumentException>(() => checker.DismissVersionAsync(invalidVersion, ct));
        settings.Current.DismissedUpdateVersion.ShouldBeNull();
    }

    [Fact]
    public void DefaultConstructorOptions_ResolvesValidAssemblySemVer_AndDisposesOwnedHttpClientCleanly()
    {
        var settings = new InMemorySettingsService(AppSettings.Default);

        using var checker = new GitHubReleasesUpdateChecker(settings);

        SemanticVersion.TryParse(checker.CurrentVersion, out _).ShouldBeTrue();
    }

    private sealed class FailingUpdateSettingsService(AppSettings initial) : ISettingsService
    {
        public AppSettings Current { get; } = initial.Normalize();
        public SettingsLoadWarning? LastLoadWarning => null;
        public event EventHandler<AppSettings>? SettingsChanged
        {
            add { }
            remove { }
        }

        public Task<SettingsLoadResult> LoadAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new SettingsLoadResult(Current));

        public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
            => throw new IOException("Disk full");

        public Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> updater, CancellationToken cancellationToken = default)
            => throw new IOException("Disk full");
    }

    private static GitHubReleasesUpdateChecker CreateChecker(
        ISettingsService settings,
        string currentVersion,
        HttpClient httpClient,
        TimeProvider timeProvider,
        TimeSpan? timeout = null,
        TimeSpan? throttleInterval = null)
    {
        var options = new AppUpdateCheckerOptions
        {
            CurrentVersionOverride = currentVersion,
            Timeout = timeout ?? AppUpdateCheckerOptions.DefaultTimeout,
            LaunchThrottleInterval = throttleInterval ?? AppUpdateCheckerOptions.DefaultLaunchThrottleInterval
        };

        return new GitHubReleasesUpdateChecker(
            settings,
            options: options,
            httpClient: httpClient,
            logger: null,
            timeProvider: timeProvider);
    }

    private static HttpResponseMessage JsonResponse(string json, HttpStatusCode statusCode = HttpStatusCode.OK)
        => new(statusCode)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private sealed record CapturedRequest(HttpMethod Method, Uri? RequestUri, string? UserAgent, string? Accept);

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        : HttpMessageHandler
    {
        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> syncResponder)
            : this((req, _) => Task.FromResult(syncResponder(req)))
        {
        }

        public List<CapturedRequest> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var userAgent = request.Headers.TryGetValues("User-Agent", out var uaValues)
                ? string.Join(" ", uaValues)
                : null;
            var accept = request.Headers.TryGetValues("Accept", out var acceptValues)
                ? string.Join(", ", acceptValues)
                : null;

            Requests.Add(new CapturedRequest(request.Method, request.RequestUri, userAgent, accept));
            return responder(request, cancellationToken);
        }
    }

    private sealed class InMemorySettingsService(AppSettings initial) : ISettingsService
    {
        private AppSettings _current = initial.Normalize();

        public AppSettings Current => _current;
        public SettingsLoadWarning? LastLoadWarning => null;
        public event EventHandler<AppSettings>? SettingsChanged;

        public Task<SettingsLoadResult> LoadAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new SettingsLoadResult(_current));

        public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
        {
            _current = settings.Normalize();
            SettingsChanged?.Invoke(this, _current);
            return Task.CompletedTask;
        }

        public Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> updater, CancellationToken cancellationToken = default)
        {
            _current = updater(_current).Normalize();
            SettingsChanged?.Invoke(this, _current);
            return Task.FromResult(_current);
        }
    }

    private sealed class ControllableTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private readonly object _gate = new();
        private DateTimeOffset _utcNow = initialUtc;
        private readonly List<ControllableTimer> _timers = [];

        public override DateTimeOffset GetUtcNow()
        {
            lock (_gate)
            {
                return _utcNow;
            }
        }

        public void Advance(TimeSpan delta)
        {
            List<ControllableTimer> dueTimers = [];
            lock (_gate)
            {
                _utcNow += delta;
                foreach (var timer in _timers)
                {
                    if (timer.IsDue(_utcNow))
                    {
                        dueTimers.Add(timer);
                    }
                }
            }

            foreach (var timer in dueTimers)
            {
                timer.Fire();
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ControllableTimer(this, callback, state, dueTime);
            lock (_gate)
            {
                _timers.Add(timer);
            }

            if (dueTime == TimeSpan.Zero)
            {
                timer.Fire();
            }

            return timer;
        }

        private void RemoveTimer(ControllableTimer timer)
        {
            lock (_gate)
            {
                _timers.Remove(timer);
            }
        }

        private sealed class ControllableTimer : ITimer
        {
            private readonly ControllableTimeProvider _owner;
            private readonly TimerCallback _callback;
            private readonly object? _state;
            private DateTimeOffset? _dueAtUtc;
            private bool _disposed;

            public ControllableTimer(
                ControllableTimeProvider owner,
                TimerCallback callback,
                object? state,
                TimeSpan dueTime)
            {
                _owner = owner;
                _callback = callback;
                _state = state;
                _dueAtUtc = dueTime == Timeout.InfiniteTimeSpan
                    ? null
                    : owner.GetUtcNow() + dueTime;
            }

            public bool IsDue(DateTimeOffset now)
                => !_disposed && _dueAtUtc is { } due && now >= due;

            public void Fire()
            {
                if (_disposed)
                {
                    return;
                }

                _dueAtUtc = null;
                _callback(_state);
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (_disposed)
                {
                    return false;
                }

                _dueAtUtc = dueTime == Timeout.InfiniteTimeSpan
                    ? null
                    : _owner.GetUtcNow() + dueTime;
                return true;
            }

            public void Dispose()
            {
                _disposed = true;
                _owner.RemoveTimer(this);
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
