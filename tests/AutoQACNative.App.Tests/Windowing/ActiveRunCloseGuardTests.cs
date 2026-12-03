using AutoQACNative.App.Windowing;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.Windowing;

public sealed class ActiveRunCloseGuardTests
{
    [Fact]
    public async Task RequestCloseAsync_WhenIdle_PermitsImmediateCloseWithoutPrompting()
    {
        var guard = new ActiveRunCloseGuard();
        var prompted = false;
        var closed = false;

        guard.ShouldInterceptClose().ShouldBeFalse();

        var decision = await guard.RequestCloseAsync(
            confirmAsync: _ =>
            {
                prompted = true;
                return Task.FromResult(true);
            },
            approveAndClose: () => closed = true,
            cancellationToken: TestContext.Current.CancellationToken);

        decision.ShouldBe(CloseGuardDecision.AllowedImmediately);
        prompted.ShouldBeFalse();
        closed.ShouldBeTrue();
    }

    [Fact]
    public async Task RequestCloseAsync_WhenRunActiveAndUserDeclines_DoesNotCancelRunOrClose()
    {
        var guard = new ActiveRunCloseGuard();
        var cancelRequested = false;
        var closeApproved = false;
        ActiveRunClosePrompt? capturedPrompt = null;

        using var runScope = guard.BeginRun(
            totalCount: 6,
            isDryRun: false,
            requestCancel: () => cancelRequested = true);
        guard.UpdateRunProgress(completedCount: 2, totalCount: 6, activePluginName: "MyMod.esp");

        guard.ShouldInterceptClose().ShouldBeTrue();

        var decision = await guard.RequestCloseAsync(
            confirmAsync: prompt =>
            {
                capturedPrompt = prompt;
                return Task.FromResult(false);
            },
            approveAndClose: () => closeApproved = true,
            cancellationToken: TestContext.Current.CancellationToken);

        decision.ShouldBe(CloseGuardDecision.CancelledByUser);
        capturedPrompt.ShouldNotBeNull();
        capturedPrompt.Message.ShouldContain("2/6");
        capturedPrompt.IsDryRun.ShouldBeFalse();
        cancelRequested.ShouldBeFalse();
        closeApproved.ShouldBeFalse();
        guard.IsClosePending.ShouldBeFalse();
    }

    [Fact]
    public async Task RequestCloseAsync_WhenInNonCancellableAtomicCommitWindow_WaitsUntilCommitExitsBeforeClosing()
    {
        var guard = new ActiveRunCloseGuard();
        var cancelRequested = false;
        var closeApproved = false;
        var runCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runScope = guard.BeginRun(
            totalCount: 4,
            isDryRun: false,
            requestCancel: () => cancelRequested = true,
            runCompletionTask: runCompleted.Task);
        guard.UpdateRunProgress(completedCount: 1, totalCount: 4, activePluginName: "BigMod.esp");

        var commitScope1 = guard.EnterNonCancellableCommitWindow("BigMod.esp");
        var commitScope2 = guard.EnterNonCancellableCommitWindow("BigMod.esp"); // nested safety

        guard.IsInNonCancellableCommit.ShouldBeTrue();

        ActiveRunClosePrompt? capturedPrompt = null;
        var closeTask = guard.RequestCloseAsync(
            confirmAsync: prompt =>
            {
                capturedPrompt = prompt;
                return Task.FromResult(true);
            },
            approveAndClose: () => closeApproved = true,
            cancellationToken: TestContext.Current.CancellationToken);

        // Give async continuation a moment to settle at the commit barrier
        await Task.Delay(50, TestContext.Current.CancellationToken);

        capturedPrompt.ShouldNotBeNull();
        capturedPrompt.IsInNonCancellableCommit.ShouldBeTrue();
        cancelRequested.ShouldBeTrue();
        closeApproved.ShouldBeFalse();
        closeTask.IsCompleted.ShouldBeFalse();

        // First nested scope exits, second still holds the atomic commit window open
        commitScope1.Dispose();
        await Task.Delay(30, TestContext.Current.CancellationToken);
        guard.IsInNonCancellableCommit.ShouldBeTrue();
        closeTask.IsCompleted.ShouldBeFalse();
        closeApproved.ShouldBeFalse();

        // Final commit scope exits, then run finishes safely
        commitScope2.Dispose();
        guard.IsInNonCancellableCommit.ShouldBeFalse();

        runScope.Dispose();
        runCompleted.TrySetResult();

        var decision = await closeTask;
        decision.ShouldBe(CloseGuardDecision.ApprovedAfterCancel);
        closeApproved.ShouldBeTrue();
        guard.IsClosePending.ShouldBeFalse();
    }

    [Fact]
    public async Task RequestCloseAsync_WhenAlreadyPending_DoesNotOpenDuplicateConfirmationPrompt()
    {
        var guard = new ActiveRunCloseGuard();
        var promptCount = 0;
        var promptGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var runScope = guard.BeginRun(totalCount: 2, isDryRun: true, requestCancel: static () => { });

        var firstClose = guard.RequestCloseAsync(
            confirmAsync: _ =>
            {
                promptCount++;
                return promptGate.Task;
            },
            cancellationToken: TestContext.Current.CancellationToken);

        var secondDecision = await guard.RequestCloseAsync(
            confirmAsync: _ =>
            {
                promptCount++;
                return Task.FromResult(true);
            },
            cancellationToken: TestContext.Current.CancellationToken);

        secondDecision.ShouldBe(CloseGuardDecision.AlreadyPending);
        promptCount.ShouldBe(1);

        promptGate.TrySetResult(false);
        (await firstClose).ShouldBe(CloseGuardDecision.CancelledByUser);
    }

    [AvaloniaFact]
    public async Task AttachToWindow_InterceptsCloseDuringActiveRun_WaitsForCommitAndThenClosesWindow()
    {
        var guard = new ActiveRunCloseGuard();
        var window = new Window();
        var closedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closedTcs.TrySetResult();

        var cancelRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runScope = guard.BeginRun(
            totalCount: 3,
            isDryRun: false,
            requestCancel: () => cancelRequested.TrySetResult(),
            runCompletionTask: runFinished.Task);
        var commitScope = guard.EnterNonCancellableCommitWindow("ModA.esp");

        using var attachment = guard.AttachToWindow(
            window,
            confirmAsync: _ => Task.FromResult(true));

        window.Show();
        window.Close();

        // Must have been intercepted and cancelled synchronously
        closedTcs.Task.IsCompleted.ShouldBeFalse();
        await cancelRequested.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        closedTcs.Task.IsCompleted.ShouldBeFalse();

        // Release commit window and finish run -> window should now close cleanly
        commitScope.Dispose();
        runScope.Dispose();
        runFinished.TrySetResult();

        await closedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        closedTcs.Task.IsCompleted.ShouldBeTrue();
    }

    [AvaloniaFact]
    public void AttachToWindow_WhenIdle_ClosesWindowImmediatelyWithoutPrompt()
    {
        var guard = new ActiveRunCloseGuard();
        var window = new Window();
        var prompted = false;
        var wasClosed = false;
        window.Closed += (_, _) => wasClosed = true;

        using var attachment = guard.AttachToWindow(
            window,
            confirmAsync: _ =>
            {
                prompted = true;
                return Task.FromResult(false);
            });

        window.Show();
        window.Close();

        prompted.ShouldBeFalse();
        wasClosed.ShouldBeTrue();
    }

    [Fact]
    public async Task RequestCloseAsync_WhenOnlyCommitWindowIsActive_StillBlocksUntilCommitExits()
    {
        var guard = new ActiveRunCloseGuard();
        var closeApproved = false;
        var commitScope = guard.EnterNonCancellableCommitWindow("FinalMod.esp");

        guard.ShouldInterceptClose().ShouldBeTrue();

        var closeTask = guard.RequestCloseAsync(
            confirmAsync: _ => Task.FromResult(true),
            approveAndClose: () => closeApproved = true,
            cancellationToken: TestContext.Current.CancellationToken);

        await Task.Delay(40, TestContext.Current.CancellationToken);
        closeTask.IsCompleted.ShouldBeFalse();
        closeApproved.ShouldBeFalse();

        commitScope.Dispose();

        var decision = await closeTask;
        decision.ShouldBe(CloseGuardDecision.ApprovedAfterCancel);
        closeApproved.ShouldBeTrue();
    }

    [Fact]
    public async Task RequestCloseAsync_WhenRunCompletionTaskFaults_StillWaitsForCommitAndApprovesClose()
    {
        var guard = new ActiveRunCloseGuard();
        var closeApproved = false;
        var runFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runScope = guard.BeginRun(
            totalCount: 2,
            isDryRun: false,
            requestCancel: () => runFinished.TrySetException(new IOException("Simulated teardown I/O failure")),
            runCompletionTask: runFinished.Task);
        var commitScope = guard.EnterNonCancellableCommitWindow("FaultedMod.esp");

        var closeTask = guard.RequestCloseAsync(
            confirmAsync: _ => Task.FromResult(true),
            approveAndClose: () => closeApproved = true,
            cancellationToken: TestContext.Current.CancellationToken);

        await Task.Delay(40, TestContext.Current.CancellationToken);
        closeTask.IsCompleted.ShouldBeFalse();
        closeApproved.ShouldBeFalse();

        // Once the atomic commit window exits, the faulted runCompletionTask must not block or trap exit.
        commitScope.Dispose();
        runScope.Dispose();

        var decision = await closeTask;
        decision.ShouldBe(CloseGuardDecision.ApprovedAfterCancel);
        closeApproved.ShouldBeTrue();
        guard.IsClosePending.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task AttachToWindow_WhenConfirmDialogFaults_LeavesWindowOpenAndAllowsRetry()
    {
        var guard = new ActiveRunCloseGuard();
        var window = new Window();
        var closedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closedTcs.TrySetResult();

        var runFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var runScope = guard.BeginRun(
            totalCount: 1,
            isDryRun: true,
            requestCancel: () => runFinished.TrySetResult(),
            runCompletionTask: runFinished.Task);

        var attempt = 0;
        var firstAttemptStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var attachment = guard.AttachToWindow(
            window,
            confirmAsync: _ =>
            {
                if (Interlocked.Increment(ref attempt) == 1)
                {
                    firstAttemptStarted.TrySetResult();
                    return Task.FromException<bool>(new InvalidOperationException("Dialog host fault"));
                }

                return Task.FromResult(true);
            });

        window.Show();
        window.Close();

        await firstAttemptStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);

        closedTcs.Task.IsCompleted.ShouldBeFalse();
        guard.IsClosePending.ShouldBeFalse();

        // Second attempt should succeed cleanly.
        window.Close();
        await closedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        closedTcs.Task.IsCompleted.ShouldBeTrue();
    }
}
