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

    private sealed class FixedEpochClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
    }
}
