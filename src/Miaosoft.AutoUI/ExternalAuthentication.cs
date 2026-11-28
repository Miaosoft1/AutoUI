using System.Drawing;

namespace Miaosoft.AutoUI;

public enum ExternalAuthenticationStatus
{
    Pending,
    Succeeded,
    Failed,
    TimedOut,
    Cancelled,
    Unavailable
}

public sealed record ExternalAuthenticationResult(
    ExternalAuthenticationStatus Status,
    string? Diagnostic = null);

public sealed record ExternalAuthenticationChallenge(
    Bitmap Image,
    string? Description = null);

public sealed record ExternalAuthenticationRequest(
    Func<CancellationToken, Task<Bitmap>> CaptureQrCode,
    Func<Bitmap, CancellationToken, Task> ShowChallenge,
    Func<CancellationToken, Task<ExternalAuthenticationStatus>> PollStatus,
    TimeSpan Timeout,
    TimeSpan PollInterval)
{
    public ExternalAuthenticationRequest Validate()
    {
        ArgumentNullException.ThrowIfNull(CaptureQrCode);
        ArgumentNullException.ThrowIfNull(ShowChallenge);
        ArgumentNullException.ThrowIfNull(PollStatus);
        if (Timeout <= TimeSpan.Zero)
            throw new ArgumentException("Authentication timeout must be positive.", nameof(Timeout));
        if (PollInterval <= TimeSpan.Zero)
            throw new ArgumentException("Authentication poll interval must be positive.", nameof(PollInterval));
        return this;
    }
}

public sealed class ExternalAuthenticationSession
{
    private readonly ExternalAuthenticationRequest _request;
    private readonly TimeProvider _clock;

    public ExternalAuthenticationSession(
        ExternalAuthenticationRequest request,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        _request = request.Validate();
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<ExternalAuthenticationResult> RunAsync(
        CancellationToken cancellation = default)
    {
        var started = _clock.GetTimestamp();
        try
        {
            var image = await _request.CaptureQrCode(cancellation).ConfigureAwait(false);
            await _request.ShowChallenge(image, cancellation).ConfigureAwait(false);

            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                var status = await _request.PollStatus(cancellation).ConfigureAwait(false);
                if (status is ExternalAuthenticationStatus.Succeeded or
                    ExternalAuthenticationStatus.Failed or
                    ExternalAuthenticationStatus.Unavailable)
                    return new(status);

                var elapsed = _clock.GetElapsedTime(started);
                if (elapsed >= _request.Timeout)
                    return new(ExternalAuthenticationStatus.TimedOut);

                var remaining = _request.Timeout - elapsed;
                var delay = remaining < _request.PollInterval ? remaining : _request.PollInterval;
                await Task.Delay(delay, _clock, cancellation).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return new(ExternalAuthenticationStatus.Cancelled);
        }
        catch (AutoUIFailure error)
        {
            return new(ExternalAuthenticationStatus.Unavailable, error.Message);
        }
    }
}
