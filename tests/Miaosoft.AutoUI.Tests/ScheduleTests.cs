using System.Globalization;

namespace Miaosoft.AutoUI.Tests;

[TestClass]
public sealed class ScheduleTests
{
    [TestMethod]
    public async Task NoScheduleReturnsNullAndDelayWaitsExactlyOnce()
    {
        var clock = new ManualClock();
        Assert.IsNull(AutoUISchedule.Parse([], clock));
        var schedule = AutoUISchedule.Parse(["--delay", "00:00:05"], clock);
        Assert.IsNotNull(schedule);
        var waiting = schedule.WaitAsync();
        clock.Advance(4999);
        Assert.IsFalse(waiting.IsCompleted);
        clock.Advance(1);
        await waiting.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [TestMethod]
    public async Task AbsoluteScheduleUsesTheInjectedClockAndCancellation()
    {
        var clock = new ManualClock();
        var schedule = AutoUISchedule.Parse(["--at", "1970-01-01T00:00:05Z"], clock);
        Assert.IsNotNull(schedule);
        using var cancellation = new CancellationTokenSource();
        var waiting = schedule.WaitAsync(cancellation.Token);
        clock.Advance(1000);
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await waiting);
    }

    [TestMethod]
    public void ScheduleRejectsInvalidConflictingAndPastInput()
    {
        var clock = new ManualClock();
        clock.Advance(5000);
        Assert.ThrowsExactly<ArgumentException>(() => AutoUISchedule.Parse(["--at", "1970-01-01T00:00:05Z"], clock));
        Assert.ThrowsExactly<ArgumentException>(() => AutoUISchedule.Parse(["--delay", "00:00:00"], clock));
        Assert.ThrowsExactly<ArgumentException>(() => AutoUISchedule.Parse(["--delay", "invalid"], clock));
        Assert.ThrowsExactly<ArgumentException>(() => AutoUISchedule.Parse(["--at"], clock));
        Assert.ThrowsExactly<ArgumentException>(() => AutoUISchedule.Parse(["--at", "1970-01-01T00:00:10"], clock));
        Assert.ThrowsExactly<ArgumentException>(() => AutoUISchedule.Parse(["--cron", "* * * * *"], clock));
        Assert.ThrowsExactly<ArgumentException>(() =>
            AutoUISchedule.Parse(["--at", "1970-01-01T00:00:10Z", "--delay", "00:00:05"], clock));
    }

    [TestMethod]
    public void AbsoluteScheduleAcceptsAnExplicitOffset()
    {
        var schedule = AutoUISchedule.Parse(
            ["--at", "1970-01-01T08:00:05+08:00"],
            new FixedEpochClock());
        Assert.IsNotNull(schedule);
        Assert.AreEqual(DateTimeOffset.UnixEpoch.AddSeconds(5), schedule.RunAt);
    }

    [TestMethod]
    public void WindowScheduleSupportsDefaultEndingAndDuration()
    {
        var clock = new ManualClock();
        var rehearsal = AutoUISchedule.ParseWindow([], defaultDuration: TimeSpan.FromSeconds(30), clock: clock);
        Assert.AreEqual(clock.GetUtcNow().AddSeconds(30), rehearsal.RunAt);

        var scheduled = AutoUISchedule.ParseWindow(
            ["--duration", "45"],
            start: DateTimeOffset.UnixEpoch.AddSeconds(10),
            clock: clock);
        Assert.AreEqual(DateTimeOffset.UnixEpoch.AddSeconds(55), scheduled.RunAt);
    }

    [TestMethod]
    public void WindowScheduleSupportsAbsoluteEndingAndRejectsConflict()
    {
        var clock = new FixedEpochClock();
        var schedule = AutoUISchedule.ParseWindow(
            ["--ending", "1970-01-01T00:01:00Z"],
            clock: clock);
        Assert.AreEqual(DateTimeOffset.UnixEpoch.AddMinutes(1), schedule.RunAt);

        Assert.ThrowsExactly<ArgumentException>(() =>
            AutoUISchedule.ParseWindow(
                ["--ending", "1970-01-01T00:01:00Z", "--duration", "30"],
                clock: clock));
    }

    [TestMethod]
    public void WindowReplayMayKeepAnElapsedEndingButNotAnInvertedWindow()
    {
        var clock = new FixedEpochClock();
        string[] args = ["--ending", "1969-12-31T23:59:00Z"];
        var ending = DateTimeOffset.UnixEpoch.AddMinutes(-1);
        var start = ending.AddMinutes(-1);

        Assert.ThrowsExactly<ArgumentException>(() => AutoUISchedule.ParseWindow(args, start, clock: clock));
        Assert.AreEqual(ending, AutoUISchedule.ParseWindow(args, start, null, clock, requireFutureEnding: false).RunAt);
        Assert.ThrowsExactly<ArgumentException>(() =>
            AutoUISchedule.ParseWindow(args, ending, null, clock, requireFutureEnding: false));
    }

    [TestMethod]
    public void StartWithoutADateTakesTheNextOccurrenceOfThatLocalTime()
    {
        var clock = new ManualClock();
        var localNow = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), TimeZoneInfo.Local);
        var target = new TimeOnly(20, 0, 30);

        var schedule = AutoUISchedule.ParseStart("20:00:30", clock);

        var resolved = TimeZoneInfo.ConvertTime(schedule.RunAt, TimeZoneInfo.Local);
        Assert.AreEqual(target, TimeOnly.FromDateTime(resolved.DateTime));
        Assert.AreEqual(
            target > TimeOnly.FromDateTime(localNow.DateTime) ? localNow.Date : localNow.Date.AddDays(1),
            resolved.Date);
        Assert.IsGreaterThan(clock.GetUtcNow(), schedule.RunAt);
    }

    [TestMethod]
    public void StartWithoutADateRollsToOneDayLaterOnceTheTimeHasArrived()
    {
        var clock = new ManualClock();
        var localNow = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), TimeZoneInfo.Local);
        var now = TimeOnly.FromDateTime(localNow.DateTime);

        var schedule = AutoUISchedule.ParseStart(
            now.ToString("HH:mm:ss", CultureInfo.InvariantCulture), clock);

        var resolved = TimeZoneInfo.ConvertTime(schedule.RunAt, TimeZoneInfo.Local);
        Assert.AreEqual(now, TimeOnly.FromDateTime(resolved.DateTime));
        Assert.AreEqual(localNow.Date.AddDays(1), resolved.Date);
        Assert.IsGreaterThan(clock.GetUtcNow(), schedule.RunAt);
    }

    [TestMethod]
    public void StartKeepsAnExplicitTimestampAndRejectsInvalidValues()
    {
        var clock = new FixedEpochClock();

        var schedule = AutoUISchedule.ParseStart("1970-01-01T00:01:00+00:00", clock);
        Assert.AreEqual(DateTimeOffset.UnixEpoch.AddMinutes(1), schedule.RunAt);

        Assert.ThrowsExactly<ArgumentException>(() => AutoUISchedule.ParseStart("25:00", clock));
        Assert.ThrowsExactly<ArgumentException>(() => AutoUISchedule.ParseStart("not-a-time", clock));
        Assert.ThrowsExactly<ArgumentException>(() => AutoUISchedule.ParseStart(" ", clock));
    }

    private sealed class FixedEpochClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
    }
}
