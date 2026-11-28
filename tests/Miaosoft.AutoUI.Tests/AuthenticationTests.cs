using System.Drawing;

namespace Miaosoft.AutoUI.Tests;

[TestClass]
public sealed class AuthenticationTests
{
    [TestMethod]
    public async Task ExternalAuthenticationSessionPollsUntilSuccess()
    {
        var clock = new ManualClock();
        var polls = 0;
        using var image = new Bitmap(20, 20);
        var session = new ExternalAuthenticationSession(new(
            _ => Task.FromResult(image),
            (_, _) => Task.CompletedTask,
            _ =>
            {
                polls++;
                return Task.FromResult(polls == 1
                    ? ExternalAuthenticationStatus.Pending
                    : ExternalAuthenticationStatus.Succeeded);
            },
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(1)),
            clock);

        var task = session.RunAsync();
        clock.Advance(1000);
        var result = await task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreEqual(ExternalAuthenticationStatus.Succeeded, result.Status);
        Assert.AreEqual(2, polls);
    }

    [TestMethod]
    public async Task ExternalAuthenticationSessionReturnsTimeout()
    {
        var clock = new ManualClock();
        using var image = new Bitmap(20, 20);
        var session = new ExternalAuthenticationSession(new(
            _ => Task.FromResult(image),
            (_, _) => Task.CompletedTask,
            _ => Task.FromResult(ExternalAuthenticationStatus.Pending),
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(1)),
            clock);

        var task = session.RunAsync();
        clock.Advance(1000);
        var result = await task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreEqual(ExternalAuthenticationStatus.TimedOut, result.Status);
    }

    [TestMethod]
    public async Task ExternalAuthenticationSessionReturnsCancelled()
    {
        using var image = new Bitmap(20, 20);
        using var cancellation = new CancellationTokenSource();
        var session = new ExternalAuthenticationSession(new(
            _ => Task.FromResult(image),
            (_, _) => Task.CompletedTask,
            _ => Task.FromResult(ExternalAuthenticationStatus.Pending),
            TimeSpan.FromMinutes(1),
            TimeSpan.FromSeconds(1)));

        var task = session.RunAsync(cancellation.Token);
        cancellation.Cancel();
        var result = await task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreEqual(ExternalAuthenticationStatus.Cancelled, result.Status);
    }
}
