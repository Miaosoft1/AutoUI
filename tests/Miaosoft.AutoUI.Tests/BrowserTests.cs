using Microsoft.Playwright;
using Miaosoft.AutoUI.Providers;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Miaosoft.AutoUI.Tests;

[TestClass]
public sealed class BrowserTests
{
    [TestMethod]
    public async Task DomSelectorsFramesShadowCheckboxAndDynamicElementsWork()
    {
        await using var runtime = new AutoUIRuntime { Options = new(0, 1, 10000) };
        await using var browser = await AutoUIBrowser.Launch(runtime: runtime, headless: true);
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
        var replace = await page.Find(AutoUISelector.Css("#replace"));
        Assert.IsNotNull(replace);
        await replace.Click();
        Assert.AreEqual("New", await replace.GetText());
        var checkbox = await page.Find(AutoUISelector.Label("Choice"));
        Assert.IsNotNull(checkbox);
        await checkbox.Check();
        Assert.IsTrue(await checkbox.IsChecked());
        await checkbox.Uncheck();
        Assert.IsFalse(await checkbox.IsChecked());
        var input = await page.Find(AutoUISelector.Placeholder("Input here"));
        Assert.IsNotNull(input);
        await input.Input("fixture input");
        Assert.AreEqual("fixture input", await native.Locator("input[placeholder]").InputValueAsync());
        Assert.AreEqual("fixture input", await input.GetText());
        Assert.IsTrue(await page.Child(AutoUISelector.Frame("iframe")).Exist(AutoUISelector.Role("button", "Inside frame")));
        Assert.IsTrue(await page.Exist(AutoUISelector.Role("button", "Shadow")));
        Assert.IsNotNull(await page.FindByName("Shadow"));
        var tree = await page.Probe(depth: 6, limit: 2);
        Assert.IsNotNull(tree);
        Assert.HasCount(2, tree.Nodes);
        Assert.IsTrue(tree.Truncated);
        await page.NavigateTo("about:blank");
        Assert.AreEqual("about:blank", await page.GetUrl());
    }

    [TestMethod]
    public async Task TenContextsIsolateCookiesTabsAndDisposal()
    {
        await using var runtime = new AutoUIRuntime { Options = new(0, 0, 10000) };
        await using var browser = await AutoUIBrowser.Launch(runtime: runtime, headless: true);
        Assert.IsNotNull(browser);
        var sessions = new List<(AutoUIBrowser Context, AutoUIBrowserControl Page)>();
        try
        {
            for (var i = 0; i < 10; i++)
            {
                var context = await browser.CreateContext(i == 0 ? ["geolocation"] : null);
                Assert.IsNotNull(context);
                var page = await context.Open("about:blank");
                Assert.IsNotNull(page);
                sessions.Add((context, page));
                await NativePage(runtime, page).RouteAsync("**/*", route =>
                    route.FulfillAsync(new() { ContentType = "text/html", Body = "<title>isolation fixture</title>" }));
            }
            await Task.WhenAll(sessions.Select(async (session, i) =>
            {
                await session.Page.NavigateTo("http://127.0.0.1:1/");
                await session.Page.EvaluateAsync<string>("value => document.cookie = value", $"context={i}");
            }));

            Assert.IsEmpty((await browser.Tabs())!);
            for (var i = 0; i < sessions.Count; i++)
            {
                var (context, page) = sessions[i];
                Assert.AreEqual(page.Id, (await context.Tabs())!.Single().Id);
                Assert.AreEqual($"context={i}", await page.EvaluateAsync<string>("document.cookie"));
                const string Query = "navigator.permissions.query({name:'geolocation'}).then(r => r.state)";
                Assert.AreEqual(i == 0, await page.EvaluateAsync<string>(Query) == "granted");
            }

            await sessions[4].Context.DisposeAsync();
            Assert.IsNull(await sessions[4].Page.GetUrl());
            for (var i = 0; i < sessions.Count; i++)
                if (i != 4) Assert.AreEqual($"context={i}", await sessions[i].Page.EvaluateAsync<string>("document.cookie"));
        }
        finally
        {
            foreach (var (context, _) in sessions) await context.DisposeAsync();
        }
    }

    [TestMethod]
    public async Task GrantPermissionsAfterLaunchAppliesToTheNextDocument()
    {
        await using var runtime = new AutoUIRuntime { Options = new(0, 1, 10000) };
        await using var browser = await AutoUIBrowser.Launch(runtime: runtime, headless: true);
        Assert.IsNotNull(browser, "Edge or Chrome must be installed for browser tests.");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var stop = new CancellationTokenSource();
        var server = Task.Run(async () =>
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    using var client = await listener.AcceptTcpClientAsync(stop.Token);
                    await using var stream = client.GetStream();
                    var request = new byte[8192];
                    var read = await stream.ReadAsync(request, stop.Token);
                    var body = Encoding.UTF8.GetBytes("<!doctype html><title>permission fixture</title>");
                    var headers = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\n" +
                        $"Content-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(headers, stop.Token);
                    await stream.WriteAsync(body, stop.Token);
                }
            }
            catch (OperationCanceledException)
            {
            }
        });
        var page = await browser.Open($"http://127.0.0.1:{port}/");
        Assert.IsNotNull(page);
        var native = NativePage(runtime, page);
        const string Query = "navigator.permissions.query({name:'geolocation'}).then(r => r.state)";
        Assert.AreNotEqual("granted", await native.EvaluateAsync<string>(Query));
        await browser.GrantPermissions(["geolocation"]);
        // The grant belongs to the context; the document that loads after it is the one that sees it,
        // which is why a caller grants and then navigates instead of expecting the open page to change.
        await page.NavigateTo($"http://127.0.0.1:{port}/");
        Assert.AreEqual("granted", await native.EvaluateAsync<string>(Query));
        stop.Cancel();
        listener.Stop();
        await server.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [TestMethod]
    public async Task AmbiguousAndMalformedSelectorsNeverClickArbitraryElement()
    {
        await using var runtime = new AutoUIRuntime { Options = new(0, 1, 3000) };
        await using var browser = await AutoUIBrowser.Launch(runtime: runtime, headless: true);
        Assert.IsNotNull(browser);
        var page = await browser.Open("about:blank");
        Assert.IsNotNull(page);
        var native = NativePage(runtime, page);
        await native.SetContentAsync("<button>Duplicate</button><button>Duplicate</button>");
        Assert.IsNull(await page.Find(AutoUISelector.Text("Duplicate")));
        Assert.IsNotNull(await page.Find(AutoUISelector.Text("Duplicate").Nth(1)));
        await Assert.ThrowsExactlyAsync<ArgumentException>(async () => await page.Find(AutoUISelector.Css("[")));
    }
    [TestMethod]
    public async Task CancelingAnActionabilityWaitNeverClicksLater()
    {
        await using var runtime = new AutoUIRuntime { Options = new(0, 0, 5000) };
        AutoUIOperationDiagnostic? completed = null;
        runtime.OperationCompleted += diagnostic =>
        {
            if (diagnostic.Operation == "Click") completed = diagnostic;
        };
        await using var browser = await AutoUIBrowser.Launch(runtime: runtime, headless: true);
        Assert.IsNotNull(browser);
        var page = await browser.Open("about:blank");
        Assert.IsNotNull(page);
        var native = NativePage(runtime, page);
        await native.SetContentAsync("<button style='display:none' onclick='window.clicked=true'>Later</button>");
        using var cancellation = new CancellationTokenSource(100);
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await page.Click(AutoUISelector.Text("Later")).WithCancellation(cancellation.Token));
        await native.Locator("button").EvaluateAsync("b => b.style.display = 'block'");
        await Task.Delay(300);
        Assert.IsFalse(await native.EvaluateAsync<bool>("!!window.clicked"));
        Assert.IsFalse(completed?.Succeeded);
        Assert.AreEqual(AutoUIDispatchState.NotDispatched, completed?.DispatchState);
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
        await using (var runtime = new AutoUIRuntime { Options = new(0, 0, 10000) })
        {
            var connected = await AutoUIBrowser.Connect($"http://127.0.0.1:{port}", runtime);
            Assert.IsNotNull(connected);
            var tabs = await connected.Tabs();
            Assert.IsNotNull(tabs);
            Assert.IsGreaterThanOrEqualTo(1, tabs.Count);
            await connected.DisposeAsync();
        }
        Assert.IsTrue(external.IsConnected);
        Assert.AreEqual("external fixture", await original.InnerTextAsync("p"));
    }
    [TestMethod]
    public async Task BrowserEvaluateAndNetworkSubscriptionWorkLocally()
    {
        await using var runtime = new AutoUIRuntime { Options = new(0, 1, 10000) };
        await using var browser = await AutoUIBrowser.Launch(runtime: runtime, headless: true);
        Assert.IsNotNull(browser);
        var page = await browser.Open("data:text/html,<title>fixture</title>");
        Assert.IsNotNull(page);
        var native = NativePage(runtime, page);
        var title = await page.EvaluateAsync<string>("() => document.title");
        Assert.AreEqual("fixture", title);

        var requests = new System.Collections.Concurrent.ConcurrentQueue<AutoUIBrowserRequestEvent>();
        await using var subscription = await page.SubscribeNetwork(requests.Enqueue);
        Assert.IsNotNull(subscription);
        await native.EvaluateAsync("() => document.title='trigger'");
        await native.EvaluateAsync("() => { const link=document.createElement('link'); link.rel='stylesheet'; link.href='https://example.invalid/trigger.css'; document.head.append(link); }");
        await SpinUntil(() => requests.Any(r => r.Url.Contains("trigger")));
        await subscription.DisposeAsync();
    }

    [TestMethod]
    public async Task BrowserNetworkSubscriptionCanCaptureSelectedHeadersAndResponseText()
    {
        await using var runtime = new AutoUIRuntime { Options = new(0, 1, 10000) };
        await using var browser = await AutoUIBrowser.Launch(runtime: runtime, headless: true);
        Assert.IsNotNull(browser);
        var page = await browser.Open("about:blank");
        Assert.IsNotNull(page);
        var native = NativePage(runtime, page);

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            for (var index = 0; index < 8; index++)
            {
                using var client = await listener.AcceptTcpClientAsync();
                await using var stream = client.GetStream();
                var requestLine = await ReadRequestLineAsync(stream);
                var isFixture = requestLine.StartsWith("GET /fixture ", StringComparison.Ordinal);
                var body = isFixture
                    ? Encoding.UTF8.GetBytes("""{"ok":true}""")
                    : Encoding.ASCII.GetBytes("<!doctype html><title>fixture</title>");
                var contentType = isFixture ? "application/json" : "text/html";
                var headers = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\n" +
                    $"Content-Type: {contentType}\r\n" +
                    $"Content-Length: {body.Length}\r\n" +
                    "Connection: close\r\n\r\n");
                await stream.WriteAsync(headers);
                await stream.WriteAsync(body);
                if (isFixture)
                    return;
            }
            Assert.Fail("The fixture request was not received.");
        });

        await page.NavigateTo($"http://127.0.0.1:{port}/page");
        var requests = new System.Collections.Concurrent.ConcurrentQueue<AutoUIBrowserRequestEvent>();
        var responses = new System.Collections.Concurrent.ConcurrentQueue<AutoUIBrowserResponseEvent>();
        await using var subscription = await page.SubscribeNetwork(
            requests.Enqueue,
            responses.Enqueue,
            includeResponseText: true,
            includeRequestHeaders: ["accept"]);
        Assert.IsNotNull(subscription);

        await native.EvaluateAsync(
            "(url) => fetch(url, { headers: { Accept: 'application/x-fixture' } }).then(r => r.text())",
            $"http://127.0.0.1:{port}/fixture");
        await SpinUntil(() =>
            requests.Any(request => request.Url.Contains("/fixture")) &&
            responses.Any(response => response.Url.Contains("/fixture") &&
                response.Text == """{"ok":true}"""));

        Assert.AreEqual(
            "application/x-fixture",
            requests.Single(request => request.Url.Contains("/fixture")).Headers?["accept"]);
        await server.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [TestMethod]
    public async Task BrowserFetchSendsGetAndReturnsStatusLocally()
    {
        await using var runtime = new AutoUIRuntime { Options = new(0, 1, 10000) };
        AutoUIOperationDiagnostic? completed = null;
        runtime.OperationCompleted += diagnostic =>
        {
            if (diagnostic.Operation == "SendRequest") completed = diagnostic;
        };
        await using var browser = await AutoUIBrowser.Launch(runtime: runtime, headless: true);
        Assert.IsNotNull(browser);
        var page = await browser.Open("about:blank");
        Assert.IsNotNull(page);

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            await using var stream = client.GetStream();
            var requestLine = await ReadRequestLineAsync(stream);
            var content = Encoding.ASCII.GetBytes("OK");
            var headers = Encoding.ASCII.GetBytes(
                "HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: 2\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(headers);
            await stream.WriteAsync(content);
            Assert.AreEqual("GET /fixture HTTP/1.1", requestLine);
        });

        var result = await page.SendRequest(
            new($"http://127.0.0.1:{port}/fixture", "GET"));
        Assert.IsNotNull(result);
        Assert.AreEqual(200, result.Status);
        Assert.IsTrue(result.Ok);
        Assert.AreEqual("OK", result.Text);
        Assert.IsTrue(completed?.Succeeded);
        Assert.AreEqual(AutoUIDispatchState.Dispatched, completed?.DispatchState);
        await server.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [TestMethod]
    public async Task TimedOutBrowserFetchKeepsAnUnknownDispatchReceipt()
    {
        await using var runtime = new AutoUIRuntime { Options = new(0, 1, 10000) };
        await using var browser = await AutoUIBrowser.Launch(runtime: runtime, headless: true);
        Assert.IsNotNull(browser);
        var page = await browser.Open("about:blank");
        Assert.IsNotNull(page);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            await using var stream = client.GetStream();
            _ = await ReadRequestLineAsync(stream);
            await Task.Delay(TimeSpan.FromSeconds(1));
        });

        var receipt = await page.SendRequestWithReceipt(
                new($"http://127.0.0.1:{port}/slow", "GET", TimeoutMs: 100))
            .Timeout(100);

        Assert.IsNull(receipt.Response);
        Assert.AreEqual(AutoUIDispatchState.Unknown, receipt.DispatchState);
        Assert.AreEqual(FailureKind.Timeout, receipt.FailureKind);
        await server.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [TestMethod]
    public async Task NetworkCallbackDoesNotInheritTheSubscribeOperationBudget()
    {
        await using var runtime = new AutoUIRuntime { Options = new(0, 1, 10000) };
        await using var browser = await AutoUIBrowser.Launch(runtime: runtime, headless: true);
        Assert.IsNotNull(browser);
        var page = await browser.Open("about:blank");
        Assert.IsNotNull(page);
        var native = NativePage(runtime, page);

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            try
            {
                // The page load may also request a favicon; keep serving until the fetch under test
                // has been answered.
                for (var index = 0; index < 8; index++)
                {
                    using var client = await listener.AcceptTcpClientAsync();
                    await using var stream = client.GetStream();
                    using var reader = new StreamReader(
                        stream, Encoding.ASCII, leaveOpen: true);
                    var request = await reader.ReadLineAsync() ?? "";
                    var isPage = request.Contains("/page", StringComparison.Ordinal);
                    var body = Encoding.ASCII.GetBytes(isPage ? "<html>fixture</html>" : "OK");
                    var headers = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 200 OK\r\n" +
                        (isPage ? "Content-Type: text/html\r\n" : "Content-Type: text/plain\r\n") +
                        "Access-Control-Allow-Origin: *\r\n" +
                        $"Content-Length: {body.Length}\r\n" +
                        "Connection: close\r\n\r\n");
                    await stream.WriteAsync(headers);
                    await stream.WriteAsync(body);
                    if (request.Contains("/after", StringComparison.Ordinal))
                        return;
                }
            }
            catch (Exception error) when (
                error is ObjectDisposedException or SocketException)
            {
            }
        });

        await page.NavigateTo($"http://127.0.0.1:{port}/page");

        // The subscription operation gets a short budget, but the pump stays alive. Its callback must
        // not nest the later fetch in the already-expired subscribe budget.
        runtime.Options = new(0, 1, 1000);
        var fetched = new TaskCompletionSource<AutoUIBrowserFetchResult?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        await using var subscription = await page.SubscribeNetwork(
            _ => { },
            response =>
            {
                if (!response.Url.Contains("/trigger", StringComparison.Ordinal))
                    return;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        fetched.TrySetResult(await page.SendRequest(
                            new($"http://127.0.0.1:{port}/after", "GET")));
                    }
                    catch (Exception error)
                    {
                        fetched.TrySetException(error);
                    }
                });
            });
        Assert.IsNotNull(subscription);

        await Task.Delay(1300);
        // An image request is not subject to CORS, so the trigger is observed from about:blank.
        await native.EvaluateAsync(
            "(url) => { const image = new Image(); image.src = url; }",
            $"http://127.0.0.1:{port}/trigger");
        var result = await fetched.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(200, result?.Status);
        await server.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [TestMethod]
    public async Task BrowserFetchRejectsInvalidInput()
    {
        await using var runtime = new AutoUIRuntime { Options = new(0, 1, 10000) };
        await using var browser = await AutoUIBrowser.Launch(runtime: runtime, headless: true);
        Assert.IsNotNull(browser);
        var page = await browser.Open("about:blank");
        Assert.IsNotNull(page);
        var invalidRequest = new AutoUIBrowserFetchRequest("not-a-url", "POST", "{");
        Assert.ThrowsExactly<ArgumentException>(() => invalidRequest.Validate());
    }

    private static async Task<string> ReadRequestLineAsync(NetworkStream stream)
    {
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        var requestLine = await reader.ReadLineAsync() ?? "";
        while (!string.IsNullOrEmpty(await reader.ReadLineAsync()))
        {
        }
        return requestLine;
    }

    [TestMethod]
    public async Task KeepAliveRefreshesOnScheduleAndActivityResetsTimer()
    {
        var clock = new ManualClock();
        await using var runtime = new AutoUIRuntime { Options = new(0, 1, 10000) };
        await using var browser = await AutoUIBrowser.Launch(runtime: runtime, headless: true);
        Assert.IsNotNull(browser);
        var page = await browser.Open("about:blank");
        Assert.IsNotNull(page);
        var checks = 0;
        await using var keepAlive = AutoUIKeepAlive.Start(page, new(
            TimeSpan.FromSeconds(30),
            JitterFraction: 0,
            StatusCheck: _ =>
            {
                checks++;
                return Task.FromResult<bool?>(true);
            }), clock);

        clock.Advance(30000);
        await SpinUntil(() => checks == 1);

        keepAlive.ResetActivity();
        clock.Advance(29999);
        Assert.AreEqual(1, checks);
        clock.Advance(1);
        await SpinUntil(() => checks == 2);
    }
    [TestMethod]
    public async Task FixedHeartbeatSkipsABusyTickWithoutMovingTheNextTick()
    {
        var clock = new ManualClock();
        await using var runtime = new AutoUIRuntime();
        await using var browser = await AutoUIBrowser.Launch(runtime: runtime, headless: true);
        Assert.IsNotNull(browser);
        var page = await browser.Open("about:blank");
        Assert.IsNotNull(page);
        var observed = new TaskCompletionSource<DateTimeOffset>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var keepAlive = AutoUIKeepAlive.Start(page, new(TimeSpan.FromSeconds(30), 0,
            _ => throw new AssertFailedException("Fixed heartbeat must use the cancellable probe."))
        {
            FixedHeartbeat = new(TimeSpan.FromSeconds(15), (_, _) => Task.FromResult<bool?>(true),
                result =>
                {
                    if (result.Status == AutoUIKeepAliveStatus.Healthy)
                        observed.TrySetResult(clock.GetUtcNow());
                    return true;
                })
        }, clock);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var busy = keepAlive.RunOperationAsync(async _ => { await release.Task; return true; });
        try
        {
            clock.Advance(30000);
            await SpinUntil(() => clock.HasTimerAt(60000));
            Assert.IsFalse(observed.Task.IsCompleted);
            clock.Advance(10000);
        }
        finally
        {
            release.TrySetResult();
            await busy;
        }
        keepAlive.ResetActivity();
        clock.Advance(20000);
        Assert.AreEqual(DateTimeOffset.UnixEpoch.AddMinutes(1), await observed.Task.WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [TestMethod]
    public async Task FixedHeartbeatReportsTimeoutOnlyAfterTheProbeExits()
    {
        var clock = new ManualClock();
        await using var runtime = new AutoUIRuntime();
        await using var browser = await AutoUIBrowser.Launch(runtime: runtime, headless: true);
        Assert.IsNotNull(browser);
        var page = await browser.Open("about:blank");
        Assert.IsNotNull(page);
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observed = new TaskCompletionSource<AutoUIKeepAliveResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var probes = 0;
        await using var keepAlive = AutoUIKeepAlive.Start(page, new(TimeSpan.FromSeconds(30), 0,
            _ => throw new AssertFailedException("Fixed heartbeat must use the cancellable probe."))
        {
            FixedHeartbeat = new(TimeSpan.FromSeconds(15), async (_, token) =>
            {
                Interlocked.Increment(ref probes);
                started.TrySetResult(token);
                await release.Task;
                return true;
            }, result => { observed.TrySetResult(result); return false; })
        }, clock);

        try
        {
            clock.Advance(30000);
            var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            clock.Advance(60000);
            Assert.IsTrue(token.IsCancellationRequested);
            Assert.IsFalse(observed.Task.IsCompleted);
            Assert.AreEqual(1, Volatile.Read(ref probes));
        }
        finally
        {
            release.TrySetResult();
        }
        Assert.AreEqual(AutoUIKeepAliveStatus.TimedOut,
            (await observed.Task.WaitAsync(TimeSpan.FromSeconds(3))).Status);
        await SpinUntil(() =>
        {
            try { keepAlive.EnsureHealthy(); return false; }
            catch (AutoUIFailure) { return true; }
        });
    }

    [TestMethod]
    public async Task KeepAliveDroppedLoginFailsLaterOperations()
    {
        var clock = new ManualClock();
        await using var runtime = new AutoUIRuntime { Options = new(0, 1, 10000) };
        await using var browser = await AutoUIBrowser.Launch(runtime: runtime, headless: true);
        Assert.IsNotNull(browser);
        var page = await browser.Open("about:blank");
        Assert.IsNotNull(page);
        var authenticated = true;
        var stopped = new TaskCompletionSource<AutoUIFailure>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        await using var keepAlive = AutoUIKeepAlive.Start(page, new(
            TimeSpan.FromSeconds(30),
            JitterFraction: 0,
            StatusCheck: _ => Task.FromResult<bool?>(authenticated))
        {
            OnStopped = failure => stopped.TrySetResult(failure)
        }, clock);

        authenticated = false;
        clock.Advance(30000);
        await SpinUntil(() =>
        {
            try { keepAlive.EnsureHealthy(); return false; }
            catch (AutoUIFailure) { return true; }
        });
        await Assert.ThrowsExactlyAsync<AutoUIFailure>(async () =>
            await keepAlive.RunOperationAsync(_ => Task.FromResult(true)));
        var stoppedFailure = await stopped.Task.WaitAsync(TimeSpan.FromSeconds(3));
        StringAssert.Contains(stoppedFailure.Message, "Browser login session expired.");
    }
    private static async Task SpinUntil(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++) await Task.Delay(10);
        Assert.IsTrue(condition(), "Asynchronous continuation did not finish.");
    }
    internal static IPage NativePage(AutoUIRuntime runtime, AutoUIBrowserControl page) =>
        runtime.Browsers.Values.SelectMany(c => c.Pages).Single(p => p.Key == page.Selector.Value).Value;
}
