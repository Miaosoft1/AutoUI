namespace Miaosoft.AutoUI;

public enum AutoUIRetryScope
{
    None,
    Step,
    Flow
}

public enum AutoUIRetryDelayKind
{
    Fixed,
    Linear,
    Exponential
}

public enum AutoUIRetryDisposition
{
    Succeeded,
    Retryable,
    Failed,
    Unknown,
    Cancelled,
    NotDispatched
}

public sealed record AutoUIRetryPolicy(
    AutoUIRetryScope Scope = AutoUIRetryScope.Step,
    int Times = 3,
    TimeSpan? Delay = null,
    AutoUIRetryDelayKind DelayKind = AutoUIRetryDelayKind.Fixed,
    TimeSpan? MaximumDelay = null)
{
    public TimeSpan EffectiveDelay => Delay ?? TimeSpan.FromSeconds(3);

    public AutoUIRetryPolicy Validate()
    {
        if (Times < 0)
            throw new ArgumentOutOfRangeException(nameof(Times));
        if (EffectiveDelay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(Delay));
        if (MaximumDelay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(MaximumDelay));
        return this;
    }

    public TimeSpan DelayFor(int attempt)
    {
        var unitTicks = EffectiveDelay.Ticks;
        if (unitTicks == 0) return TimeSpan.Zero;
        var multiplier = DelayKind switch
        {
            AutoUIRetryDelayKind.Fixed => 1d,
            AutoUIRetryDelayKind.Linear => Math.Max(1, attempt),
            AutoUIRetryDelayKind.Exponential => Math.Pow(2, Math.Max(0, attempt - 1)),
            _ => throw new ArgumentOutOfRangeException(nameof(DelayKind))
        };
        var maximumTicks = (MaximumDelay ?? TimeSpan.MaxValue).Ticks;
        var ticks = Math.Min(
            unitTicks * multiplier,
            maximumTicks);
        return TimeSpan.FromTicks((long)ticks);
    }
}

public sealed record AutoUIRetryAttemptResult<T>(
    AutoUIRetryDisposition Disposition,
    T? Value = default,
    Exception? Error = null,
    bool ActionDispatched = false)
{
    public static AutoUIRetryAttemptResult<T> Success(T value) =>
        new(AutoUIRetryDisposition.Succeeded, value);

    public static AutoUIRetryAttemptResult<T> Retry(string message, bool actionDispatched = false) =>
        new(AutoUIRetryDisposition.Retryable, Error: new InvalidOperationException(message),
            ActionDispatched: actionDispatched);

    public static AutoUIRetryAttemptResult<T> Failure(Exception error, bool actionDispatched = false) =>
        new(AutoUIRetryDisposition.Failed, Error: error, ActionDispatched: actionDispatched);

    public static AutoUIRetryAttemptResult<T> Undetermined(
        Exception error, bool actionDispatched = true) =>
        new(AutoUIRetryDisposition.Unknown, Error: error, ActionDispatched: actionDispatched);
}

public sealed record AutoUIRetryExecution<T>(
    AutoUIRetryDisposition Disposition,
    T? Value,
    Exception? Error,
    int Attempts,
    bool ActionDispatched);

public static class AutoUIRetryExecutor
{
    public static async Task<AutoUIRetryExecution<T>> ExecuteAsync<T>(
        Func<int, CancellationToken, Task<AutoUIRetryAttemptResult<T>>> attempt,
        AutoUIRetryPolicy? policy = null,
        TimeProvider? clock = null,
        Func<AutoUIRetryExecution<T>, int, Task>? beforeRetry = null,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        policy = (policy ?? new()).Validate();
        clock ??= TimeProvider.System;
        var retries = policy.Scope == AutoUIRetryScope.None ? 0 : policy.Times;
        var dispatched = false;

        for (var number = 1; ; number++)
        {
            cancellation.ThrowIfCancellationRequested();
            var current = await attempt(number, cancellation).ConfigureAwait(false);
            ArgumentNullException.ThrowIfNull(current);
            dispatched |= current.ActionDispatched;
            var execution = new AutoUIRetryExecution<T>(
                current.Disposition, current.Value, current.Error, number, dispatched);

            if (current.Disposition is AutoUIRetryDisposition.Succeeded or
                AutoUIRetryDisposition.Failed or
                AutoUIRetryDisposition.Unknown or
                AutoUIRetryDisposition.Cancelled)
                return execution;

            if (number > retries ||
                (current.Disposition == AutoUIRetryDisposition.Retryable && dispatched) ||
                (current.Disposition == AutoUIRetryDisposition.NotDispatched && dispatched))
                return execution with { Disposition = current.Disposition == AutoUIRetryDisposition.NotDispatched
                    ? AutoUIRetryDisposition.NotDispatched
                    : AutoUIRetryDisposition.Failed };

            if (beforeRetry is not null)
                await beforeRetry(execution, number).ConfigureAwait(false);
            await Task.Delay(policy.DelayFor(number), clock, cancellation).ConfigureAwait(false);
        }
    }
}
