using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Miaosoft.AutoUI.Tests;

[TestClass]
public sealed class RetryExecutorTests
{
    [TestMethod]
    public async Task StepRetriesOnlyUntilTheConfiguredAttempt()
    {
        var attempts = 0;
        var execution = await AutoUIRetryExecutor.ExecuteAsync<int>(
            (_, _) =>
            {
                attempts++;
                return Task.FromResult(
                    AutoUIRetryAttemptResult<int>.Retry("retry"));
            },
            new(
                Times: 2,
                Delay: TimeSpan.Zero));

        Assert.AreEqual(3, attempts);
        Assert.AreEqual(AutoUIRetryDisposition.Failed, execution.Disposition);
    }

    [TestMethod]
    public async Task UnknownAfterDispatchDoesNotRetry()
    {
        var attempts = 0;
        var execution = await AutoUIRetryExecutor.ExecuteAsync<int>(
            (_, _) =>
            {
                attempts++;
                return Task.FromResult(
                    AutoUIRetryAttemptResult<int>.Undetermined(
                        new TimeoutException("response not received")));
            },
            new(Times: 5, Delay: TimeSpan.Zero));

        Assert.AreEqual(1, attempts);
        Assert.AreEqual(AutoUIRetryDisposition.Unknown, execution.Disposition);
        Assert.IsTrue(execution.ActionDispatched);
    }

    [TestMethod]
    public async Task ADispatchedRetryableResultIsNotRepeated()
    {
        var attempts = 0;
        var execution = await AutoUIRetryExecutor.ExecuteAsync<int>(
            (_, _) =>
            {
                attempts++;
                return Task.FromResult(
                    AutoUIRetryAttemptResult<int>.Retry(
                        "socket was already written", actionDispatched: true));
            },
            new(Times: 5, Delay: TimeSpan.Zero));

        Assert.AreEqual(1, attempts);
        Assert.AreEqual(AutoUIRetryDisposition.Failed, execution.Disposition);
    }

    [TestMethod]
    public void DelayPoliciesAreBoundedAndPredictable()
    {
        var unit = TimeSpan.FromMilliseconds(100);
        Assert.AreEqual(unit, new AutoUIRetryPolicy(
            Delay: unit,
            DelayKind: AutoUIRetryDelayKind.Fixed,
            MaximumDelay: TimeSpan.FromSeconds(1)).DelayFor(4));
        Assert.AreEqual(TimeSpan.FromMilliseconds(300), new AutoUIRetryPolicy(
            Delay: unit,
            DelayKind: AutoUIRetryDelayKind.Linear,
            MaximumDelay: TimeSpan.FromSeconds(1)).DelayFor(3));
        Assert.AreEqual(TimeSpan.FromMilliseconds(400), new AutoUIRetryPolicy(
            Delay: unit,
            DelayKind: AutoUIRetryDelayKind.Exponential,
            MaximumDelay: TimeSpan.FromSeconds(1)).DelayFor(3));
        Assert.AreEqual(TimeSpan.FromSeconds(1), new AutoUIRetryPolicy(
            Delay: unit,
            DelayKind: AutoUIRetryDelayKind.Exponential,
            MaximumDelay: TimeSpan.FromSeconds(1)).DelayFor(20));
    }

    [TestMethod]
    public async Task ScopedRetryUsesTheEarliestTotalOrBusinessDeadline()
    {
        var clock = new ManualClock();
        var recoveryCalled = false;
        var scope = ScopedScope(
            _ => Task.FromResult(AutoUIScopedRetryAttemptResult<int>.Retry(
                new TimeoutException("not verified"))),
            [
                new(
                    "reopen",
                    _ => true,
                    _ =>
                    {
                        recoveryCalled = true;
                        return Task.FromResult(AutoUIScopedRetryRecoveryResult.Recovered());
                    })
            ]);
        var executionTask = AutoUIScopedRetryExecutor.ExecuteAsync(
            scope,
            new(
                TimeSpan.FromSeconds(10),
                clock.GetUtcNow().AddMilliseconds(500),
                MinimumDelay: TimeSpan.FromSeconds(1),
                MaximumDelay: TimeSpan.FromSeconds(1)),
            clock);

        clock.Advance(500);
        var execution = await executionTask.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.AreEqual(AutoUIScopedRetryDisposition.DeadlineExceeded, execution.Disposition);
        Assert.IsFalse(recoveryCalled);
        Assert.AreEqual(1, execution.Attempts);
    }

    [TestMethod]
    public async Task ScopedRetryStopsAtTheDispatchLimit()
    {
        var routeCalls = 0;
        var scope = ScopedScope(
            context =>
            {
                context.MarkActionDispatched();
                return Task.FromResult(AutoUIScopedRetryAttemptResult<int>.Retry(
                    new TimeoutException("write not confirmed"),
                    actionDispatched: true,
                    postconditionNotReached: true));
            },
            [
                new(
                    "reset",
                    _ => true,
                    _ =>
                    {
                        routeCalls++;
                        return Task.FromResult(AutoUIScopedRetryRecoveryResult.Recovered());
                    })
            ]);

        var execution = await AutoUIScopedRetryExecutor.ExecuteAsync(
            scope,
            new(
                TimeSpan.FromSeconds(5),
                MaximumDispatches: 1,
                MinimumDelay: TimeSpan.Zero,
                MaximumDelay: TimeSpan.Zero));

        Assert.AreEqual(
            AutoUIScopedRetryDisposition.DispatchLimitExceeded,
            execution.Disposition);
        Assert.AreEqual(1, execution.Attempts);
        Assert.AreEqual(1, execution.Dispatches);
        Assert.AreEqual(0, routeCalls);
    }

    [TestMethod]
    public void ScopedRetryBackoffIsBoundedAndPredictable()
    {
        var window = new AutoUIScopedRetryWindow(
            TimeSpan.FromSeconds(30),
            MinimumDelay: TimeSpan.FromMilliseconds(100),
            MaximumDelay: TimeSpan.FromMilliseconds(300),
            DelayKind: AutoUIRetryDelayKind.Exponential);

        Assert.AreEqual(TimeSpan.FromMilliseconds(100), window.DelayFor(1));
        Assert.AreEqual(TimeSpan.FromMilliseconds(200), window.DelayFor(2));
        Assert.AreEqual(TimeSpan.FromMilliseconds(300), window.DelayFor(3));
        Assert.AreEqual(TimeSpan.FromMilliseconds(300), window.DelayFor(20));
    }

    [TestMethod]
    public async Task ScopedRetryCancellationPreservesTheOriginalFailure()
    {
        var clock = new ManualClock();
        using var cancellation = new CancellationTokenSource();
        var original = new TimeoutException("first attempt timed out");
        var scope = ScopedScope(
            _ => Task.FromResult(AutoUIScopedRetryAttemptResult<int>.Retry(original)),
            [MatchingRecoveredRoute()]);
        var executionTask = AutoUIScopedRetryExecutor.ExecuteAsync(
            scope,
            new(
                TimeSpan.FromSeconds(30),
                MinimumDelay: TimeSpan.FromSeconds(1),
                MaximumDelay: TimeSpan.FromSeconds(1)),
            clock,
            cancellation.Token);

        cancellation.Cancel();
        var execution = await executionTask.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.AreEqual(AutoUIScopedRetryDisposition.Cancelled, execution.Disposition);
        Assert.AreSame(original, execution.Error);
    }

    [TestMethod]
    public async Task NotDispatchedRetryWithStableCheckpointNeedsNoRecoveryRoute()
    {
        var attempts = 0;
        var scope = new AutoUIScopedRetryScope<int>(
            "resolve-again",
            AutoUIRetryScopeKind.SingleStep,
            new("ready", _ => Task.FromResult(true)),
            _ => Task.FromResult(AutoUIScopedRetryObservation<int>.Incomplete()),
            _ =>
            {
                attempts++;
                return Task.FromResult(attempts == 1
                    ? AutoUIScopedRetryAttemptResult<int>.Retry(
                        new TimeoutException("focus contention before dispatch"))
                    : AutoUIScopedRetryAttemptResult<int>.Success(42));
            },
            AutomaticRetry: true);

        var execution = await AutoUIScopedRetryExecutor.ExecuteAsync(
            scope,
            new(
                TimeSpan.FromSeconds(5),
                MinimumDelay: TimeSpan.Zero,
                MaximumDelay: TimeSpan.Zero));

        Assert.AreEqual(AutoUIScopedRetryDisposition.Succeeded, execution.Disposition);
        Assert.AreEqual(42, execution.Value);
        Assert.AreEqual(2, attempts);
        Assert.AreEqual(0, execution.Recoveries);
        Assert.IsEmpty(execution.RecoveryDiagnostics);
    }

    [TestMethod]
    public async Task InitialCheckpointRecoveryCanCompleteWithoutScopeDispatch()
    {
        var checkpointReady = false;
        var completed = false;
        var attempts = 0;
        var scope = new AutoUIScopedRetryScope<int>(
            "complete-during-recovery",
            AutoUIRetryScopeKind.SingleStep,
            new("ready", _ => Task.FromResult(checkpointReady)),
            _ => Task.FromResult(completed
                ? AutoUIScopedRetryObservation<int>.Complete(42)
                : AutoUIScopedRetryObservation<int>.Incomplete()),
            _ =>
            {
                attempts++;
                return Task.FromResult(AutoUIScopedRetryAttemptResult<int>.Success(0));
            },
            [
                new(
                    "restore",
                    evidence => evidence.Stage == "Checkpoint",
                    context =>
                    {
                        checkpointReady = true;
                        completed = true;
                        context.MarkActionDispatched();
                        return Task.FromResult(
                            AutoUIScopedRetryRecoveryResult.Recovered(
                                actionDispatched: true));
                    })
            ],
            AutomaticRetry: true);

        var execution = await AutoUIScopedRetryExecutor.ExecuteAsync(
            scope,
            new(
                TimeSpan.FromSeconds(5),
                MaximumDispatches: 1,
                MinimumDelay: TimeSpan.Zero,
                MaximumDelay: TimeSpan.Zero));

        Assert.AreEqual(AutoUIScopedRetryDisposition.Succeeded, execution.Disposition);
        Assert.AreEqual(42, execution.Value);
        Assert.AreEqual(0, attempts);
        Assert.AreEqual(0, execution.Attempts);
        Assert.AreEqual(1, execution.Dispatches);
    }

    [TestMethod]
    public async Task InitialCheckpointRecoveryHonorsExhaustedDispatchBudgetBeforeAttempt()
    {
        var checkpointReady = false;
        var attempts = 0;
        var scope = new AutoUIScopedRetryScope<int>(
            "dispatch-budget-exhausted-by-recovery",
            AutoUIRetryScopeKind.SingleStep,
            new("ready", _ => Task.FromResult(checkpointReady)),
            _ => Task.FromResult(AutoUIScopedRetryObservation<int>.Incomplete()),
            _ =>
            {
                attempts++;
                return Task.FromResult(AutoUIScopedRetryAttemptResult<int>.Success(0));
            },
            [
                new(
                    "restore",
                    evidence => evidence.Stage == "Checkpoint",
                    context =>
                    {
                        checkpointReady = true;
                        context.MarkActionDispatched();
                        return Task.FromResult(
                            AutoUIScopedRetryRecoveryResult.Recovered(
                                actionDispatched: true));
                    })
            ],
            AutomaticRetry: true);

        var execution = await AutoUIScopedRetryExecutor.ExecuteAsync(
            scope,
            new(
                TimeSpan.FromSeconds(5),
                MaximumDispatches: 1,
                MinimumDelay: TimeSpan.Zero,
                MaximumDelay: TimeSpan.Zero));

        Assert.AreEqual(
            AutoUIScopedRetryDisposition.DispatchLimitExceeded,
            execution.Disposition);
        Assert.AreEqual(0, attempts);
        Assert.AreEqual(0, execution.Attempts);
        Assert.AreEqual(1, execution.Dispatches);
    }

    [TestMethod]
    public async Task InitialCheckpointRecoveryObservationErrorDoesNotDispatchScope()
    {
        var checkpointReady = false;
        var observationFailure = new TimeoutException("postcondition observation timed out");
        var observations = 0;
        var attempts = 0;
        var scope = new AutoUIScopedRetryScope<int>(
            "initial-observation-unknown",
            AutoUIRetryScopeKind.SingleStep,
            new("ready", _ => Task.FromResult(checkpointReady)),
            _ =>
            {
                observations++;
                return observations == 1
                    ? Task.FromResult(AutoUIScopedRetryObservation<int>.Incomplete())
                    : Task.FromException<AutoUIScopedRetryObservation<int>>(
                        observationFailure);
            },
            _ =>
            {
                attempts++;
                return Task.FromResult(AutoUIScopedRetryAttemptResult<int>.Success(0));
            },
            [
                new(
                    "restore",
                    evidence => evidence.Stage == "Checkpoint",
                    _ =>
                    {
                        checkpointReady = true;
                        return Task.FromResult(AutoUIScopedRetryRecoveryResult.Recovered());
                    })
            ],
            AutomaticRetry: true);

        var execution = await AutoUIScopedRetryExecutor.ExecuteAsync(
            scope,
            new(
                TimeSpan.FromSeconds(5),
                MinimumDelay: TimeSpan.Zero,
                MaximumDelay: TimeSpan.Zero));

        Assert.AreEqual(AutoUIScopedRetryDisposition.Unknown, execution.Disposition);
        Assert.AreEqual(0, attempts);
        Assert.AreEqual(0, execution.Attempts);
        Assert.AreEqual(1, execution.Recoveries);
        Assert.IsNotNull(execution.Error);
        Assert.IsTrue(execution.RecoveryDiagnostics[0].CheckpointVerified);
    }

    [TestMethod]
    public async Task NotDispatchedRetryWithInvalidCheckpointAndNoRouteIsUnavailable()
    {
        var checkpointReady = true;
        var attempts = 0;
        var scope = ScopedScope(
            _ =>
            {
                attempts++;
                checkpointReady = false;
                return Task.FromResult(AutoUIScopedRetryAttemptResult<int>.Retry(
                    new InvalidOperationException("retry requested")));
            });
        scope = scope with
        {
            Checkpoint = new("ready", _ => Task.FromResult(checkpointReady))
        };

        var execution = await AutoUIScopedRetryExecutor.ExecuteAsync(scope);

        Assert.AreEqual(
            AutoUIScopedRetryDisposition.RecoveryUnavailable,
            execution.Disposition);
        Assert.AreEqual(1, attempts);
        Assert.AreEqual(0, execution.Recoveries);
    }

    [TestMethod]
    public async Task ScopedRetryRejectsAmbiguousRecoveryRoutes()
    {
        var firstCalls = 0;
        var secondCalls = 0;
        var scope = ScopedScope(
            _ => Task.FromResult(AutoUIScopedRetryAttemptResult<int>.Recover(
                new InvalidOperationException("reset required"),
                actionDispatched: true,
                postconditionNotReached: true)),
            [
                new("first", _ => true, _ =>
                {
                    firstCalls++;
                    return Task.FromResult(AutoUIScopedRetryRecoveryResult.Recovered());
                }),
                new("second", _ => true, _ =>
                {
                    secondCalls++;
                    return Task.FromResult(AutoUIScopedRetryRecoveryResult.Recovered());
                })
            ]);

        var execution = await AutoUIScopedRetryExecutor.ExecuteAsync(scope);

        Assert.AreEqual(AutoUIScopedRetryDisposition.RecoveryAmbiguous, execution.Disposition);
        Assert.AreEqual(0, firstCalls);
        Assert.AreEqual(0, secondCalls);
    }

    [TestMethod]
    public async Task VerifiedRecoveryReplaysTheCompleteBundledScope()
    {
        var steps = new List<string>();
        var checkpointVerifications = 0;
        var checkpointReady = true;
        var recoveryStarted = false;
        var completed = false;
        var scope = new AutoUIScopedRetryScope<int>(
            "bundle",
            AutoUIRetryScopeKind.Bundled,
            new(
                "draft-ready",
                _ =>
                {
                    checkpointVerifications++;
                    return Task.FromResult(checkpointReady);
                }),
            _ => Task.FromResult(completed
                ? AutoUIScopedRetryObservation<int>.Complete(42)
                : AutoUIScopedRetryObservation<int>.Incomplete()),
            context =>
            {
                steps.Add("resolve");
                steps.Add("dispatch");
                if (!recoveryStarted)
                {
                    checkpointReady = false;
                    context.MarkActionDispatched();
                    return Task.FromResult(AutoUIScopedRetryAttemptResult<int>.Recover(
                        new TimeoutException("bundle did not verify"),
                        actionDispatched: true,
                        postconditionNotReached: true));
                }

                completed = true;
                return Task.FromResult(AutoUIScopedRetryAttemptResult<int>.Success(42));
            },
            [
                new(
                    "rebuild",
                    evidence => evidence.Stage == "Attempt",
                    _ =>
                    {
                        recoveryStarted = true;
                        checkpointReady = true;
                        steps.Clear();
                        return Task.FromResult(AutoUIScopedRetryRecoveryResult.Recovered());
                    })
            ],
            AutomaticRetry: true);

        var execution = await AutoUIScopedRetryExecutor.ExecuteAsync(
            scope,
            new(
                TimeSpan.FromSeconds(5),
                MinimumDelay: TimeSpan.Zero,
                MaximumDelay: TimeSpan.Zero));

        Assert.AreEqual(AutoUIScopedRetryDisposition.Succeeded, execution.Disposition);
        Assert.AreEqual(42, execution.Value);
        Assert.AreEqual(2, execution.Attempts);
        CollectionAssert.AreEqual(new[] { "resolve", "dispatch" }, steps);
        Assert.IsGreaterThanOrEqualTo(2, checkpointVerifications);
        Assert.AreEqual(1, execution.Recoveries);
        Assert.IsTrue(execution.RecoveryDiagnostics[0].CheckpointVerified);
    }

    [TestMethod]
    public async Task AttemptRecoveryObservationErrorDoesNotReplayScope()
    {
        var checkpointReady = true;
        var original = new TimeoutException("attempt postcondition was not reached");
        var observationFailure = new TimeoutException("post-recovery observation timed out");
        var observations = 0;
        var attempts = 0;
        var scope = new AutoUIScopedRetryScope<int>(
            "attempt-observation-unknown",
            AutoUIRetryScopeKind.SingleStep,
            new("ready", _ => Task.FromResult(checkpointReady)),
            _ =>
            {
                observations++;
                return observations <= 2
                    ? Task.FromResult(AutoUIScopedRetryObservation<int>.Incomplete())
                    : Task.FromException<AutoUIScopedRetryObservation<int>>(
                        observationFailure);
            },
            context =>
            {
                attempts++;
                checkpointReady = false;
                context.MarkActionDispatched();
                return Task.FromResult(AutoUIScopedRetryAttemptResult<int>.Recover(
                    original,
                    actionDispatched: true,
                    postconditionNotReached: true));
            },
            [
                new(
                    "restore",
                    evidence => evidence.Stage == "Attempt",
                    _ =>
                    {
                        checkpointReady = true;
                        return Task.FromResult(AutoUIScopedRetryRecoveryResult.Recovered());
                    })
            ],
            AutomaticRetry: true);

        var execution = await AutoUIScopedRetryExecutor.ExecuteAsync(
            scope,
            new(
                TimeSpan.FromSeconds(5),
                MaximumDispatches: 2,
                MinimumDelay: TimeSpan.Zero,
                MaximumDelay: TimeSpan.Zero));

        Assert.AreEqual(AutoUIScopedRetryDisposition.Unknown, execution.Disposition);
        Assert.AreEqual(1, attempts);
        Assert.AreEqual(1, execution.Attempts);
        Assert.AreEqual(1, execution.Recoveries);
        Assert.AreSame(original, execution.Error);
        Assert.IsTrue(execution.RecoveryDiagnostics[0].CheckpointVerified);
    }

    [TestMethod]
    public async Task UnknownMayRecoverAndObserveButCannotDispatchAgain()
    {
        var attempts = 0;
        var scope = ScopedScope(
            context =>
            {
                attempts++;
                context.MarkActionDispatched();
                return Task.FromResult(AutoUIScopedRetryAttemptResult<int>.Unknown(
                    new TimeoutException("outcome unknown")));
            },
            [MatchingRecoveredRoute()]);

        var execution = await AutoUIScopedRetryExecutor.ExecuteAsync(
            scope,
            new(
                TimeSpan.FromSeconds(5),
                MaximumDispatches: 2,
                MinimumDelay: TimeSpan.Zero,
                MaximumDelay: TimeSpan.Zero));

        Assert.AreEqual(AutoUIScopedRetryDisposition.Unknown, execution.Disposition);
        Assert.AreEqual(1, attempts);
        Assert.AreEqual(1, execution.Recoveries);
    }

    [TestMethod]
    public async Task NotDispatchedUnknownRemainsOneAttemptWithoutARoute()
    {
        var attempts = 0;
        var scope = ScopedScope(
            _ =>
            {
                attempts++;
                return Task.FromResult(AutoUIScopedRetryAttemptResult<int>.Unknown(
                    new TimeoutException("outcome unknown"),
                    actionDispatched: false));
            });

        var execution = await AutoUIScopedRetryExecutor.ExecuteAsync(
            scope,
            new(
                TimeSpan.FromSeconds(5),
                MinimumDelay: TimeSpan.Zero,
                MaximumDelay: TimeSpan.Zero));

        Assert.AreEqual(
            AutoUIScopedRetryDisposition.RecoveryUnavailable,
            execution.Disposition);
        Assert.AreEqual(1, attempts);
        Assert.AreEqual(0, execution.Recoveries);
    }

    [TestMethod]
    public async Task RecoveryFailureDoesNotReplaceTheOriginalException()
    {
        var original = new TimeoutException("attempt failed");
        var recoveryError = new InvalidOperationException("reset failed");
        var scope = ScopedScope(
            _ => Task.FromResult(AutoUIScopedRetryAttemptResult<int>.Recover(
                original,
                actionDispatched: true,
                postconditionNotReached: true)),
            [new("reset", _ => true, _ => Task.FromException<AutoUIScopedRetryRecoveryResult>(
                recoveryError))]);

        var execution = await AutoUIScopedRetryExecutor.ExecuteAsync(
            scope,
            new(
                TimeSpan.FromSeconds(5),
                MinimumDelay: TimeSpan.Zero,
                MaximumDelay: TimeSpan.Zero));

        Assert.AreEqual(AutoUIScopedRetryDisposition.RecoveryFailed, execution.Disposition);
        Assert.AreSame(original, execution.Error);
        Assert.AreSame(recoveryError, execution.RecoveryDiagnostics[0].Error);
    }

    [TestMethod]
    public async Task RecoveryCheckpointUsesTheSharedVerificationTimeout()
    {
        var clock = new ManualClock();
        var original = new TimeoutException("attempt failed");
        var checkpointReady = true;
        var hang = false;
        var never = new TaskCompletionSource<bool>();
        var scope = new AutoUIScopedRetryScope<int>(
            "verify-timeout",
            AutoUIRetryScopeKind.SingleStep,
            new("ready", _ => hang ? never.Task : Task.FromResult(checkpointReady)),
            _ => Task.FromResult(AutoUIScopedRetryObservation<int>.Incomplete()),
            _ =>
            {
                checkpointReady = false;
                return Task.FromResult(AutoUIScopedRetryAttemptResult<int>.Recover(original));
            },
            [
                new(
                    "reset",
                    _ => true,
                    _ =>
                    {
                        checkpointReady = true;
                        hang = true;
                        return Task.FromResult(AutoUIScopedRetryRecoveryResult.Recovered());
                    })
            ],
            AutomaticRetry: true);
        var executionTask = AutoUIScopedRetryExecutor.ExecuteAsync(
            scope,
            new(
                TimeSpan.FromSeconds(5),
                VerificationTimeout: TimeSpan.FromMilliseconds(50),
                MinimumDelay: TimeSpan.Zero,
                MaximumDelay: TimeSpan.Zero),
            clock);

        clock.Advance(50);
        var execution = await executionTask.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.AreEqual(AutoUIScopedRetryDisposition.RecoveryFailed, execution.Disposition);
        Assert.AreSame(original, execution.Error);
        Assert.IsFalse(execution.RecoveryDiagnostics[0].CheckpointVerified);
        Assert.IsInstanceOfType<TimeoutException>(
            execution.RecoveryDiagnostics[0].Error);
    }

    [TestMethod]
    public async Task ImplementationSwitchWaitsForCurrentScopeAndRequiresSafeFailure()
    {
        var firstAttempts = 0;
        var secondAttempts = 0;
        var firstCheckpointReady = true;
        var implementations = new[]
        {
            Implementation(
                "first",
                new AutoUIScopedRetryScope<int>(
                    "first-scope",
                    AutoUIRetryScopeKind.SingleStep,
                    new("ready", _ => Task.FromResult(firstCheckpointReady)),
                    _ => Task.FromResult(AutoUIScopedRetryObservation<int>.Incomplete()),
                    _ =>
                    {
                        firstAttempts++;
                        firstCheckpointReady = false;
                        return Task.FromResult(
                            AutoUIScopedRetryAttemptResult<int>.Retry(
                                new TimeoutException("known not reached")));
                    },
                    AutomaticRetry: true)),
            Implementation(
                "second",
                ScopedScope(_ =>
                {
                    secondAttempts++;
                    return Task.FromResult(
                        AutoUIScopedRetryAttemptResult<int>.Success(42));
                }))
        };

        var execution = await AutoUIScopedRetryExecutor.ExecuteImplementationsAsync(
            implementations);

        Assert.AreEqual("second", execution.SuccessfulImplementation);
        Assert.AreEqual(1, firstAttempts);
        Assert.AreEqual(1, secondAttempts);
        Assert.HasCount(2, execution.Implementations);
        Assert.AreEqual(
            AutoUIScopedRetryDisposition.RecoveryUnavailable,
            execution.Implementations[0].Execution.Disposition);
        Assert.IsTrue(execution.Implementations[0].Execution.CanSwitchImplementation);
        Assert.AreEqual(AutoUIScopedRetryDisposition.Succeeded, execution.Execution.Disposition);
    }

    [TestMethod]
    public async Task UnknownImplementationOutcomeStopsBeforeTheNextCandidate()
    {
        var secondAttempts = 0;
        var execution = await AutoUIScopedRetryExecutor.ExecuteImplementationsAsync(
        [
            Implementation(
                "uncertain",
                ScopedScope(_ => Task.FromResult(
                    AutoUIScopedRetryAttemptResult<int>.Unknown(
                        new TimeoutException("dispatch result unknown"))))),
            Implementation(
                "next",
                ScopedScope(_ =>
                {
                    secondAttempts++;
                    return Task.FromResult(
                        AutoUIScopedRetryAttemptResult<int>.Success(42));
                }))
        ]);

        Assert.AreEqual(
            AutoUIScopedRetryDisposition.RecoveryUnavailable,
            execution.Execution.Disposition);
        Assert.HasCount(1, execution.Implementations);
        Assert.AreEqual(0, secondAttempts);
    }

    [TestMethod]
    public async Task ExplicitlyRejectedDispatchedImplementationCanSwitch()
    {
        var execution = await AutoUIScopedRetryExecutor.ExecuteImplementationsAsync(
        [
            Implementation(
                "rejected",
                ScopedScope(_ => Task.FromResult(
                    AutoUIScopedRetryAttemptResult<int>.Failure(
                        new InvalidOperationException("explicit rejection"),
                        actionDispatched: true,
                        postconditionNotReached: true))),
                automaticRetry: false),
            Implementation(
                "accepted",
                ScopedScope(_ => Task.FromResult(
                    AutoUIScopedRetryAttemptResult<int>.Success(7))))
        ]);

        Assert.AreEqual("accepted", execution.SuccessfulImplementation);
        Assert.IsTrue(execution.Implementations[0].Execution.CanSwitchImplementation);
        Assert.HasCount(2, execution.Implementations);
    }

    private static AutoUIScopedRetryScope<int> ScopedScope(
        Func<AutoUIScopedRetryContext, Task<AutoUIScopedRetryAttemptResult<int>>> execute,
        IReadOnlyList<AutoUIScopedRetryRoute>? routes = null) =>
        new(
            "scope",
            AutoUIRetryScopeKind.SingleStep,
            new("ready", _ => Task.FromResult(true)),
            _ => Task.FromResult(AutoUIScopedRetryObservation<int>.Incomplete()),
            execute,
            routes,
            AutomaticRetry: true);

    private static AutoUIScopedRetryRoute MatchingRecoveredRoute() =>
        new(
            "reset",
            _ => true,
            _ => Task.FromResult(AutoUIScopedRetryRecoveryResult.Recovered()));

    private static AutoUIScopedRetryImplementation<int> Implementation(
        string name,
        AutoUIScopedRetryScope<int> scope,
        bool automaticRetry = true) =>
        new(
            name,
            scope with { AutomaticRetry = automaticRetry },
            new(
                TimeSpan.FromSeconds(5),
                MinimumDelay: TimeSpan.Zero,
                MaximumDelay: TimeSpan.Zero));
}
