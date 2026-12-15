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
public enum AutoUIDispatchState { NotDispatched, Dispatched, Unknown }
public sealed record AutoUIActionReceipt(
    AutoUIDispatchState DispatchState,
    bool Succeeded,
    FailureKind? FailureKind = null,
    string? Diagnostic = null);
public sealed record AutoUIDiagnostic(Guid OperationId, string Operation, string Target, FailureKind Kind,
    int Attempt, string Message, TimeSpan Elapsed);

public sealed record AutoUIOperationDiagnostic(
    Guid OperationId,
    string Operation,
    string Target,
    int Attempt,
    bool Succeeded,
    AutoUIDispatchState DispatchState,
    FailureKind? FailureKind,
    TimeSpan Elapsed,
    AutoUIControl? Source)
{
    public bool ActionDispatched => DispatchState is not AutoUIDispatchState.NotDispatched;
}

public sealed class AutoUIFailure(FailureKind kind, string message) : Exception(message)
{
    public FailureKind Kind { get; } = kind;
}

public sealed class AutoUIOperationContext
{
    internal sealed class AutoUIDispatchTracker
    {
        private int _state = (int)AutoUIDispatchState.NotDispatched;
        public AutoUIDispatchState State => (AutoUIDispatchState)Volatile.Read(ref _state);
        public void Begin() => Volatile.Write(ref _state, (int)AutoUIDispatchState.Unknown);
        public void Confirm() => Volatile.Write(ref _state, (int)AutoUIDispatchState.Dispatched);
    }
    private readonly long _started;
    internal AutoUIDispatchTracker Dispatch { get; }
    internal AutoUIOperationContext(AutoUIRuntime runtime, CancellationToken cancellation, long started, int timeoutMs, AutoUIDispatchTracker? dispatch = null)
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
    public AutoUIDispatchState DispatchState => Dispatch.State;
    public void ThrowIfCancellationRequested() => Cancellation.ThrowIfCancellationRequested();
    public void BeginActionDispatch()
    {
        ThrowIfCancellationRequested();
        Dispatch.Begin();
    }
    public void MarkActionDispatched()
    {
        ThrowIfCancellationRequested();
        Dispatch.Confirm();
    }
    internal async Task DispatchAsync(Func<Task> dispatch)
    {
        BeginActionDispatch();
        await dispatch().ConfigureAwait(false);
        MarkActionDispatched();
    }
    internal async Task<T> DispatchAsync<T>(Func<Task<T>> dispatch)
    {
        BeginActionDispatch();
        var result = await dispatch().ConfigureAwait(false);
        MarkActionDispatched();
        return result;
    }
}

public sealed class AutoUIOperation<T>
{
    private readonly object _gate = new();
    private readonly AutoUIRuntime _runtime;
    private readonly string _name;
    private readonly string _target;
    private readonly Func<AutoUIOperationContext, Task<T>> _execute;
    private readonly T _failureValue;
    private readonly AutoUIControl? _source;
    private AutoUIRetryOptions _options;
    private CancellationToken _cancellation;
    private Task<T>? _task;
    private AutoUIDispatchState _lastDispatchState;
    private FailureKind? _lastFailureKind;
    private string? _lastDiagnostic;

    internal AutoUIOperation(AutoUIRuntime runtime, string name, string target,
        Func<AutoUIOperationContext, Task<T>> execute, T failureValue, AutoUIControl? source = null)
    {
        _runtime = runtime;
        _name = name;
        _target = target;
        _execute = execute;
        _failureValue = failureValue;
        _options = runtime.Options;
        _source = source;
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
        var succeeded = false;
        FailureKind? failureKind = null;
        string? diagnostic = null;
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
                        error.Kind == FailureKind.Missing &&
                        context.Dispatch.State == AutoUIDispatchState.NotDispatched)
                    {
                        return AutoUIRetryAttemptResult<T>.Retry(
                            error.Message,
                            context.Dispatch.State != AutoUIDispatchState.NotDispatched);
                    }
                    catch (AutoUIFailure error)
                    {
                        return AutoUIRetryAttemptResult<T>.Failure(
                            error, context.Dispatch.State != AutoUIDispatchState.NotDispatched);
                    }
                },
                _options.ToPolicy(),
                _runtime.Clock,
                cancellation: linked.Token).ConfigureAwait(false);
            if (execution.Disposition == AutoUIRetryDisposition.Succeeded)
            {
                succeeded = true;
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
            failureKind = FailureKind.Timeout;
            diagnostic = "Operation deadline exceeded.";
            Report(FailureKind.Timeout, "Operation deadline exceeded.");
            return _failureValue;
        }
        catch (AutoUIFailure error)
        {
            failureKind = error.Kind;
            diagnostic = error.Message;
            Report(error.Kind, error.Message);
            return _failureValue;
        }
        finally
        {
            _lastDispatchState = context.Dispatch.State;
            _lastFailureKind = failureKind;
            _lastDiagnostic = diagnostic;
            _runtime.CurrentOperation = outer;
            _runtime.ReportOperation(new(
                id,
                _name,
                _target,
                attempt,
                succeeded,
                context.Dispatch.State,
                failureKind,
                _runtime.Clock.GetElapsedTime(started),
                _source));
        }

        void Report(FailureKind kind, string message) => _runtime.Report(new(id, _name, _target, kind,
            attempt, message, _runtime.Clock.GetElapsedTime(started)));
    }

    internal AutoUIDispatchState LastDispatchState => _lastDispatchState;

    internal FailureKind? LastFailureKind => _lastFailureKind;

    internal string? LastDiagnostic => _lastDiagnostic;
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
    public Task<bool> ResultAsync() => _inner.AsTask();
    public async Task<AutoUIActionReceipt> ReceiptAsync()
    {
        var succeeded = await _inner.AsTask().ConfigureAwait(false);
        return new(
            _inner.LastDispatchState,
            succeeded,
            _inner.LastFailureKind,
            _inner.LastDiagnostic);
    }
    public TaskAwaiter GetAwaiter() => AsTask().GetAwaiter();
}
