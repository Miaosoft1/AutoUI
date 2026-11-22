using System.Globalization;
using System.Text.RegularExpressions;

namespace Miaosoft.AutoUI;

public sealed class AutoUISchedule
{
    private readonly DateTimeOffset _runAt;
    private readonly TimeProvider _clock;

    private AutoUISchedule(DateTimeOffset runAt, TimeProvider clock)
    {
        _runAt = runAt;
        _clock = clock;
    }

    public DateTimeOffset RunAt => _runAt;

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
}
