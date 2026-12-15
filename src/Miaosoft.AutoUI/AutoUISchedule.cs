using System.Globalization;
using System.Text.RegularExpressions;

namespace Miaosoft.AutoUI;

public sealed class AutoUISchedule
{
    private static readonly Regex TimeOfDayPattern = new(
        @"^(?:[01]?\d|2[0-3]):[0-5]\d(?::[0-5]\d)?$",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    private readonly DateTimeOffset _runAt;
    private readonly TimeProvider _clock;

    private AutoUISchedule(DateTimeOffset runAt, TimeProvider clock)
    {
        _runAt = runAt;
        _clock = clock;
    }

    public DateTimeOffset RunAt => _runAt;

    public static AutoUISchedule At(DateTimeOffset runAt, TimeProvider? clock = null)
    {
        return new(runAt, clock ?? TimeProvider.System);
    }

    /// <summary>
    /// Parses a scheduled start that may omit the date. A bare local time of day ("20:00" or
    /// "20:00:30") resolves to the next occurrence of that local time: today when it is still ahead
    /// and tomorrow otherwise. A value that carries a date is parsed as an absolute timestamp and kept
    /// as given, including one that already passed, so the caller owns the future check.
    /// </summary>
    public static AutoUISchedule ParseStart(string text, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        clock ??= TimeProvider.System;
        var value = text.Trim();
        if (TimeOfDayPattern.IsMatch(value))
            return new(NextLocalOccurrence(ReadTimeOfDay(value), clock), clock);
        if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces,
                out var explicitStart))
            throw new ArgumentException(
                "The start must be a local time of day (HH:mm or HH:mm:ss) or a timestamp with a date.");
        return new(explicitStart, clock);
    }

    private static TimeOnly ReadTimeOfDay(string value)
    {
        var parts = value.Split(':');
        var hour = int.Parse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture);
        var minute = int.Parse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture);
        var second = parts.Length > 2
            ? int.Parse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture)
            : 0;
        return new TimeOnly(hour, minute, second);
    }

    // The occurrence is computed on the local wall clock and takes the offset of its own date, so a
    // value without a date needs no offset and a zone change (e.g. DST) cannot shift the wall time.
    private static DateTimeOffset NextLocalOccurrence(TimeOnly timeOfDay, TimeProvider clock)
    {
        var zone = TimeZoneInfo.Local;
        var utcNow = clock.GetUtcNow();
        var localNow = TimeZoneInfo.ConvertTime(utcNow, zone);
        var occurrence = LocalInstant(localNow.Date + timeOfDay.ToTimeSpan(), zone);
        if (occurrence <= utcNow)
            occurrence = LocalInstant(localNow.Date.AddDays(1) + timeOfDay.ToTimeSpan(), zone);
        return occurrence;
    }

    private static DateTimeOffset LocalInstant(DateTime wallClock, TimeZoneInfo zone) =>
        new(DateTime.SpecifyKind(wallClock, DateTimeKind.Unspecified), zone.GetUtcOffset(wallClock));

    public static AutoUISchedule ParseWindow(
        IReadOnlyList<string> args,
        DateTimeOffset? start = null,
        TimeSpan? defaultDuration = null,
        TimeProvider? clock = null) =>
        ParseWindow(args, start, defaultDuration, clock, requireFutureEnding: true);

    public static AutoUISchedule ParseWindow(
        IReadOnlyList<string> args,
        DateTimeOffset? start,
        TimeSpan? defaultDuration,
        TimeProvider? clock,
        bool requireFutureEnding)
    {
        ArgumentNullException.ThrowIfNull(args);
        clock ??= TimeProvider.System;
        if (args.Count == 0)
        {
            if (defaultDuration is null)
                throw new ArgumentException("Specify either --ending or --duration.");
            if (defaultDuration <= TimeSpan.Zero)
                throw new ArgumentException("--duration must be positive.");
            var defaultRunAt = (start ?? clock.GetUtcNow()).Add(defaultDuration.Value);
            return new(defaultRunAt, clock);
        }
        if ((args.Count & 1) != 0)
            throw new ArgumentException("Timing arguments must contain an option and value.");

        string? endingText = null;
        string? durationText = null;
        for (var i = 0; i < args.Count; i += 2)
        {
            var option = args[i];
            var value = args[i + 1];
            switch (option)
            {
                case "--ending":
                    if (endingText is not null)
                        throw new ArgumentException("--ending and --duration are mutually exclusive.");
                    endingText = value;
                    break;
                case "--duration":
                    if (durationText is not null)
                        throw new ArgumentException("--ending and --duration are mutually exclusive.");
                    durationText = value;
                    break;
                default:
                    throw new ArgumentException($"Unknown timing option: {option}");
            }
        }
        if (endingText is not null && durationText is not null)
            throw new ArgumentException("--ending and --duration are mutually exclusive.");

        if (endingText is not null)
        {
            if (!Regex.IsMatch(endingText, @"(?:Z|[+-]\d{2}:\d{2})$", RegexOptions.CultureInvariant,
                    TimeSpan.FromSeconds(1)) ||
                !DateTimeOffset.TryParseExact(endingText,
                    "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out var ending))
                throw new ArgumentException("Invalid --ending value.");
            if (requireFutureEnding && ending <= clock.GetUtcNow())
                throw new ArgumentException("--ending must be in the future.");
            if (start is not null && ending <= start)
                throw new ArgumentException("--ending must be later than --start.");
            return new(ending, clock);
        }

        if (!int.TryParse(durationText, NumberStyles.None, CultureInfo.InvariantCulture, out var durationSeconds) ||
            durationSeconds <= 0)
            throw new ArgumentException("--duration must be a positive integer number of seconds.");
        var anchor = start ?? clock.GetUtcNow();
        var runAt = anchor.AddSeconds(durationSeconds);
        if (runAt <= anchor)
            throw new ArgumentException("--duration must produce an ending later than the timing start.");
        return new(runAt, clock);
    }

    public static AutoUISchedule? Parse(IReadOnlyList<string> args, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        clock ??= TimeProvider.System;
        if (args.Count == 0) return null;
        if (args.Count != 2) throw new ArgumentException("Use either --at <ISO8601> or --delay <TimeSpan>.");
        var option = args[0];
        var value = args[1];
        if (option == "--at")
        {
            if (!Regex.IsMatch(value, @"(?:Z|[+-]\d{2}:\d{2})$", RegexOptions.CultureInvariant,
                    TimeSpan.FromSeconds(1)))
                throw new ArgumentException("--at requires an ISO 8601 timestamp with Z or an explicit offset.");
            if (!DateTimeOffset.TryParseExact(value,
                    "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out var runAt))
                throw new ArgumentException("--at requires an ISO 8601 timestamp with Z or an explicit offset.");
            if (runAt <= clock.GetUtcNow())
                throw new ArgumentException("--at must be in the future.");
            return new(runAt, clock);
        }
        if (option == "--delay")
        {
            if (!TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var delay) || delay <= TimeSpan.Zero)
                throw new ArgumentException("--delay must be a positive invariant TimeSpan.");
            return new(clock.GetUtcNow() + delay, clock);
        }
        throw new ArgumentException("Unknown schedule option. Use --at or --delay.");
    }

    public async Task WaitAsync(CancellationToken cancellation = default)
    {
        var remaining = _runAt - _clock.GetUtcNow();
        if (remaining <= TimeSpan.Zero)
            throw new InvalidOperationException("The scheduled time has already elapsed.");
        await Task.Delay(remaining, _clock, cancellation).ConfigureAwait(false);
    }

    public async Task<bool> RunWhileAsync(
        Func<CancellationToken, Task<bool>> step,
        TimeSpan interval,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (interval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(interval));

        var remaining = _runAt - _clock.GetUtcNow();
        if (remaining <= TimeSpan.Zero)
            return true;
        using var deadline = new CancellationTokenSource(remaining, _clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, deadline.Token);
        try
        {
            while (!linked.IsCancellationRequested)
            {
                if (!await step(linked.Token).ConfigureAwait(false))
                    return false;

                var delay = _runAt - _clock.GetUtcNow();
                if (delay <= TimeSpan.Zero)
                    return true;
                if (delay > interval)
                    delay = interval;
                await Task.Delay(delay, _clock, linked.Token).ConfigureAwait(false);
            }
            return false;
        }
        catch (OperationCanceledException) when (
            deadline.IsCancellationRequested &&
            !cancellation.IsCancellationRequested)
        {
            return true;
        }
    }
}
