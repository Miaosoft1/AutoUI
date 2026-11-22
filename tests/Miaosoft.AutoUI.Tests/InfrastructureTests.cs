using System.Text.Json;
using Miaosoft.AutoUI.Runner;

namespace Miaosoft.AutoUI.Tests;

[TestClass]
public sealed class InfrastructureTests
{
    [TestMethod]
    public void PointSelectorRejectsCoordinatesOutsideTheWindow()
    {
        Assert.AreEqual(0f, AutoUISelector.Point(0, 0).Region.X);
        Assert.ThrowsExactly<ArgumentException>(() => AutoUISelector.Point(1, .5f).Validate());
        Assert.ThrowsExactly<ArgumentException>(() => AutoUISelector.Point(.5f, 1).Validate());
    }

    [TestMethod]
    public void ArgumentsUsePrecedenceWithoutBusinessConfiguration()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            File.WriteAllText(path, """{"version":1,"retry":{"times":2,"intervalMs":5,"timeoutMs":2000},"browser":"Chrome"}""");
            var args = AutoUIArguments.Parse(["--config", path, "--retry-times", "4"]);
            Assert.AreEqual(4, args.Configuration.Retry.Times);
            Assert.AreEqual(5, args.Configuration.Retry.IntervalMs);
            Assert.AreEqual(BrowserKind.Chrome, args.Configuration.Browser);
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => AutoUIArguments.Parse(["--retry-times", "-1"]));
            Assert.ThrowsExactly<ArgumentException>(() => AutoUIArguments.Parse(["--target", "legacy"]));
            File.WriteAllText(path, """{"selectors":{}}""");
            Assert.ThrowsExactly<JsonException>(() => AutoUIArguments.Parse(["--config", path]));
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public async Task DefaultRunnerPerformsNoUiAction()
    {
        Assert.AreEqual(0, await AutoUIRunner.MainAsync([]));
        Assert.AreEqual(0, await AutoUIRunner.MainAsync(["run"]));
        Assert.AreEqual(2, await AutoUIRunner.MainAsync(["--bad"]));
    }
}
