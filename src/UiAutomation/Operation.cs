using System.Runtime.CompilerServices;

namespace UiAutomation;

public sealed record RetryOptions(int Times = 3, int IntervalMs = 3000, int TimeoutMs = 30000)
{
    public RetryOptions Validate()
    {
        if (Times < 0 || IntervalMs < 0 || TimeoutMs <= 0)
            throw new ArgumentOutOfRangeException(nameof(RetryOptions), "Retry count/interval must be nonnegative and timeout positive.");
        return this;
    }
}

public enum FailureKind { Missing, Ambiguous, Unsupported, NotForeground, Unavailable, Failed, Timeout }
public sealed record Diagnostic(Guid OperationId, string Operation, string Target, FailureKind Kind,
    int Attempt, string Message, TimeSpan Elapsed);

public sealed class UiFailure(FailureKind kind, string message) : Exception(message)
{
    public FailureKind Kind { get; } = kind;
}

public sealed class OperationContext
{
    internal sealed class DispatchState { public bool Started; }
    private readonly long _started;
    internal DispatchState Dispatch { get; }
    internal OperationContext(AutomationRuntime runtime, CancellationToken cancellation, long started, int timeoutMs, DispatchState? dispatch = null)
    {
        Runtime = runtime;
        Cancellation = cancellation;
        _started = started;
        TimeoutMs = timeoutMs;
        Dispatch = dispatch ?? new();
    }
    public AutomationRuntime Runtime { get; }
    public CancellationToken Cancellation { get; }
    public int TimeoutMs { get; }
    public double RemainingMs => Math.Max(1, TimeoutMs - Runtime.Clock.GetElapsedTime(_started).TotalMilliseconds);
    public void ThrowIfCancellationRequested() => Cancellation.ThrowIfCancellationRequested();
    internal void MarkActionDispatched() { ThrowIfCancellationRequested(); Dispatch.Started = true; }
}

public sealed class Operation<T>
{
    private readonly object _gate = new();
    private readonly AutomationRuntime _runtime;
    private readonly string _name;
    private readonly string _target;
    private readonly Func<OperationContext, Task<T>> _execute;
    private readonly T _failureValue;
    private RetryOptions _options;
    private CancellationToken _cancellation;
    private Task<T>? _task;

    internal Operation(AutomationRuntime runtime, string name, string target,
        Func<OperationContext, Task<T>> execute, T failureValue)
    {
        _runtime = runtime;
        _name = name;
        _target = target;
        _execute = execute;
        _failureValue = failureValue;
        _options = runtime.Options;
    }

    public Operation<T> Retry(int times) => Configure(_options with { Times = times });
    public Operation<T> Interval(int milliseconds) => Configure(_options with { IntervalMs = milliseconds });
    public Operation<T> Timeout(int milliseconds) => Configure(_options with { TimeoutMs = milliseconds });
    public Operation<T> WithCancellation(CancellationToken token)
    {
        lock (_gate) { EnsureNotStarted(); _cancellation = token; }
        return this;
    }
    private Operation<T> Configure(RetryOptions options)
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
        var context = new OperationContext(_runtime, linked.Token, started,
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
            for (;; attempt++)
            {
                linked.Token.ThrowIfCancellationRequested();
                try
                {
                    var result = await _execute(context).ConfigureAwait(false);
                    linked.Token.ThrowIfCancellationRequested();
                    return result;
                }
                catch (UiFailure error) when (error.Kind == FailureKind.Missing && !context.Dispatch.Started && attempt <= _options.Times)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(_options.IntervalMs), _runtime.Clock, linked.Token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested &&
            !_cancellation.IsCancellationRequested && !_runtime.Cancellation.IsCancellationRequested)
        {
            Report(FailureKind.Timeout, "Operation deadline exceeded.");
            return _failureValue;
        }
        catch (UiFailure error)
        {
            Report(error.Kind, error.Message);
            return _failureValue;
        }
        finally { _runtime.CurrentOperation = outer; }

        void Report(FailureKind kind, string message) => _runtime.Report(new(id, _name, _target, kind,
            attempt, message, _runtime.Clock.GetElapsedTime(started)));
    }
}

public sealed class Operation
{
    private readonly Operation<bool> _inner;
    internal Operation(Operation<bool> inner) => _inner = inner;
    public Operation Retry(int times) { _inner.Retry(times); return this; }
    public Operation Interval(int milliseconds) { _inner.Interval(milliseconds); return this; }
    public Operation Timeout(int milliseconds) { _inner.Timeout(milliseconds); return this; }
    public Operation WithCancellation(CancellationToken token) { _inner.WithCancellation(token); return this; }
    public Task AsTask() => _inner.AsTask();
    public TaskAwaiter GetAwaiter() => AsTask().GetAwaiter();
}
