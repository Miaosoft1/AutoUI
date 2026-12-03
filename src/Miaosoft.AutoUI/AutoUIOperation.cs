using System.Runtime.CompilerServices;

namespace Miaosoft.AutoUI;

public sealed record AutoUIRetryOptions(
    int Times = 3,
    int IntervalMs = 3000,
    int TimeoutMs = 30000,
    AutoUIRetryDelayKind DelayKind = AutoUIRetryDelayKind.Fixed,
    int MaximumDelayMs = 30000)
{
    public AutoUIRetryOptions Validate()
    {
        if (Times < 0 || IntervalMs < 0 || TimeoutMs <= 0 || MaximumDelayMs < 0)
            throw new ArgumentOutOfRangeException(nameof(AutoUIRetryOptions), "Retry count/interval must be nonnegative and timeout positive.");
        return this;
    }

    internal AutoUIRetryPolicy ToPolicy() => new(
        Times == 0 ? AutoUIRetryScope.None : AutoUIRetryScope.Step,
        Times,
        TimeSpan.FromMilliseconds(IntervalMs),
        DelayKind,
        TimeSpan.FromMilliseconds(MaximumDelayMs));
}

public enum FailureKind { Missing, Ambiguous, Unsupported, NotForeground, Unavailable, Failed, Timeout }
public sealed record AutoUIDiagnostic(Guid OperationId, string Operation, string Target, FailureKind Kind,
    int Attempt, string Message, TimeSpan Elapsed);

public sealed class AutoUIFailure(FailureKind kind, string message) : Exception(message)
{
    public FailureKind Kind { get; } = kind;
}

public sealed class AutoUIOperationContext
{
    internal sealed class AutoUIDispatchState { public bool Started; }
    private readonly long _started;
    internal AutoUIDispatchState Dispatch { get; }
    internal AutoUIOperationContext(AutoUIRuntime runtime, CancellationToken cancellation, long started, int timeoutMs, AutoUIDispatchState? dispatch = null)
    {
        Runtime = runtime;
        Cancellation = cancellation;
        _started = started;
        TimeoutMs = timeoutMs;
        Dispatch = dispatch ?? new();
    }
    public AutoUIRuntime Runtime { get; }
    public CancellationToken Cancellation { get; }
    public int TimeoutMs { get; }
    public double RemainingMs => Math.Max(1, TimeoutMs - Runtime.Clock.GetElapsedTime(_started).TotalMilliseconds);
    public void ThrowIfCancellationRequested() => Cancellation.ThrowIfCancellationRequested();
    internal void MarkActionDispatched() { ThrowIfCancellationRequested(); Dispatch.Started = true; }
}

public sealed class AutoUIOperation<T>
{
    private readonly object _gate = new();
    private readonly AutoUIRuntime _runtime;
    private readonly string _name;
    private readonly string _target;
    private readonly Func<AutoUIOperationContext, Task<T>> _execute;
    private readonly T _failureValue;
    private AutoUIRetryOptions _options;
    private CancellationToken _cancellation;
    private Task<T>? _task;

    internal AutoUIOperation(AutoUIRuntime runtime, string name, string target,
        Func<AutoUIOperationContext, Task<T>> execute, T failureValue)
    {
        _runtime = runtime;
        _name = name;
        _target = target;
        _execute = execute;
        _failureValue = failureValue;
        _options = runtime.Options;
    }

    public AutoUIOperation<T> Retry(int times) => Configure(_options with { Times = times });
    public AutoUIOperation<T> Interval(int milliseconds) => Configure(_options with { IntervalMs = milliseconds });
    public AutoUIOperation<T> Timeout(int milliseconds) => Configure(_options with { TimeoutMs = milliseconds });
    public AutoUIOperation<T> WithCancellation(CancellationToken token)
    {
        lock (_gate) { EnsureNotStarted(); _cancellation = token; }
        return this;
    }
    private AutoUIOperation<T> Configure(AutoUIRetryOptions options)
    {
        options.Validate();
        lock (_gate) { EnsureNotStarted(); _options = options; }
        return this;
    }
    private void EnsureNotStarted()
    {
        if (_task is not null) throw new InvalidOperationException("Configure an operation before awaiting it.");
    }
    public Task<T> AsTask() { lock (_gate) return _task ??= Execute(); }
    public TaskAwaiter<T> GetAwaiter() => AsTask().GetAwaiter();

    private async Task<T> Execute()
    {
        _runtime.ThrowIfDisposed();
        var started = _runtime.Clock.GetTimestamp();
        var id = Guid.NewGuid();
        var outer = _runtime.CurrentOperation;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(_options.TimeoutMs), _runtime.Clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            _cancellation, _runtime.Cancellation, timeout.Token, outer?.Cancellation ?? default);
        var context = new AutoUIOperationContext(_runtime, linked.Token, started,
            outer is null ? _options.TimeoutMs : Math.Max(1, (int)Math.Min(_options.TimeoutMs, outer.RemainingMs)), outer?.Dispatch);
        // Nested operations share the outer budget and propagate failures to its boundary.
        if (outer is not null)
        {
            linked.Token.ThrowIfCancellationRequested();
            _runtime.CurrentOperation = context;
            try { return await _execute(context).ConfigureAwait(false); }
            finally { _runtime.CurrentOperation = outer; }
        }
        _runtime.CurrentOperation = context;
        var attempt = 1;
        try
        {
            var execution = await AutoUIRetryExecutor.ExecuteAsync<T>(
                async (number, retryCancellation) =>
                {
                    attempt = number;
                    retryCancellation.ThrowIfCancellationRequested();
                    try
                    {
                        var result = await _execute(context).ConfigureAwait(false);
                        retryCancellation.ThrowIfCancellationRequested();
                        return AutoUIRetryAttemptResult<T>.Success(result);
                    }
                    catch (AutoUIFailure error) when (
                        error.Kind == FailureKind.Missing && !context.Dispatch.Started)
                    {
                        return AutoUIRetryAttemptResult<T>.Retry(
                            error.Message, context.Dispatch.Started);
                    }
                    catch (AutoUIFailure error)
                    {
                        return AutoUIRetryAttemptResult<T>.Failure(
                            error, context.Dispatch.Started);
                    }
                },
                _options.ToPolicy(),
                _runtime.Clock,
                cancellation: linked.Token).ConfigureAwait(false);
            if (execution.Disposition == AutoUIRetryDisposition.Succeeded)
            {
                return execution.Value!;
            }
            if (execution.Error is AutoUIFailure failure)
                throw failure;
            throw new AutoUIFailure(FailureKind.Missing,
                execution.Error?.Message ?? "Target was not found.");
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested &&
            !_cancellation.IsCancellationRequested && !_runtime.Cancellation.IsCancellationRequested)
        {
            Report(FailureKind.Timeout, "Operation deadline exceeded.");
            return _failureValue;
        }
        catch (AutoUIFailure error)
        {
            Report(error.Kind, error.Message);
            return _failureValue;
        }
        finally { _runtime.CurrentOperation = outer; }

        void Report(FailureKind kind, string message) => _runtime.Report(new(id, _name, _target, kind,
            attempt, message, _runtime.Clock.GetElapsedTime(started)));
    }
}

public sealed class AutoUIOperation
{
    private readonly AutoUIOperation<bool> _inner;
    internal AutoUIOperation(AutoUIOperation<bool> inner) => _inner = inner;
    public AutoUIOperation Retry(int times) { _inner.Retry(times); return this; }
    public AutoUIOperation Interval(int milliseconds) { _inner.Interval(milliseconds); return this; }
    public AutoUIOperation Timeout(int milliseconds) { _inner.Timeout(milliseconds); return this; }
    public AutoUIOperation WithCancellation(CancellationToken token) { _inner.WithCancellation(token); return this; }
    public Task AsTask() => _inner.AsTask();
    public TaskAwaiter GetAwaiter() => AsTask().GetAwaiter();
}
