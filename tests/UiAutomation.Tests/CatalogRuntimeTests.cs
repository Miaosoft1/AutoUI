using UiAutomation.Catalog;
using UiAutomation.Runner;

namespace UiAutomation.Tests;

[TestClass]
public sealed class CatalogRuntimeTests
{
    [TestMethod]
    public void CatalogKeepsIndependentDialogsAndDoesNotInventLoginIdentity()
    {
        var catalog = new ApplicationCatalog();
        Assert.AreEqual(ApplicationCatalog.Key(PageId.CompanionStart), catalog.Get(CompanionElement.TitleBox).PageId);
        Assert.AreEqual("FinderLiveStartLiveWnd", catalog.Get(PageId.CompanionStart).Selector.ClassName);
        Assert.AreEqual(ApplicationCatalog.Key(PageId.WeChatPicker), catalog.Get(WeChatElement.Search).PageId);
        Assert.AreEqual(catalog.Get(AppId.Companion), catalog.Get("视频号直播助手"));
        Assert.ThrowsExactly<ArgumentException>(() => catalog.Get(PageId.WeChatLogin));
        catalog.Override(PageId.WeChatLogin, Selector.Window("fixture", title: "login"));
        Assert.AreEqual("UserConfigured", catalog.Get(PageId.WeChatLogin).Evidence);
    }
    [TestMethod]
    public void EveryEnumHasDefinitionAndLegacyAliasesArePreserved()
    {
        var catalog = new ApplicationCatalog();
        foreach (var type in new[] { typeof(AppId), typeof(PageId), typeof(ObsElement), typeof(WeChatElement), typeof(CompanionElement), typeof(ChannelsElement) })
            foreach (Enum value in Enum.GetValues(type))
                Assert.IsTrue(catalog.Definitions.Any(d => d.Id == ApplicationCatalog.Key(value)), ApplicationCatalog.Key(value));
        Assert.AreEqual(catalog.Get(WeChatElement.Search), catalog.Get("companion.contactSearch"));
        Assert.AreEqual(catalog.Get(ChannelsElement.Submit), catalog.Get("web.product.submit"));
    }
    [TestMethod]
    public void ArgumentsUseExplicitPrecedenceAndRejectLegacyOrInvalidInput()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            File.WriteAllText(path, """{"version":1,"retry":{"times":2,"intervalMs":5,"timeoutMs":2000},"browser":"Chrome"}""");
            var args = Arguments.Parse(["--config", path, "--retry-times", "4"]);
            Assert.AreEqual(4, args.Configuration.Retry.Times);
            Assert.AreEqual(5, args.Configuration.Retry.IntervalMs);
            Assert.AreEqual(BrowserKind.Chrome, args.Configuration.Browser);
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Arguments.Parse(["--retry-times", "-1"]));
            Assert.ThrowsExactly<ArgumentException>(() => Arguments.Parse(["--unknown", "value"]));
            File.WriteAllText(path, """{"account":"legacy"}""");
            Assert.ThrowsExactly<System.Text.Json.JsonException>(() => Arguments.Parse(["--config", path]));
        }
        finally { File.Delete(path); }
    }
    [TestMethod]
    public async Task DefaultHostAndExamplePreviewPerformNoUiAction()
    {
        Assert.AreEqual(0, await global::Runner.MainAsync([]));
        Assert.AreEqual(0, await global::Runner.MainAsync(["examples", "--flow", "start"]));
        Assert.AreEqual(2, await global::Runner.MainAsync(["--bad"]));
    }
    [TestMethod]
    public void ObsIconAndTimeChecksPreserveUnknownInsteadOfGuessing()
    {
        var bars = new bool[15 * 12];
        var triangle = new bool[15 * 12];
        for (var y = 0; y < 12; y++)
            for (var x = 0; x < 15; x++)
            {
                bars[y * 15 + x] = x is >= 2 and <= 4 or >= 9 and <= 11;
                triangle[y * 15 + x] = x >= 2 && x <= 2 + Math.Min(y, 11 - y);
            }
        Assert.AreEqual(PlaybackIcon.Pause, OBS.ClassifyMask(bars, 15, 12));
        Assert.AreEqual(PlaybackIcon.Play, OBS.ClassifyMask(triangle, 15, 12));
        Assert.AreEqual(PlaybackIcon.Unknown, OBS.ClassifyMask(new bool[180], 15, 12));
        Assert.AreEqual((62d, 300d), OBS.ParseTimes("01:02 / 05:00"));
        Assert.IsNull(OBS.ParseTimes("01:90 / 05:00"));
    }
}
