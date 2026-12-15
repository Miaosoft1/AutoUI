using System.Threading.Channels;

namespace Miaosoft.AutoUI;

public enum AutoUIKeepAliveStatus
{
    Healthy,
    Unhealthy,
    Unavailable,
    TimedOut
}

public sealed record AutoUIKeepAliveResult(AutoUIKeepAliveStatus Status, AutoUIFailure? Failure = null);

public sealed record AutoUIFixedHeartbeat(
    TimeSpan Timeout,
    Func<AutoUIBrowserControl, CancellationToken, Task<bool?>> Probe,
    Func<AutoUIKeepAliveResult, bool> ShouldContinue);

public sealed record AutoUIKeepAliveOptions(
    TimeSpan Interval,
    double JitterFraction,
    Func<AutoUIControl, Task<bool?>> StatusCheck)
{
    public AutoUIFixedHeartbeat? FixedHeartbeat { get; init; }

    // An optional observer for the structured stop reason. It runs after the loop has recorded the
    // failure and must not replace it when it throws.
    public Action<AutoUIFailure>? OnStopped { get; init; }

    public AutoUIKeepAliveOptions Validate()
    {
        if (Interval <= TimeSpan.Zero)
            throw new ArgumentException("Keep-alive interval must be positive.", nameof(Interval));
        if (JitterFraction is < 0 or > 0.5)
            throw new ArgumentException("Keep-alive jitter must be between 0 and 0.5.", nameof(JitterFraction));
        ArgumentNullException.ThrowIfNull(StatusCheck);
        if (FixedHeartbeat is { } heartbeat)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(heartbeat.Timeout, TimeSpan.Zero);
            ArgumentNullException.ThrowIfNull(heartbeat.Probe);
            ArgumentNullException.ThrowIfNull(heartbeat.ShouldContinue);
            if (JitterFraction != 0)
                throw new ArgumentException("Fixed heartbeats cannot use jitter.", nameof(JitterFraction));
        }
        return this;
    }
}

public sealed class AutoUIKeepAlive : IAsyncDisposable
{
    private AutoUIBrowserControl _page;
    private readonly AutoUIKeepAliveOptions _options;
    private readonly TimeProvider _clock;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly Channel<bool> _activity =
        Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropWrite
        });
    private readonly object _gate = new();
    private Task _loop;
    private DateTimeOffset _nextRefresh;
    private AutoUIFailure? _failure;
    private bool _stopped;

    internal AutoUIKeepAlive(
        AutoUIBrowserControl page,
        AutoUIKeepAliveOptions options,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        _page = page;
        _options = options.Validate();
        _clock = clock ?? page.Runtime.Clock;
        _nextRefresh = _clock.GetUtcNow().Add(CreateJitteredInterval());
        _loop = RunAsync();
    }

    public static AutoUIKeepAlive Start(
        AutoUIBrowserControl page,
        AutoUIKeepAliveOptions options,
        TimeProvider? clock = null) =>
        new(page, options, clock);

    public void ResetActivity()
    {
        if (_options.FixedHeartbeat is not null) return;
        lock (_gate)
        {
            _nextRefresh = _clock.GetUtcNow().Add(CreateJitteredInterval());
            _activity.Writer.TryWrite(true);
        }
    }

    public void Recover()
    {
        lock (_gate)
        {
            _failure = null;
            _nextRefresh = _clock.GetUtcNow().Add(CreateJitteredInterval());
            _activity.Writer.TryWrite(true);
            if (_stopped)
            {
                _stopped = false;
                _loop = RunAsync();
            }
        }
    }

    public void Rebind(AutoUIBrowserControl page)
    {
        ArgumentNullException.ThrowIfNull(page);
        lock (_gate)
        {
            _page = page;
            _failure = null;
            _nextRefresh = _clock.GetUtcNow().Add(CreateJitteredInterval());
            _activity.Writer.TryWrite(true);
            if (_stopped)
            {
                _stopped = false;
                _loop = RunAsync();
            }
        }
    }

    public async Task<T> RunOperationAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        await _operationGate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            EnsureHealthy();
            ResetActivity();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellation, _shutdown.Token);
            return await operation(linked.Token).ConfigureAwait(false);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public void EnsureHealthy()
    {
        lock (_gate)
        {
            if (_failure is not null)
                throw new AutoUIFailure(FailureKind.Unavailable,
                    $"Browser keep-alive is unhealthy: {_failure.Message}");
        }
    }

    private async Task RunAsync()
    {
        try
        {
            if (_options.FixedHeartbeat is { } heartbeat)
            {
                await RunFixedAsync(heartbeat, _shutdown.Token).ConfigureAwait(false);
                return;
            }
            while (true)
            {
                _shutdown.Token.ThrowIfCancellationRequested();
                DateTimeOffset due;
                lock (_gate) due = _nextRefresh;
                var remaining = due - _clock.GetUtcNow();

                if (remaining > TimeSpan.Zero)
                {
                    var delay = Task.Delay(remaining, _clock, _shutdown.Token);
                    var activity = _activity.Reader.ReadAsync(_shutdown.Token).AsTask();
                    await Task.WhenAny(delay, activity).ConfigureAwait(false);
                    if (activity.IsCompleted)
                        continue;
                    await delay.ConfigureAwait(false);
                }

                await RefreshAsync(_shutdown.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (AutoUIFailure error)
        {
            lock (_gate)
            {
                _failure = error;
                _stopped = true;
            }
            NotifyStopped(error);
        }
    }

    private async Task RunFixedAsync(AutoUIFixedHeartbeat heartbeat, CancellationToken cancellation)
    {
        var anchor = _clock.GetTimestamp();
        while (true)
        {
            var elapsed = _clock.GetElapsedTime(anchor);
            var delay = TimeSpan.FromTicks(_options.Interval.Ticks - elapsed.Ticks % _options.Interval.Ticks);
            await Task.Delay(delay, _clock, cancellation).ConfigureAwait(false);
            if (!await _operationGate.WaitAsync(0, cancellation).ConfigureAwait(false))
                continue;
            AutoUIFailure? stopped = null;
            try
            {
                AutoUIBrowserControl page;
                lock (_gate) page = _page;
                var result = await ProbeAsync(page, heartbeat, cancellation).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                if (!heartbeat.ShouldContinue(result))
                {
                    stopped = result.Failure ?? new AutoUIFailure(FailureKind.Unavailable,
                        $"Browser heartbeat stopped: {result.Status}.");
                    lock (_gate)
                    {
                        _failure = stopped;
                        _stopped = true;
                    }
                }
            }
            finally
            {
                _operationGate.Release();
            }
            if (stopped is not null)
            {
                NotifyStopped(stopped);
                return;
            }
        }
    }

    private void NotifyStopped(AutoUIFailure failure)
    {
        if (_options.OnStopped is not { } stopped) return;
        try
        {
            stopped(failure);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // An observer must not replace the keep-alive failure.
        }
    }

    private async Task<AutoUIKeepAliveResult> ProbeAsync(
        AutoUIBrowserControl page, AutoUIFixedHeartbeat heartbeat, CancellationToken cancellation)
    {
        using var timeout = new CancellationTokenSource(heartbeat.Timeout, _clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, cancellation);
        try
        {
            var healthy = await heartbeat.Probe(page, linked.Token).ConfigureAwait(false);
            linked.Token.ThrowIfCancellationRequested();
            return new(healthy switch
            {
                true => AutoUIKeepAliveStatus.Healthy,
                false => AutoUIKeepAliveStatus.Unhealthy,
                null => AutoUIKeepAliveStatus.Unavailable
            });
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellation.IsCancellationRequested)
        {
            return new(AutoUIKeepAliveStatus.TimedOut);
        }
        catch (AutoUIFailure error)
        {
            return new(timeout.IsCancellationRequested ? AutoUIKeepAliveStatus.TimedOut : AutoUIKeepAliveStatus.Unavailable,
                error);
        }
    }

    private async Task RefreshAsync(CancellationToken cancellation)
    {
        await _operationGate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            AutoUIBrowserControl page;
            lock (_gate) page = _page;
            if (!await page.Reload().Retry(0).WithCancellation(cancellation))
                throw new AutoUIFailure(FailureKind.Unavailable,
                    "Cannot refresh the browser keep-alive tab.");

            var authenticated = await page
                .Check(_options.StatusCheck)
                .Retry(0)
                .WithCancellation(cancellation);
            if (authenticated is null)
                throw new AutoUIFailure(FailureKind.Unavailable,
                    "Cannot determine browser login status.");
            if (!authenticated.Value)
                throw new AutoUIFailure(FailureKind.Unavailable,
                    "Browser login session expired.");

            lock (_gate)
            {
                _nextRefresh = _clock.GetUtcNow().Add(CreateJitteredInterval());
            }
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private TimeSpan CreateJitteredInterval()
    {
        var baseTicks = _options.Interval.Ticks;
        var jitter = (_options.JitterFraction * 2 * Random.Shared.NextDouble()) - _options.JitterFraction;
        var ticks = (long)(baseTicks * (1 + jitter));
        return TimeSpan.FromTicks(Math.Max(1, ticks));
    }

    public async ValueTask DisposeAsync()
    {
        await _shutdown.CancelAsync().ConfigureAwait(false);
        try { await _loop.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        _operationGate.Dispose();
        _shutdown.Dispose();
    }
}
