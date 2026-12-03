using Miaosoft.AutoUI.Obs;

namespace Miaosoft.AutoUI.Tests;

[TestClass]
public sealed class ObsWebSocketTests
{
    [TestMethod]
    public void AuthenticationUsesTheObsWebSocketV5Formula()
    {
        Assert.AreEqual(
            "bnR2CtDVbmdFHjtDiVOcEgOv6jGdHViYJY7yE2ne82o=",
            ObsWebSocketClient.CreateAuthentication(
                "supersecret", "salt", "challenge"));
    }

    [TestMethod]
    public async Task MonitorOnlyCannotBeWritten()
    {
        await using var client = new ObsWebSocketClient(
            new(new Uri("ws://127.0.0.1:1")));
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(
            async () => await client.SetInputAudioMonitorTypeAsync(
                "media", ObsAudioMonitorType.MonitorOnly));
    }

    [TestMethod]
    public void ConnectionOptionsRequireWebSocketAndPositiveTimeout()
    {
        Assert.ThrowsExactly<ArgumentException>(
            () => new ObsWebSocketConnectionOptions(
                new Uri("http://127.0.0.1:4455")).Validate());
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => new ObsWebSocketConnectionOptions(
                new Uri("ws://127.0.0.1:4455"),
                RequestTimeout: TimeSpan.Zero).Validate());
        Assert.ThrowsExactly<ArgumentException>(
            () => new ObsWebSocketConnectionOptions(
                new Uri("ws://192.0.2.10:4455")).Validate());
        Assert.ThrowsExactly<ArgumentException>(
            () => new ObsWebSocketConnectionOptions(
                new Uri("ws://user:secret@127.0.0.1:4455")).Validate());
    }

    [TestMethod]
    public void RequestFailureDoesNotExposeCredentials()
    {
        var error = new ObsRequestException(
            "SetInputMute", 500, "OBS rejected the request.");
        StringAssert.Contains(error.Message, "SetInputMute");
        Assert.IsFalse(
            error.ToString().Contains("secret", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void ConnectionOptionsDoNotExposeThePasswordInToString()
    {
        var options = new ObsWebSocketConnectionOptions(
            new Uri("ws://127.0.0.1:4455"),
            "top-secret");
        Assert.IsFalse(
            options.ToString().Contains("top-secret", StringComparison.Ordinal));
        StringAssert.Contains(options.ToString(), "password-configured=True");
    }
}
