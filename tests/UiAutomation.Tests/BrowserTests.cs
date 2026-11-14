using Microsoft.Playwright;
using UiAutomation.Providers;
using UiAutomation.Catalog;
using UiAutomation.Flows;

namespace UiAutomation.Tests;

[TestClass]
public sealed class BrowserTests
{
    [TestMethod]
    public async Task DomSelectorsFramesShadowCheckboxAndDynamicElementsWork()
    {
        await using var runtime = new AutomationRuntime { Options = new(0, 1, 10000) };
        await using var browser = await BrowserApp.Launch(runtime: runtime, headless: true);
        Assert.IsNotNull(browser, "Edge or Chrome must be installed for browser tests.");
        var page = await browser.Open("about:blank");
        Assert.IsNotNull(page);
        var native = NativePage(runtime, page);
        await native.SetContentAsync("""
            <button id="replace" onclick="this.outerHTML='<button id=replace>New</button>'">Replace</button>
            <label>Choice<input type="checkbox" id="choice"></label>
            <input placeholder="Input here"><div id="host"></div>
            <iframe srcdoc="<button>Inside frame</button>"></iframe>
            <script>document.querySelector('#host').attachShadow({mode:'open'}).innerHTML='<button>Shadow</button>';</script>
            """);
        var replace = await page.Find(Selector.Css("#replace"));
        Assert.IsNotNull(replace);
        await replace.Click();
        Assert.AreEqual("New", await replace.GetText());
        var checkbox = await page.Find(Selector.Label("Choice"));
        Assert.IsNotNull(checkbox);
        await checkbox.Check();
        Assert.IsTrue(await checkbox.IsChecked());
        await checkbox.Uncheck();
        Assert.IsFalse(await checkbox.IsChecked());
        var input = await page.Find(Selector.Placeholder("Input here"));
        Assert.IsNotNull(input);
        await input.Input("fixture input");
        Assert.AreEqual("fixture input", await native.Locator("input[placeholder]").InputValueAsync());
        Assert.AreEqual("fixture input", await input.GetText());
        Assert.IsTrue(await page.Child(Selector.Frame("iframe")).Exist(Selector.Role("button", "Inside frame")));
        Assert.IsTrue(await page.Exist(Selector.Role("button", "Shadow")));
        Assert.IsNotNull(await page.FindByName("Shadow"));
        var tree = await page.Probe(depth: 6, limit: 2);
        Assert.IsNotNull(tree);
        Assert.HasCount(2, tree.Nodes);
        Assert.IsTrue(tree.Truncated);
        await page.NavigateTo("about:blank");
        Assert.AreEqual("about:blank", await page.GetUrl());
    }

    [TestMethod]
    public async Task AmbiguousAndMalformedSelectorsNeverClickArbitraryElement()
    {
        await using var runtime = new AutomationRuntime { Options = new(0, 1, 3000) };
        await using var browser = await BrowserApp.Launch(runtime: runtime, headless: true);
        Assert.IsNotNull(browser);
        var page = await browser.Open("about:blank");
        Assert.IsNotNull(page);
        var native = NativePage(runtime, page);
        await native.SetContentAsync("<button>Duplicate</button><button>Duplicate</button>");
        Assert.IsNull(await page.Find(Selector.Text("Duplicate")));
        Assert.IsNotNull(await page.Find(Selector.Text("Duplicate").Nth(1)));
        await Assert.ThrowsExactlyAsync<ArgumentException>(async () => await page.Find(Selector.Css("[")));
    }
    [TestMethod]
    public async Task MigratedProductProceduresUseCatalogAndPostconditions()
    {
        await using var runtime = new AutomationRuntime { Options = new(0, 0, 5000), Catalog = new ApplicationCatalog() };
        await using var browser = await BrowserApp.Launch(runtime: runtime, headless: true);
        Assert.IsNotNull(browser);
        var page = await browser.Open("about:blank");
        Assert.IsNotNull(page);
        var native = NativePage(runtime, page);
        await native.SetContentAsync("""
            <button onclick="document.querySelector('#choose').style.display='block'">添加商品</button>
            <table><tbody id="live"></tbody></table>
            <div id="choose" role="dialog" style="display:none">
              <table><tr><td>ID:123456</td><td><input type="checkbox"></td></tr></table>
              <button onclick="add()">添加(1)</button>
            </div>
            <div id="confirm" role="dialog" style="display:none"><p>删除商品？</p>
              <button onclick="document.querySelector('#live').innerHTML='';this.parentElement.style.display='none'">删除</button>
            </div>
            <script>
              function add() {
                if (!document.querySelector('input').checked) return;
                document.querySelector('#live').innerHTML =
                  `<tr><td>ID:123456</td><td><button onclick="document.querySelector('#confirm').style.display='block'">移除</button></td></tr>`;
                document.querySelector('#choose').style.display='none';
              }
            </script>
            """);
        Assert.IsTrue(await Procedures.AddProduct(page, "123456", CancellationToken.None));
        Assert.IsTrue(await Procedures.RemoveProduct(page, "123456", CancellationToken.None));
        Assert.AreEqual(0, await native.Locator("#live tr").CountAsync());
    }
    [TestMethod]
    public async Task CancelingAnActionabilityWaitNeverClicksLater()
    {
        await using var runtime = new AutomationRuntime { Options = new(0, 0, 5000) };
        await using var browser = await BrowserApp.Launch(runtime: runtime, headless: true);
        Assert.IsNotNull(browser);
        var page = await browser.Open("about:blank");
        Assert.IsNotNull(page);
        var native = NativePage(runtime, page);
        await native.SetContentAsync("<button style='display:none' onclick='window.clicked=true'>Later</button>");
        using var cancellation = new CancellationTokenSource(100);
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await page.Click(Selector.Text("Later")).WithCancellation(cancellation.Token));
        await native.Locator("button").EvaluateAsync("b => b.style.display = 'block'");
        await Task.Delay(300);
        Assert.IsFalse(await native.EvaluateAsync<bool>("!!window.clicked"));
    }
    [TestMethod]
    public async Task DisposalOfCdpConnectionLeavesExternalBrowserUsable()
    {
        using var playwright = await Playwright.CreateAsync();
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        await using var external = await playwright.Chromium.LaunchAsync(new()
        { Channel = "msedge", Headless = true, Args = [$"--remote-debugging-port={port}"] });
        var context = await external.NewContextAsync();
        var original = await context.NewPageAsync();
        await original.SetContentAsync("<p>external fixture</p>");
        await using (var runtime = new AutomationRuntime { Options = new(0, 0, 10000) })
        {
            var connected = await BrowserApp.Connect($"http://127.0.0.1:{port}", runtime);
            Assert.IsNotNull(connected);
            var tabs = await connected.Tabs();
            Assert.IsNotNull(tabs);
            Assert.IsGreaterThanOrEqualTo(1, tabs.Count);
            await connected.DisposeAsync();
        }
        Assert.IsTrue(external.IsConnected);
        Assert.AreEqual("external fixture", await original.InnerTextAsync("p"));
    }
    internal static IPage NativePage(AutomationRuntime runtime, BrowserControl page) =>
        runtime.Browsers.Values.SelectMany(c => c.Pages).Single(p => p.Key == page.Selector.Value).Value;
}
