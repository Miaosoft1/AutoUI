using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Miaosoft.AutoUI.Tests;

[TestClass]
public sealed class RetryExecutorTests
{
    [TestMethod]
    public async Task StepRetriesOnlyUntilTheConfiguredAttempt()
    {
        var attempts = 0;
        var execution = await AutoUIRetryExecutor.ExecuteAsync<int>(
            (_, _) =>
            {
                attempts++;
                return Task.FromResult(
                    AutoUIRetryAttemptResult<int>.Retry("retry"));
            },
            new(
                Times: 2,
                Delay: TimeSpan.Zero));

        Assert.AreEqual(3, attempts);
        Assert.AreEqual(AutoUIRetryDisposition.Failed, execution.Disposition);
    }

    [TestMethod]
    public async Task UnknownAfterDispatchDoesNotRetry()
    {
        var attempts = 0;
        var execution = await AutoUIRetryExecutor.ExecuteAsync<int>(
            (_, _) =>
            {
                attempts++;
                return Task.FromResult(
                    AutoUIRetryAttemptResult<int>.Undetermined(
                        new TimeoutException("response not received")));
            },
            new(Times: 5, Delay: TimeSpan.Zero));

        Assert.AreEqual(1, attempts);
        Assert.AreEqual(AutoUIRetryDisposition.Unknown, execution.Disposition);
        Assert.IsTrue(execution.ActionDispatched);
    }

    [TestMethod]
    public async Task ADispatchedRetryableResultIsNotRepeated()
    {
        var attempts = 0;
        var execution = await AutoUIRetryExecutor.ExecuteAsync<int>(
            (_, _) =>
            {
                attempts++;
                return Task.FromResult(
                    AutoUIRetryAttemptResult<int>.Retry(
                        "socket was already written", actionDispatched: true));
            },
            new(Times: 5, Delay: TimeSpan.Zero));

        Assert.AreEqual(1, attempts);
        Assert.AreEqual(AutoUIRetryDisposition.Failed, execution.Disposition);
    }

    [TestMethod]
    public void DelayPoliciesAreBoundedAndPredictable()
    {
        var unit = TimeSpan.FromMilliseconds(100);
        Assert.AreEqual(unit, new AutoUIRetryPolicy(
            Delay: unit,
            DelayKind: AutoUIRetryDelayKind.Fixed,
            MaximumDelay: TimeSpan.FromSeconds(1)).DelayFor(4));
        Assert.AreEqual(TimeSpan.FromMilliseconds(300), new AutoUIRetryPolicy(
            Delay: unit,
            DelayKind: AutoUIRetryDelayKind.Linear,
            MaximumDelay: TimeSpan.FromSeconds(1)).DelayFor(3));
        Assert.AreEqual(TimeSpan.FromMilliseconds(400), new AutoUIRetryPolicy(
            Delay: unit,
            DelayKind: AutoUIRetryDelayKind.Exponential,
            MaximumDelay: TimeSpan.FromSeconds(1)).DelayFor(3));
        Assert.AreEqual(TimeSpan.FromSeconds(1), new AutoUIRetryPolicy(
            Delay: unit,
            DelayKind: AutoUIRetryDelayKind.Exponential,
            MaximumDelay: TimeSpan.FromSeconds(1)).DelayFor(20));
    }
}
