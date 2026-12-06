namespace Miaosoft.AutoUI;

public enum AutoUIRetryScopeKind
{
    SingleStep,
    Bundled
}

public enum AutoUIRecoveryState
{
    Recovered,
    Failed,
    Unavailable
}

public enum AutoUIScopedRetryDisposition
{
    Succeeded,
    Retry,
    Recover,
    Unknown,
    Failed,
    Cancelled,
    RecoveryUnavailable,
    RecoveryAmbiguous,
    RecoveryFailed,
    DeadlineExceeded,
    DispatchLimitExceeded,
    Aborted
}

public sealed record AutoUIScopedRetryWindow(
    TimeSpan TotalTimeout,
    DateTimeOffset? BusinessDeadline = null,
    int MaximumDispatches = 3,
    TimeSpan? VerificationTimeout = null,
    TimeSpan? MinimumDelay = null,
    TimeSpan? MaximumDelay = null,
    AutoUIRetryDelayKind DelayKind = AutoUIRetryDelayKind.Exponential)
{
    public TimeSpan EffectiveVerificationTimeout =>
        VerificationTimeout ?? TimeSpan.FromSeconds(5);
    public TimeSpan EffectiveMinimumDelay =>
        MinimumDelay ?? TimeSpan.FromMilliseconds(100);
    public TimeSpan EffectiveMaximumDelay =>
        MaximumDelay ?? TimeSpan.FromSeconds(5);

    public AutoUIScopedRetryWindow Validate()
    {
        if (TotalTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(TotalTimeout));
        if (MaximumDispatches < 0)
            throw new ArgumentOutOfRangeException(nameof(MaximumDispatches));
        if (EffectiveVerificationTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(VerificationTimeout));
        if (EffectiveMinimumDelay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(MinimumDelay));
        if (EffectiveMaximumDelay < EffectiveMinimumDelay)
            throw new ArgumentOutOfRangeException(
                nameof(MaximumDelay),
                "Maximum delay must not be shorter than minimum delay.");
        return this;
    }

    internal TimeSpan DelayFor(int retryNumber)
    {
        var unitTicks = (double)EffectiveMinimumDelay.Ticks;
        var factor = DelayKind switch
        {
            AutoUIRetryDelayKind.Fixed => 1d,
            AutoUIRetryDelayKind.Linear => Math.Max(1, retryNumber),
            AutoUIRetryDelayKind.Exponential => Math.Pow(2, Math.Max(0, retryNumber - 1)),
            _ => throw new ArgumentOutOfRangeException(nameof(DelayKind))
        };
        var ticks = Math.Min(unitTicks * factor, EffectiveMaximumDelay.Ticks);
        return TimeSpan.FromTicks((long)Math.Min(ticks, long.MaxValue));
    }
}

public sealed record AutoUIScopedRetryObservation<T>(bool IsComplete, T? Value = default)
{
    public static AutoUIScopedRetryObservation<T> Complete(T value) => new(true, value);
    public static AutoUIScopedRetryObservation<T> Incomplete() => new(false);
}

public sealed class AutoUIScopedRetryContext
{
    private readonly AutoUIScopedRetryWindow _window;
    private int _dispatches;

    internal AutoUIScopedRetryContext(
        AutoUIScopedRetryWindow window,
        TimeProvider clock,
        CancellationToken cancellation,
        DateTimeOffset deadline)
    {
        _window = window;
        Clock = clock;
        Cancellation = cancellation;
        Deadline = deadline;
    }

    public TimeProvider Clock { get; }
    public CancellationToken Cancellation { get; }
    public DateTimeOffset Deadline { get; }
    internal AutoUIScopedRetryWindow Window => _window;
    public int DispatchCount => _dispatches;
    public int AttemptNumber { get; internal set; }
    public int RecoveryNumber { get; internal set; }
    public TimeSpan Remaining => ClampToNonnegative(Deadline - Clock.GetUtcNow());

    public void ThrowIfCancellationRequested() => Cancellation.ThrowIfCancellationRequested();

    public void MarkActionDispatched()
    {
        ThrowIfCancellationRequested();
        if (_dispatches >= _window.MaximumDispatches)
            throw new AutoUIScopedRetryDispatchLimitException(
                $"The scoped retry dispatch limit ({_window.MaximumDispatches}) was reached.");
        _dispatches++;
    }

    internal void RecordReportedDispatch()
    {
        if (_dispatches >= _window.MaximumDispatches)
            throw new AutoUIScopedRetryDispatchLimitException(
                $"The scoped retry dispatch limit ({_window.MaximumDispatches}) was reached.");
        _dispatches++;
    }

    private static TimeSpan ClampToNonnegative(TimeSpan value) =>
        value > TimeSpan.Zero ? value : TimeSpan.Zero;
}

public sealed class AutoUIScopedRetryDispatchLimitException(string message) : Exception(message);

public sealed record AutoUIScopedRetryAttemptResult<T>(
    AutoUIScopedRetryDisposition Disposition,
    T? Value = default,
    Exception? Error = null,
    bool ActionDispatched = false,
    bool PostconditionNotReached = false)
{
    public static AutoUIScopedRetryAttemptResult<T> Success(T value) =>
        new(AutoUIScopedRetryDisposition.Succeeded, value);

    public static AutoUIScopedRetryAttemptResult<T> Retry(
        Exception error,
        bool actionDispatched = false,
        bool postconditionNotReached = false) =>
        new(
            AutoUIScopedRetryDisposition.Retry,
            Error: error,
            ActionDispatched: actionDispatched,
            PostconditionNotReached: postconditionNotReached);

    public static AutoUIScopedRetryAttemptResult<T> Recover(
        Exception error,
        bool actionDispatched = false,
        bool postconditionNotReached = false) =>
        new(
            AutoUIScopedRetryDisposition.Recover,
            Error: error,
            ActionDispatched: actionDispatched,
            PostconditionNotReached: postconditionNotReached);

    public static AutoUIScopedRetryAttemptResult<T> Unknown(
        Exception error,
        bool actionDispatched = true) =>
        new(AutoUIScopedRetryDisposition.Unknown, Error: error, ActionDispatched: actionDispatched);

    public static AutoUIScopedRetryAttemptResult<T> Failure(
        Exception error,
        bool actionDispatched = false,
        bool postconditionNotReached = false) =>
        new(
            AutoUIScopedRetryDisposition.Failed,
            Error: error,
            ActionDispatched: actionDispatched,
            PostconditionNotReached: postconditionNotReached);

    public static AutoUIScopedRetryAttemptResult<T> Abort(Exception error) =>
        new(AutoUIScopedRetryDisposition.Aborted, Error: error);
}

public sealed record AutoUIScopedRetryCheckpoint(
    string Name,
    Func<CancellationToken, Task<bool>> VerifyAsync);

public sealed record AutoUIScopedRetryFailureEvidence(
    Exception Error,
    AutoUIScopedRetryDisposition Disposition,
    bool ActionDispatched,
    bool PostconditionNotReached,
    int AttemptNumber,
    string Stage);

public sealed record AutoUIScopedRetryRecoveryResult(
    AutoUIRecoveryState State,
    Exception? Error = null,
    bool ActionDispatched = false)
{
    public static AutoUIScopedRetryRecoveryResult Recovered(
        bool actionDispatched = false) =>
        new(AutoUIRecoveryState.Recovered, ActionDispatched: actionDispatched);

    public static AutoUIScopedRetryRecoveryResult Failed(
        Exception error,
        bool actionDispatched = false) =>
        new(AutoUIRecoveryState.Failed, error, actionDispatched);

    public static AutoUIScopedRetryRecoveryResult Unavailable(string message) =>
        new(
            AutoUIRecoveryState.Unavailable,
            new InvalidOperationException(message));
}

public sealed record AutoUIScopedRetryRoute(
    string Name,
    Func<AutoUIScopedRetryFailureEvidence, bool> Matches,
    Func<AutoUIScopedRetryContext, Task<AutoUIScopedRetryRecoveryResult>> RecoverAsync);

public sealed record AutoUIScopedRetryScope<T>(
    string Name,
    AutoUIRetryScopeKind Kind,
    AutoUIScopedRetryCheckpoint Checkpoint,
    Func<CancellationToken, Task<AutoUIScopedRetryObservation<T>>> ObserveSuccessAsync,
    Func<AutoUIScopedRetryContext, Task<AutoUIScopedRetryAttemptResult<T>>> ExecuteAsync,
    IReadOnlyList<AutoUIScopedRetryRoute>? RecoveryRoutes = null,
    bool AutomaticRetry = false);

public sealed record AutoUIRecoveryDiagnostic(
    string Route,
    AutoUIRecoveryState State,
    bool CheckpointVerified,
    string Message,
    Exception? Error = null);

public sealed record AutoUIScopedRetryExecution<T>(
    AutoUIScopedRetryDisposition Disposition,
    T? Value,
    Exception? Error,
    int Attempts,
    int Dispatches,
    int Recoveries,
    TimeSpan Remaining,
    IReadOnlyList<AutoUIRecoveryDiagnostic> RecoveryDiagnostics,
    bool CanSwitchImplementation = false);

public sealed record AutoUIScopedRetryImplementation<T>(
    string Name,
    AutoUIScopedRetryScope<T> Scope,
    AutoUIScopedRetryWindow Window);

public sealed record AutoUIScopedRetryImplementationResult<T>(
    string Name,
    AutoUIScopedRetryExecution<T> Execution,
    TimeSpan Elapsed);

public sealed record AutoUIScopedRetryImplementationsExecution<T>(
    string? SuccessfulImplementation,
    AutoUIScopedRetryExecution<T> Execution,
    IReadOnlyList<AutoUIScopedRetryImplementationResult<T>> Implementations);

public static class AutoUIScopedRetryExecutor
{
    public static async Task<AutoUIScopedRetryImplementationsExecution<T>>
        ExecuteImplementationsAsync<T>(
            IReadOnlyList<AutoUIScopedRetryImplementation<T>> implementations,
            TimeProvider? clock = null,
            CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(implementations);
        if (implementations.Count == 0)
            throw new ArgumentException(
                "At least one implementation is required.",
                nameof(implementations));

        clock ??= TimeProvider.System;
        var names = new HashSet<string>(StringComparer.Ordinal);
        var firstDeadline = true;
        DateTimeOffset? businessDeadline = null;
        foreach (var implementation in implementations)
        {
            ArgumentNullException.ThrowIfNull(implementation);
            ArgumentException.ThrowIfNullOrWhiteSpace(implementation.Name);
            ArgumentNullException.ThrowIfNull(implementation.Scope);
            ArgumentNullException.ThrowIfNull(implementation.Window);
            implementation.Window.Validate();
            if (!names.Add(implementation.Name))
                throw new ArgumentException(
                    $"Implementation name '{implementation.Name}' is duplicated.",
                    nameof(implementations));
            if (firstDeadline)
            {
                businessDeadline = implementation.Window.BusinessDeadline;
                firstDeadline = false;
            }
            else if (businessDeadline != implementation.Window.BusinessDeadline)
                throw new ArgumentException(
                    "All implementation windows must share the same business deadline.",
                    nameof(implementations));
        }

        var results = new List<AutoUIScopedRetryImplementationResult<T>>(
            implementations.Count);
        AutoUIScopedRetryExecution<T>? lastExecution = null;
        string? successfulImplementation = null;
        foreach (var implementation in implementations)
        {
            var now = clock.GetUtcNow();
            if (cancellation.IsCancellationRequested)
            {
                lastExecution = new(
                    AutoUIScopedRetryDisposition.Cancelled,
                    default,
                    new OperationCanceledException(cancellation),
                    0,
                    0,
                    0,
                    businessDeadline is { } cancelledDeadline
                        ? ClampToNonnegative(cancelledDeadline - now)
                        : TimeSpan.Zero,
                    []);
                break;
            }
            if (businessDeadline is { } deadline && now >= deadline)
                break;

            var started = now;
            var execution = await ExecuteAsync(
                    implementation.Scope,
                    implementation.Window,
                    clock,
                    cancellation)
                .ConfigureAwait(false);
            results.Add(new(
                implementation.Name,
                execution,
                ClampToNonnegative(clock.GetUtcNow() - started)));
            lastExecution = execution;

            if (execution.Disposition == AutoUIScopedRetryDisposition.Succeeded)
            {
                successfulImplementation = implementation.Name;
                break;
            }
            if (!execution.CanSwitchImplementation)
                break;
        }

        if (lastExecution is null)
        {
            var now = clock.GetUtcNow();
            lastExecution = new(
                cancellation.IsCancellationRequested
                    ? AutoUIScopedRetryDisposition.Cancelled
                    : AutoUIScopedRetryDisposition.DeadlineExceeded,
                default,
                cancellation.IsCancellationRequested
                    ? new OperationCanceledException(cancellation)
                    : null,
                0,
                0,
                0,
                businessDeadline is { } deadline
                    ? ClampToNonnegative(deadline - now)
                    : TimeSpan.Zero,
                []);
        }

        return new(
            successfulImplementation,
            lastExecution,
            results);
    }

    public static async Task<AutoUIScopedRetryExecution<T>> ExecuteAsync<T>(
        AutoUIScopedRetryScope<T> scope,
        AutoUIScopedRetryWindow? window = null,
        TimeProvider? clock = null,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope.Name);
        ArgumentNullException.ThrowIfNull(scope.Checkpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope.Checkpoint.Name);
        ArgumentNullException.ThrowIfNull(scope.Checkpoint.VerifyAsync);
        ArgumentNullException.ThrowIfNull(scope.ObserveSuccessAsync);
        ArgumentNullException.ThrowIfNull(scope.ExecuteAsync);
        window = (window ?? new(TimeSpan.FromSeconds(30))).Validate();
        clock ??= TimeProvider.System;
        var started = clock.GetUtcNow();
        var deadline = started.Add(window.TotalTimeout);
        if (window.BusinessDeadline is { } businessDeadline && businessDeadline < deadline)
            deadline = businessDeadline;
        var remaining = ClampToNonnegative(deadline - started);
        var diagnostics = new List<AutoUIRecoveryDiagnostic>();
        if (cancellation.IsCancellationRequested)
            return new(
                AutoUIScopedRetryDisposition.Cancelled,
                default,
                new OperationCanceledException(cancellation),
                0,
                0,
                0,
                remaining,
                []);
        if (remaining == TimeSpan.Zero)
            return new(
                AutoUIScopedRetryDisposition.DeadlineExceeded,
                default,
                null,
                0,
                0,
                0,
                remaining,
                []);

        using var deadlineCancellation = new CancellationTokenSource(remaining, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellation,
            deadlineCancellation.Token);
        var context = new AutoUIScopedRetryContext(window, clock, linked.Token, deadline);
        var routes = scope.RecoveryRoutes ?? [];
        Exception? originalError = null;
        var canSwitchImplementation = false;
        try
        {
            var success = await VerifyAsync(
                scope.ObserveSuccessAsync,
                window,
                clock,
                linked.Token).ConfigureAwait(false);
            if (success.Error is not null)
            {
                originalError = success.Error;
                if (!scope.AutomaticRetry)
                    return Execution(
                        AutoUIScopedRetryDisposition.Unknown,
                        default,
                        originalError);
                var failure = new AutoUIScopedRetryFailureEvidence(
                    success.Error,
                    AutoUIScopedRetryDisposition.Unknown,
                    false,
                    false,
                    0,
                    "SuccessObservation");
                var recovery = await RecoverAsync(scope, routes, failure, context, diagnostics)
                    .ConfigureAwait(false);
                if (recovery != AutoUIRecoveryOutcome.Recovered)
                    return RecoveryExecution(
                        recovery,
                        success.Error,
                        canSwitchImplementation: false);
                return await ObserveOnlyAsync(success.Error).ConfigureAwait(false);
            }
            if (success.Value is { IsComplete: true })
                return Execution(
                    AutoUIScopedRetryDisposition.Succeeded,
                    success.Value.Value,
                    null);

            var checkpoint = await VerifyCheckpointAsync(scope.Checkpoint, window, clock, linked.Token)
                .ConfigureAwait(false);
            if (!checkpoint.Succeeded)
            {
                var error = checkpoint.Error ?? new InvalidOperationException(
                    $"Checkpoint '{scope.Checkpoint.Name}' was not verified.");
                originalError = error;
                if (!scope.AutomaticRetry)
                    return Execution(
                        checkpoint.Error is null
                            ? AutoUIScopedRetryDisposition.Failed
                            : AutoUIScopedRetryDisposition.Unknown,
                        default,
                        originalError,
                        canSwitchImplementation: checkpoint.Error is null);
                var checkpointDispatches = context.DispatchCount;
                var recovery = await RecoverAsync(
                    scope,
                    routes,
                    new(
                        error,
                        AutoUIScopedRetryDisposition.Recover,
                        false,
                        false,
                        0,
                        "Checkpoint"),
                    context,
                    diagnostics).ConfigureAwait(false);
                if (recovery != AutoUIRecoveryOutcome.Recovered)
                    return RecoveryExecution(
                        recovery,
                        error,
                        canSwitchImplementation: checkpoint.Error is null &&
                            context.DispatchCount == checkpointDispatches);
                success = await VerifyAsync(
                    scope.ObserveSuccessAsync,
                    window,
                    clock,
                    linked.Token).ConfigureAwait(false);
                if (success.Error is null && success.Value is { IsComplete: true })
                    return Execution(
                        AutoUIScopedRetryDisposition.Succeeded,
                        success.Value.Value,
                        null);
                if (success.Error is not null)
                    return Execution(
                        AutoUIScopedRetryDisposition.Unknown,
                        default,
                        originalError);
                if (context.DispatchCount >= window.MaximumDispatches)
                    return Execution(
                        AutoUIScopedRetryDisposition.DispatchLimitExceeded,
                        default,
                        originalError,
                        canSwitchImplementation);
            }

            while (true)
            {
                linked.Token.ThrowIfCancellationRequested();
                context.AttemptNumber++;
                var beforeDispatches = context.DispatchCount;
                AutoUIScopedRetryAttemptResult<T> result;
                try
                {
                    result = await scope.ExecuteAsync(context).ConfigureAwait(false)
                        ?? throw new InvalidOperationException("A scoped attempt returned no result.");
                }
                catch (AutoUIScopedRetryDispatchLimitException error)
                {
                    originalError ??= error;
                    return Execution(
                        AutoUIScopedRetryDisposition.DispatchLimitExceeded,
                        default,
                        originalError,
                        canSwitchImplementation);
                }
                catch (OperationCanceledException error) when (cancellation.IsCancellationRequested)
                {
                    return Execution(
                        AutoUIScopedRetryDisposition.Cancelled,
                        default,
                        originalError ?? error);
                }
                catch (OperationCanceledException error)
                {
                    originalError ??= error;
                    return Execution(
                        AutoUIScopedRetryDisposition.DeadlineExceeded,
                        default,
                        originalError,
                        canSwitchImplementation);
                }
                catch (Exception error)
                {
                    return Execution(
                        AutoUIScopedRetryDisposition.Failed,
                        default,
                        originalError ?? error,
                        canSwitchImplementation: context.DispatchCount == 0);
                }

                if (result.ActionDispatched && context.DispatchCount == beforeDispatches)
                {
                    try
                    {
                        context.RecordReportedDispatch();
                    }
                    catch (AutoUIScopedRetryDispatchLimitException error)
                    {
                        originalError ??= error;
                        return Execution(
                            AutoUIScopedRetryDisposition.DispatchLimitExceeded,
                            default,
                            originalError);
                    }
                }
                originalError ??= result.Error;
                if (result.Disposition == AutoUIScopedRetryDisposition.Succeeded)
                    return Execution(
                        AutoUIScopedRetryDisposition.Succeeded,
                        result.Value,
                        null);
                if (result.Disposition == AutoUIScopedRetryDisposition.Aborted)
                    return Execution(
                        AutoUIScopedRetryDisposition.Aborted,
                        default,
                        result.Error ?? originalError);
                if (result.Disposition is AutoUIScopedRetryDisposition.Failed or
                    AutoUIScopedRetryDisposition.Cancelled)
                {
                    var failedAttemptDispatched = result.ActionDispatched ||
                        context.DispatchCount > beforeDispatches;
                    return Execution(
                        result.Disposition,
                        default,
                        originalError,
                        canSwitchImplementation: result.Disposition ==
                                AutoUIScopedRetryDisposition.Failed &&
                            (!failedAttemptDispatched || result.PostconditionNotReached));
                }
                if (result.Disposition is not (
                    AutoUIScopedRetryDisposition.Retry or
                    AutoUIScopedRetryDisposition.Recover or
                    AutoUIScopedRetryDisposition.Unknown))
                    return Execution(AutoUIScopedRetryDisposition.Failed, default, originalError);

                var attemptError = originalError ?? new InvalidOperationException(
                    $"Scope '{scope.Name}' did not complete its verified postcondition.");
                originalError = attemptError;
                success = await VerifyAsync(
                    scope.ObserveSuccessAsync,
                    window,
                    clock,
                    linked.Token).ConfigureAwait(false);
                if (success.Error is null && success.Value is { IsComplete: true })
                    return Execution(
                        AutoUIScopedRetryDisposition.Succeeded,
                        success.Value.Value,
                        null);
                if (success.Error is not null)
                    return Execution(
                        AutoUIScopedRetryDisposition.Unknown,
                        default,
                        originalError ?? success.Error);

                var dispatched = result.ActionDispatched ||
                    context.DispatchCount > beforeDispatches;
                canSwitchImplementation =
                    result.Disposition != AutoUIScopedRetryDisposition.Unknown &&
                    (!dispatched || result.PostconditionNotReached);
                if (!scope.AutomaticRetry)
                    return Execution(
                        result.Disposition == AutoUIScopedRetryDisposition.Unknown
                            ? AutoUIScopedRetryDisposition.Unknown
                            : AutoUIScopedRetryDisposition.Failed,
                        default,
                        originalError,
                        canSwitchImplementation);
                if (!dispatched &&
                    result.Disposition is AutoUIScopedRetryDisposition.Retry or
                        AutoUIScopedRetryDisposition.Recover)
                {
                    var currentCheckpoint = await VerifyCheckpointAsync(
                        scope.Checkpoint,
                        window,
                        clock,
                        linked.Token).ConfigureAwait(false);
                    if (currentCheckpoint.Succeeded)
                    {
                        if (context.DispatchCount >= window.MaximumDispatches)
                            return Execution(
                                AutoUIScopedRetryDisposition.DispatchLimitExceeded,
                                default,
                                originalError,
                                canSwitchImplementation);
                        await DelayAsync(context, context.AttemptNumber).ConfigureAwait(false);
                        continue;
                    }
                }

                if (context.DispatchCount >= window.MaximumDispatches)
                    return Execution(
                        AutoUIScopedRetryDisposition.DispatchLimitExceeded,
                        default,
                        originalError);

                var replayIsExplicitlySafe = !dispatched || result.PostconditionNotReached;
                var evidence = new AutoUIScopedRetryFailureEvidence(
                    originalError,
                    result.Disposition,
                    dispatched,
                    result.PostconditionNotReached,
                    context.AttemptNumber,
                    "Attempt");
                var dispatchesBeforeRecovery = context.DispatchCount;
                var recovery = await RecoverAsync(scope, routes, evidence, context, diagnostics)
                    .ConfigureAwait(false);
                if (recovery != AutoUIRecoveryOutcome.Recovered)
                    return RecoveryExecution(
                        recovery,
                        originalError,
                        canSwitchImplementation &&
                            context.DispatchCount == dispatchesBeforeRecovery);

                success = await VerifyAsync(
                    scope.ObserveSuccessAsync,
                    window,
                    clock,
                    linked.Token).ConfigureAwait(false);
                if (success.Error is null && success.Value is { IsComplete: true })
                    return Execution(
                        AutoUIScopedRetryDisposition.Succeeded,
                        success.Value.Value,
                        null);
                if (success.Error is not null)
                    return Execution(
                        AutoUIScopedRetryDisposition.Unknown,
                        default,
                        originalError);
                if (context.DispatchCount != dispatchesBeforeRecovery)
                    canSwitchImplementation = false;
                if (result.Disposition == AutoUIScopedRetryDisposition.Unknown ||
                    !replayIsExplicitlySafe ||
                    context.DispatchCount >= window.MaximumDispatches)
                {
                    return Execution(
                        !replayIsExplicitlySafe ||
                        result.Disposition == AutoUIScopedRetryDisposition.Unknown
                            ? AutoUIScopedRetryDisposition.Unknown
                            : AutoUIScopedRetryDisposition.DispatchLimitExceeded,
                        default,
                        originalError,
                        canSwitchImplementation);
                }
            }
        }
        catch (OperationCanceledException error) when (cancellation.IsCancellationRequested)
        {
            return Execution(
                AutoUIScopedRetryDisposition.Cancelled,
                default,
                originalError ?? error,
                canSwitchImplementation: false);
        }
        catch (OperationCanceledException error)
        {
            return Execution(
                AutoUIScopedRetryDisposition.DeadlineExceeded,
                default,
                originalError ?? error,
                canSwitchImplementation);
        }

        async Task<AutoUIScopedRetryExecution<T>> ObserveOnlyAsync(Exception unknownError)
        {
            var observation = await VerifyAsync(
                scope.ObserveSuccessAsync,
                window,
                clock,
                linked.Token).ConfigureAwait(false);
            return observation.Error is null &&
                observation.Value is { IsComplete: true }
                ? Execution(
                    AutoUIScopedRetryDisposition.Succeeded,
                    observation.Value.Value,
                    null)
                : Execution(
                    AutoUIScopedRetryDisposition.Unknown,
                    default,
                    observation.Error ?? unknownError);
        }

        AutoUIScopedRetryExecution<T> RecoveryExecution(
            AutoUIRecoveryOutcome recovery,
            Exception? error,
            bool canSwitchImplementation = false) =>
            Execution(
                recovery switch
                {
                    AutoUIRecoveryOutcome.Unavailable =>
                        AutoUIScopedRetryDisposition.RecoveryUnavailable,
                    AutoUIRecoveryOutcome.Ambiguous =>
                        AutoUIScopedRetryDisposition.RecoveryAmbiguous,
                    AutoUIRecoveryOutcome.Failed =>
                        AutoUIScopedRetryDisposition.RecoveryFailed,
                    AutoUIRecoveryOutcome.Recovered =>
                        AutoUIScopedRetryDisposition.Unknown,
                    _ => AutoUIScopedRetryDisposition.RecoveryFailed
                },
                default,
                error,
                canSwitchImplementation);

        AutoUIScopedRetryExecution<T> Execution(
            AutoUIScopedRetryDisposition disposition,
            T? value,
            Exception? error,
            bool canSwitchImplementation = false) =>
            new(
                disposition,
                value,
                error,
                context.AttemptNumber,
                context.DispatchCount,
                context.RecoveryNumber,
                ClampToNonnegative(deadline - clock.GetUtcNow()),
                [.. diagnostics],
                canSwitchImplementation);
    }

    private static async Task<AutoUIRecoveryOutcome> RecoverAsync<T>(
        AutoUIScopedRetryScope<T> scope,
        IReadOnlyList<AutoUIScopedRetryRoute> routes,
        AutoUIScopedRetryFailureEvidence evidence,
        AutoUIScopedRetryContext context,
        List<AutoUIRecoveryDiagnostic> diagnostics)
    {
        if (!scope.AutomaticRetry)
        {
            diagnostics.Add(new(
                string.Empty,
                AutoUIRecoveryState.Unavailable,
                false,
                "Automatic retry was not requested."));
            return AutoUIRecoveryOutcome.Unavailable;
        }

        AutoUIScopedRetryRoute[] matches;
        try
        {
            matches = routes.Where(route =>
            {
                ArgumentNullException.ThrowIfNull(route);
                ArgumentException.ThrowIfNullOrWhiteSpace(route.Name);
                ArgumentNullException.ThrowIfNull(route.Matches);
                ArgumentNullException.ThrowIfNull(route.RecoverAsync);
                return route.Matches(evidence);
            }).ToArray();
        }
        catch (Exception error)
        {
            diagnostics.Add(new(
                string.Empty,
                AutoUIRecoveryState.Failed,
                false,
                "Recovery route matching failed.",
                error));
            return AutoUIRecoveryOutcome.Failed;
        }

        if (matches.Length == 0)
        {
            diagnostics.Add(new(
                string.Empty,
                AutoUIRecoveryState.Unavailable,
                false,
                "No recovery route matched the failure evidence."));
            return AutoUIRecoveryOutcome.Unavailable;
        }
        if (matches.Length > 1)
        {
            diagnostics.Add(new(
                string.Empty,
                AutoUIRecoveryState.Failed,
                false,
                $"Recovery route matching was ambiguous ({matches.Length} routes)."));
            return AutoUIRecoveryOutcome.Ambiguous;
        }

        var route = matches[0];
        context.RecoveryNumber++;
        await DelayAsync(context, context.RecoveryNumber).ConfigureAwait(false);
        var beforeDispatches = context.DispatchCount;
        AutoUIScopedRetryRecoveryResult result;
        try
        {
            result = await route.RecoverAsync(context).ConfigureAwait(false)
                ?? throw new InvalidOperationException("A recovery route returned no result.");
            if (result.ActionDispatched && context.DispatchCount == beforeDispatches)
                context.RecordReportedDispatch();
        }
        catch (AutoUIScopedRetryDispatchLimitException error)
        {
            diagnostics.Add(new(
                route.Name,
                AutoUIRecoveryState.Failed,
                false,
                "Recovery could not dispatch within the shared budget.",
                error));
            return AutoUIRecoveryOutcome.Failed;
        }
        catch (OperationCanceledException error)
        {
            diagnostics.Add(new(
                route.Name,
                AutoUIRecoveryState.Failed,
                false,
                "Recovery was interrupted.",
                error));
            throw;
        }
        catch (Exception error)
        {
            diagnostics.Add(new(
                route.Name,
                AutoUIRecoveryState.Failed,
                false,
                "Recovery failed.",
                error));
            return AutoUIRecoveryOutcome.Failed;
        }

        if (result.State != AutoUIRecoveryState.Recovered)
        {
            diagnostics.Add(new(
                route.Name,
                result.State,
                false,
                result.State == AutoUIRecoveryState.Unavailable
                    ? "The matched recovery route is unavailable."
                    : "The matched recovery route failed.",
                result.Error));
            return result.State == AutoUIRecoveryState.Unavailable
                ? AutoUIRecoveryOutcome.Unavailable
                : AutoUIRecoveryOutcome.Failed;
        }

        var checkpoint = await VerifyCheckpointAsync(
            scope.Checkpoint,
            context.Window,
            context.Clock,
            context.Cancellation).ConfigureAwait(false);
        diagnostics.Add(new(
            route.Name,
            checkpoint.Succeeded
                ? AutoUIRecoveryState.Recovered
                : AutoUIRecoveryState.Failed,
            checkpoint.Succeeded,
            checkpoint.Succeeded
                ? $"Checkpoint '{scope.Checkpoint.Name}' was recovered and verified."
                : $"Checkpoint '{scope.Checkpoint.Name}' was not verified after recovery.",
            checkpoint.Error));
        return checkpoint.Succeeded
            ? AutoUIRecoveryOutcome.Recovered
            : AutoUIRecoveryOutcome.Failed;
    }

    private static async Task DelayAsync(
        AutoUIScopedRetryContext context,
        int recoveryNumber)
    {
        var window = context.Window;
        var delay = window.DelayFor(recoveryNumber);
        if (delay > context.Remaining)
            delay = context.Remaining;
        if (delay > TimeSpan.Zero)
            await Task.Delay(delay, context.Clock, context.Cancellation).ConfigureAwait(false);
        context.ThrowIfCancellationRequested();
    }

    private static async Task<Verification<T>> VerifyAsync<T>(
        Func<CancellationToken, Task<T>> verifyAsync,
        AutoUIScopedRetryWindow window,
        TimeProvider clock,
        CancellationToken cancellation)
    {
        try
        {
            using var verification = new CancellationTokenSource(
                window.EffectiveVerificationTimeout,
                clock);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellation,
                verification.Token);
            var result = await verifyAsync(linked.Token)
                .WaitAsync(window.EffectiveVerificationTimeout, clock, cancellation)
                .ConfigureAwait(false);
            return new(result, null);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw;
        }
        catch (TimeoutException error)
        {
            return new(default, error);
        }
        catch (OperationCanceledException error)
        {
            return new(default, new TimeoutException(
                $"Verification exceeded {window.EffectiveVerificationTimeout}.",
                error));
        }
        catch (Exception error)
        {
            return new(default, error);
        }
    }

    private static async Task<CheckpointVerification> VerifyCheckpointAsync(
        AutoUIScopedRetryCheckpoint checkpoint,
        AutoUIScopedRetryWindow window,
        TimeProvider clock,
        CancellationToken cancellation)
    {
        var verification = await VerifyAsync(
            async context => await checkpoint.VerifyAsync(context).ConfigureAwait(false),
            window,
            clock,
            cancellation).ConfigureAwait(false);
        return new(verification.Value, verification.Error);
    }

    private static TimeSpan ClampToNonnegative(TimeSpan value) =>
        value > TimeSpan.Zero ? value : TimeSpan.Zero;

    private sealed record Verification<T>(T? Value, Exception? Error);
    private sealed record CheckpointVerification(bool Succeeded, Exception? Error);
    private enum AutoUIRecoveryOutcome
    {
        Recovered,
        Failed,
        Unavailable,
        Ambiguous
    }
}
