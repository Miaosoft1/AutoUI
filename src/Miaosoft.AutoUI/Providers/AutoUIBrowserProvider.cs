using System.Collections.Concurrent;
using System.Drawing;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Microsoft.Playwright;

namespace Miaosoft.AutoUI.Providers;

internal sealed class AutoUIBrowserConnection(IPlaywright? playwright, IBrowser browser, IBrowserContext context, bool owned) : IAsyncDisposable
{
    internal IBrowser Browser { get; } = browser;
    internal IBrowserContext Context { get; } = context;
    internal bool OwnsBrowser { get; } = owned;
    internal bool IsExternal => !OwnsBrowser && playwright is not null;
    internal bool Disposed { get; private set; }
    internal ConcurrentDictionary<string, IPage> Pages { get; } = new();
    private readonly object _registration = new();
    internal AutoUIBrowserControl Register(AutoUIRuntime runtime, IPage page)
    {
        lock (_registration)
        {
            var key = Pages.FirstOrDefault(p => ReferenceEquals(p.Value, page)).Key ?? Guid.NewGuid().ToString("N");
            Pages[key] = page;
            return new(runtime, key);
        }
    }
    public async ValueTask DisposeAsync()
    {
        if (Disposed) return;
        Disposed = true;
        try
        {
            if (Browser.IsConnected)
            {
                if (OwnsBrowser) await Browser.CloseAsync();
                else if (!IsExternal) await Context.CloseAsync();
            }
        }
        finally { playwright?.Dispose(); }
    }
}

internal sealed record AutoUIBrowserTarget(AutoUIBrowserConnection Connection, IPage? Page = null, ILocator? Locator = null, IFrameLocator? Frame = null);

internal sealed class AutoUIBrowserProvider(AutoUIRuntime runtime) : IAutoUIProvider
{
    internal static AutoUIBrowserConnection Connection(AutoUIRuntime runtime, string id) =>
        runtime.Browsers.TryGetValue(id, out var connection) && !connection.Disposed && connection.Browser.IsConnected
            ? connection : throw new AutoUIFailure(FailureKind.Missing, "Browser connection is not available.");
    internal static void ValidateUrl(string url)
    {
        if (url == "about:blank") return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "file" or "data"))
            throw new ArgumentException("Navigation requires an absolute HTTP(S)/file/data URL or about:blank.");
    }
    internal static async Task<T> Guard<T>(Func<Task<T>> action)
    {
        try { return await action(); }
        catch (PlaywrightException error)
        {
            if (error.Message.Contains("Unexpected token", StringComparison.OrdinalIgnoreCase) ||
                error.Message.Contains("not a valid selector", StringComparison.OrdinalIgnoreCase) ||
                error.Message.Contains("Error while parsing selector", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Invalid browser selector.", error);
            var reason = Regex.Replace(error.Message.Split('\n')[0], @"(?:https?|wss?)://\S+", "[url]");
            throw new AutoUIFailure(FailureKind.Failed, $"Browser operation failed: {reason}");
        }
        catch (TimeoutException error)
        {
            // The raw Playwright text names the phase that ran out (stability, hit target, navigation),
            // which is the only way to tell a moving surface from a busy renderer in the run log.
            throw new AutoUIFailure(FailureKind.Timeout, $"Browser operation timed out: {error.Message}");
        }
    }
    private static string Detect(BrowserKind kind)
    {
        var choices = kind switch
        {
            BrowserKind.Auto => new[] { ("msedge", @"Microsoft\Edge\Application\msedge.exe"), ("chrome", @"Google\Chrome\Application\chrome.exe") },
            BrowserKind.Edge => [("msedge", @"Microsoft\Edge\Application\msedge.exe")],
            BrowserKind.Chrome => [("chrome", @"Google\Chrome\Application\chrome.exe")],
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        foreach (var (channel, relative) in choices)
            foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) })
                if (File.Exists(Path.Combine(root, relative))) return channel;
        throw new AutoUIFailure(FailureKind.Missing, "Install Edge or Chrome; no browser will be downloaded automatically.");
    }
    // The user agent Chromium's own headed build sends. Only the platform token has to be composed: it
    // is reduced to major.0.0.0, and the browser's own version is the part that has to match the
    // installed browser, so nothing is pinned that a normal upgrade would invalidate.
    private static string UserAgent(string? version)
    {
        var parts = version?.Split('.');
        var major = parts is { Length: > 0 } && !string.IsNullOrWhiteSpace(parts[0]) ? parts[0] : "140";
        var token = major + ".0.0.0";
        return "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) " +
            $"Chrome/{token} Safari/537.36 Edg/{token}";
    }
    internal static async Task<AutoUIBrowser?> Launch(
        BrowserKind kind,
        bool headless,
        AutoUIOperationContext context,
        IReadOnlyList<string>? permissions = null)
    {
        var channel = Detect(kind);
        var playwright = await Microsoft.Playwright.Playwright.CreateAsync();
        IBrowser? browser = null;
        try
        {
            browser = await context.DispatchAsync(() => Guard(() => playwright.Chromium.LaunchAsync(new()
            {
                Channel = channel, Headless = headless, Timeout = (float)context.RemainingMs,
                Args = ["--no-first-run", "--no-default-browser-check"]
            })));
            var browserContext = await NewContextAsync(browser, permissions);
            context.ThrowIfCancellationRequested();
            var id = Guid.NewGuid().ToString("N");
            context.Runtime.Browsers[id] = new(playwright, browser, browserContext, true);
            return new(context.Runtime, id);
        }
        catch
        {
            try { if (browser is not null) await browser.CloseAsync(); }
            finally { playwright.Dispose(); }
            throw;
        }
    }

    internal static async Task<AutoUIBrowser?> CreateContext(
        string connectionId, AutoUIOperationContext operation, IReadOnlyList<string>? permissions)
    {
        operation.ThrowIfCancellationRequested();
        var host = Connection(operation.Runtime, connectionId);
        if (!host.OwnsBrowser)
            throw new ArgumentException("CreateContext requires the original launched browser.");
        var context = await operation.DispatchAsync(
            () => NewContextAsync(host.Browser, permissions));
        try
        {
            operation.ThrowIfCancellationRequested();
            var id = Guid.NewGuid().ToString("N");
            operation.Runtime.Browsers[id] = new(null, host.Browser, context, false);
            return new(operation.Runtime, id);
        }
        catch
        {
            if (host.Browser.IsConnected) await context.CloseAsync();
            throw;
        }
    }

    private static async Task<IBrowserContext> NewContextAsync(IBrowser browser, IReadOnlyList<string>? permissions)
    {
        var context = await Guard(() => browser.NewContextAsync(new()
        {
            ViewportSize = ViewportSize.NoViewport,
            UserAgent = UserAgent(browser.Version)
        }));
        if (permissions is not { Count: > 0 }) return context;
        try
        {
            await Guard(async () =>
            {
                await context.GrantPermissionsAsync([.. permissions]);
                return true;
            });
            return context;
        }
        catch
        {
            if (browser.IsConnected) await context.CloseAsync();
            throw;
        }
    }

    internal static async Task<AutoUIBrowser?> Connect(string endpoint, AutoUIOperationContext context)
    {
        context.ThrowIfCancellationRequested();
        var playwright = await Microsoft.Playwright.Playwright.CreateAsync();
        try
        {
            var browser = await Guard(() => playwright.Chromium.ConnectOverCDPAsync(endpoint, new() { Timeout = (float)context.RemainingMs }));
            var browserContext = browser.Contexts.FirstOrDefault()
                ?? throw new AutoUIFailure(FailureKind.Unavailable, "The connected browser exposes no context.");
            context.ThrowIfCancellationRequested();
            var id = Guid.NewGuid().ToString("N");
            context.Runtime.Browsers[id] = new(playwright, browser, browserContext, false);
            return new(context.Runtime, id);
        }
        catch { playwright.Dispose(); throw; }
    }

    public Task<IReadOnlyList<AutoUINode>> Find(AutoUISelector selector, AutoUINode? parent, AutoUIOperationContext context) => Guard<IReadOnlyList<AutoUINode>>(async () =>
    {
        context.ThrowIfCancellationRequested();
        if (selector.Method == "session")
        {
            var connection = Connection(runtime, selector.Value);
            return [new(ProviderKind.Browser, new AutoUIBrowserTarget(connection), "Browser", Capabilities: ["Open", "Tabs"])];
        }
        if (selector.Method == "page")
        {
            foreach (var connection in runtime.Browsers.Values)
                if (!connection.Disposed && connection.Browser.IsConnected && connection.Pages.TryGetValue(selector.Value, out var page) && !page.IsClosed)
                    return [new(ProviderKind.Browser, new AutoUIBrowserTarget(connection, page), "Page", Capabilities: ["NavigateTo", "Find", "Url"])];
            return [];
        }
        if (parent?.Handle is not AutoUIBrowserTarget target || target.Page is null)
            throw new ArgumentException("DOM selectors require a browser page/element/frame scope.");
        if (selector.Method == "url")
            return selector.Matches(target.Page.Url, selector.Value) ? [parent] : [];
        var locator = Locate(target, selector);
        if (selector.VisibleOnly) locator = locator.Filter(new() { Visible = true });
        var count = await locator.CountAsync();
        if (count > 10000) throw new AutoUIFailure(FailureKind.Ambiguous, "AutoUISelector scope exceeds 10000 nodes.");
        var nodes = new List<AutoUINode>();
        for (var i = 0; i < count; i++)
        {
            context.ThrowIfCancellationRequested();
            var item = locator.Nth(i);
            if (selector.Method == "frame")
            {
                nodes.Add(new(ProviderKind.Browser, target with { Locator = null, Frame = item.ContentFrame }, "Frame"));
                continue;
            }
            var box = await item.BoundingBoxAsync(new() { Timeout = (float)context.RemainingMs });
            nodes.Add(new(ProviderKind.Browser, target with { Locator = item },
                Bounds: box is null ? Rectangle.Empty : new((int)box.X, (int)box.Y, (int)box.Width, (int)box.Height),
                Capabilities: ["Click", "Input", "Check", "Text"]));
        }
        return nodes;
    });

    public string Identify(AutoUINode node)
    {
        var target = (AutoUIBrowserTarget)node.Handle;
        var connection = runtime.Browsers.FirstOrDefault(pair => ReferenceEquals(pair.Value, target.Connection)).Key ?? "";
        var page = target.Page is null ? "" :
            target.Connection.Pages.FirstOrDefault(pair => ReferenceEquals(pair.Value, target.Page)).Key ?? "";
        return $"connection={connection};page={page};selector={node.AutomationId}";
    }

    private static ILocator Locate(AutoUIBrowserTarget target, AutoUISelector selector)
    {
        var root = target.Locator;
        var frame = target.Frame;
        var page = target.Page!;
        ILocator Css(string css) => root is not null ? root.Locator(css) : frame is not null ? frame.Locator(css) : page.Locator(css);
        if (selector.Method is "css" or "frame") return Css(selector.Value);
        if (selector.Method == "xpath") return Css("xpath=" + selector.Value);
        if (selector.Method == "role")
        {
            if (!Enum.TryParse<AriaRole>(selector.Value, true, out var role)) throw new ArgumentException("Unknown ARIA role.");
            return root is not null ? root.GetByRole(role, new() { Name = selector.Name, Exact = true })
                : frame is not null ? frame.GetByRole(role, new() { Name = selector.Name, Exact = true })
                : page.GetByRole(role, new() { Name = selector.Name, Exact = true });
        }
        if (selector.Method == "label") return root is not null ? root.GetByLabel(selector.Value, new() { Exact = true })
            : frame is not null ? frame.GetByLabel(selector.Value, new() { Exact = true }) : page.GetByLabel(selector.Value, new() { Exact = true });
        if (selector.Method == "placeholder") return root is not null ? root.GetByPlaceholder(selector.Value, new() { Exact = true })
            : frame is not null ? frame.GetByPlaceholder(selector.Value, new() { Exact = true }) : page.GetByPlaceholder(selector.Value, new() { Exact = true });
        if (selector.Method == "text")
        {
            if (selector.Match is MatchMode.Regex or MatchMode.StartsWith)
            {
                var regex = new Regex(selector.Match == MatchMode.Regex ? selector.Value : "^" + Regex.Escape(selector.Value), RegexOptions.None, TimeSpan.FromSeconds(1));
                return root is not null ? root.GetByText(regex) : frame is not null ? frame.GetByText(regex) : page.GetByText(regex);
            }
            var exact = selector.Match == MatchMode.Exact;
            return root is not null ? root.GetByText(selector.Value, new() { Exact = exact })
                : frame is not null ? frame.GetByText(selector.Value, new() { Exact = exact }) : page.GetByText(selector.Value, new() { Exact = exact });
        }
        throw new ArgumentException($"Unsupported DOM selector method: {selector.Method}");
    }

    public Task Act(AutoUINode node, UiAction action, string? value, AutoUIOperationContext context) => Guard(async () =>
    {
        context.ThrowIfCancellationRequested();
        var target = (AutoUIBrowserTarget)node.Handle;
        var timeout = (float)context.RemainingMs;
        if (action == UiAction.Show)
        {
            await context.Runtime.InputGate.WaitAsync(context.Cancellation);
            try
            {
                if (target.Page is not null)
                    await context.DispatchAsync(() => target.Page.BringToFrontAsync());
                var window = await NativeIdentity(target.Connection, context);
                await context.DispatchAsync(() =>
                {
                    AutoUINativeWindow.Show(window);
                    return Task.CompletedTask;
                });
            }
            finally { context.Runtime.InputGate.Release(); }
            return true;
        }
        // An in-tab operation only has to make its page active inside the browser; activating the
        // native window is an out-of-tab operation and would steal the operator's focus.
        if (action == UiAction.ShowTab)
        {
            await context.Runtime.InputGate.WaitAsync(context.Cancellation);
            try
            {
                if (target.Page is not null)
                    await context.DispatchAsync(() => target.Page.BringToFrontAsync());
            }
            finally { context.Runtime.InputGate.Release(); }
            return true;
        }
        if (action == UiAction.PressKey && target.Locator is null)
        {
            throw new AutoUIFailure(FailureKind.Unsupported, "Scope PressKey to an element; page keyboard dispatch requires a verified focus target.");
        }
        var locator = target.Locator ?? throw new AutoUIFailure(FailureKind.Unsupported, "Select a DOM element first.");
        // Waiting is a non-committing phase. Cancellation here can never dispatch a delayed click.
        if (action == UiAction.Click)
            await locator.ClickAsync(new() { Trial = true, Timeout = timeout }).WaitAsync(context.Cancellation);
        else if (action is UiAction.Check or UiAction.Uncheck)
            await locator.SetCheckedAsync(action == UiAction.Check, new() { Trial = true, Timeout = timeout }).WaitAsync(context.Cancellation);
        else if (action == UiAction.Hover)
            await locator.HoverAsync(new() { Trial = true, Timeout = timeout }).WaitAsync(context.Cancellation);
        else
            await locator.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = timeout }).WaitAsync(context.Cancellation);
        context.ThrowIfCancellationRequested();
        // Do not re-enter a long actionability wait after the non-committing phase.
        timeout = (float)Math.Min(250, context.RemainingMs);
        await context.DispatchAsync(async () =>
        {
            switch (action)
            {
                case UiAction.Click: await locator.ClickAsync(new() { Timeout = timeout }); break;
                case UiAction.Input: await locator.FillAsync(value!, new() { Timeout = timeout }); break;
                case UiAction.TypeText: await locator.PressSequentiallyAsync(value!, new() { Timeout = timeout }); break;
                case UiAction.Check: await locator.SetCheckedAsync(true, new() { Timeout = timeout }); break;
                case UiAction.Uncheck: await locator.SetCheckedAsync(false, new() { Timeout = timeout }); break;
                case UiAction.Select: await locator.SelectOptionAsync(value ?? "", new() { Timeout = timeout }); break;
                case UiAction.Hover: await locator.HoverAsync(new() { Timeout = timeout }); break;
                case UiAction.PressKey: await locator.PressAsync(value!, new() { Timeout = timeout }); break;
                default: throw new AutoUIFailure(FailureKind.Unsupported, $"Unsupported browser action {action}.");
            }
            return true;
        });
        return true;
    });

    private static async Task<AutoUIWindowIdentity> NativeIdentity(AutoUIBrowserConnection connection, AutoUIOperationContext context)
    {
        var session = await connection.Browser.NewBrowserCDPSessionAsync();
        try
        {
            var response = await session.SendAsync("SystemInfo.getProcessInfo");
            var process = response?.GetProperty("processInfo").EnumerateArray().FirstOrDefault(p => p.GetProperty("type").GetString() == "browser");
            if (process is not { } info || !info.TryGetProperty("id", out var id))
                throw new AutoUIFailure(FailureKind.Unsupported, "CDP did not expose a local browser process.");
            var pid = id.GetInt32();
            context.ThrowIfCancellationRequested();
            var windows = AutoUINativeWindow.Find(AutoUISelector.Window(className: "Chrome_WidgetWin_1")).Where(w => w.ProcessId == pid).ToArray();
            if (windows.Length != 1) throw new AutoUIFailure(FailureKind.Ambiguous, "Cannot uniquely map browser to a local native window.");
            return windows[0];
        }
        finally { await session.DetachAsync(); }
    }
    internal static Task<T?> EvaluateAsync<T>(
        AutoUINode node,
        string expression,
        object? arg,
        AutoUIOperationContext context) => Guard<T?>(async () =>
    {
        context.ThrowIfCancellationRequested();
        var target = (AutoUIBrowserTarget)node.Handle;
        if (target.Page is null)
            throw new AutoUIFailure(FailureKind.Unsupported, "Evaluate requires a browser tab.");
        var timeout = (float)context.RemainingMs;
        var result = arg is null
            ? await target.Page.EvaluateAsync<T>(expression)
            : await target.Page.EvaluateAsync<T>(expression, arg);
        context.ThrowIfCancellationRequested();
        return result;
    });
    internal static Task<string?> Html(
        AutoUINode node,
        AutoUIOperationContext context) => Guard<string?>(async () =>
    {
        context.ThrowIfCancellationRequested();
        var target = (AutoUIBrowserTarget)node.Handle;
        if (target.Locator is not null)
            return await target.Locator.EvaluateAsync<string>("element => element.outerHTML");
        if (target.Page is null)
            throw new AutoUIFailure(FailureKind.Unsupported, "HTML requires a browser tab.");
        return await target.Page.EvaluateAsync<string>(
            """
            () => {
              const parts = ['<!-- document:main -->',
                document.documentElement ? document.documentElement.outerHTML : ''];
              for (const frame of document.querySelectorAll('iframe')) {
                try {
                  const doc = frame.contentDocument;
                  if (doc && doc.documentElement)
                    parts.push('<!-- frame:' + (frame.src || 'about:blank') + ' -->',
                      doc.documentElement.outerHTML);
                } catch (ignored) {
                  parts.push('<!-- frame inaccessible:' + (frame.src || '') + ' -->');
                }
              }
              for (const host of document.querySelectorAll('*')) {
                if (!host.shadowRoot) continue;
                parts.push('<!-- shadow:' +
                  (host.getAttribute('data-wujie-id') || host.tagName.toLowerCase()) + ' -->',
                  host.shadowRoot.innerHTML);
              }
              return parts.join('\n');
            }
            """);
    });
    internal static Task<AutoUIBrowserNetworkSubscription?> SubscribeNetworkAsync(
        AutoUINode node,
        Action<AutoUIBrowserRequestEvent> onRequest,
        Action<AutoUIBrowserResponseEvent>? onResponse,
        Action<AutoUIBrowserWebSocketEvent>? onWebSocket,
        bool includePostData,
        bool includeResponseText,
        IReadOnlyCollection<string>? includeRequestHeaders,
        Func<string, bool>? requestFilter,
        Func<string, bool>? responseFilter,
        AutoUIOperationContext context) => Guard<AutoUIBrowserNetworkSubscription?>(async () =>
    {
        context.ThrowIfCancellationRequested();
        var target = (AutoUIBrowserTarget)node.Handle;
        if (target.Page is null)
            throw new AutoUIFailure(FailureKind.Unsupported, "Network subscription requires a browser tab.");
        var page = target.Page;
        var requestHeaders = includeRequestHeaders is null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(includeRequestHeaders, StringComparer.OrdinalIgnoreCase);
        var responses = Channel.CreateUnbounded<IResponse>();
        var disposed = 0;

        void Request(object? sender, IRequest request)
        {
            if (context.Cancellation.IsCancellationRequested || Volatile.Read(ref disposed) != 0)
                return;
            if (requestFilter is not null && !requestFilter(request.Url))
                return;
            var capturedHeaders = requestHeaders.Count == 0
                ? null
                : request.Headers
                    .Where(pair => requestHeaders.Contains(pair.Key))
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
            onRequest(new(request.Method, request.Url,
                includePostData ? request.PostData : null,
                request.ResourceType,
                capturedHeaders));
        }
        void Response(object? sender, IResponse response)
        {
            if (context.Cancellation.IsCancellationRequested || Volatile.Read(ref disposed) != 0)
                return;
            if (responseFilter is not null && !responseFilter(response.Url))
                return;
            responses.Writer.TryWrite(response);
        }
        void WebSocket(object? sender, IWebSocket socket)
        {
            if (onWebSocket is null) return;
            socket.FrameReceived += (_, frame) =>
            {
                if (!context.Cancellation.IsCancellationRequested)
                    onWebSocket(new(socket.Url, "received", frame.Text, frame.Binary));
            };
            socket.FrameSent += (_, frame) =>
            {
                if (!context.Cancellation.IsCancellationRequested)
                    onWebSocket(new(socket.Url, "sent", frame.Text, frame.Binary));
            };
        }

        page.Request += Request;
        if (onResponse is not null) page.Response += Response;
        page.WebSocket += WebSocket;
        var responsePump = onResponse is null
            ? Task.CompletedTask
            : Task.Run(async () =>
            {
                // This pump lives as long as the tab, while the subscribe operation that created it
                // ends after its own timeout. Without clearing the captured context every callback
                // would nest its browser operations in an almost-expired budget; a block dispatched
                // minutes after the subscription then fails in milliseconds with a timeout.
                context.Runtime.CurrentOperation = null;
                await foreach (var response in responses.Reader.ReadAllAsync())
                {
                    string? text = null;
                    string? diagnostic = null;
                    if (includeResponseText)
                    {
                        try
                        {
                            text = await response.TextAsync();
                        }
                        catch (Exception error) when (error is PlaywrightException or TimeoutException)
                        {
                            diagnostic = $"{error.GetType().Name}: {error.Message}";
                        }
                    }
                    if (Volatile.Read(ref disposed) == 0 || !responses.Reader.Completion.IsCompleted)
                        onResponse(new(response.Url, response.Status, response.Ok, text, diagnostic));
                }
            });
        context.ThrowIfCancellationRequested();
        return new AutoUIBrowserNetworkSubscription(async () =>
        {
            page.Request -= Request;
            if (onResponse is not null) page.Response -= Response;
            page.WebSocket -= WebSocket;
            Volatile.Write(ref disposed, 1);
            responses.Writer.TryComplete();
            await responsePump;
        });
    });
    internal static Task<AutoUIBrowserFetchResult?> SendRequestAsync(
        AutoUINode node,
        AutoUIBrowserFetchRequest request,
        AutoUIOperationContext context) => Guard<AutoUIBrowserFetchResult?>(async () =>
    {
        context.ThrowIfCancellationRequested();
        var target = (AutoUIBrowserTarget)node.Handle;
        if (target.Page is null)
            throw new AutoUIFailure(FailureKind.Unsupported, "Browser fetch requires a browser tab.");
        var timeout = (float)Math.Min(request.TimeoutMs, context.RemainingMs);
        var options = new APIRequestContextOptions
        {
            Method = request.Method,
            DataString = request.JsonBody,
            Headers = request.Headers?.ToDictionary(pair => pair.Key, pair => pair.Value),
            Timeout = timeout,
            FailOnStatusCode = false
        };
        var response = await context.DispatchAsync(() =>
            target.Page.APIRequest.FetchAsync(request.Url, options)
                .WaitAsync(context.Cancellation));
        context.ThrowIfCancellationRequested();
        return new(response.Status, response.Ok, await response.TextAsync());
    });
    public Task<object?> Read(AutoUINode node, UiProperty property, AutoUIOperationContext context) => Guard<object?>(async () =>
    {
        context.ThrowIfCancellationRequested();
        var target = (AutoUIBrowserTarget)node.Handle;
        if (property == UiProperty.Url) return target.Page?.Url;
        var locator = target.Locator ?? throw new AutoUIFailure(FailureKind.Unsupported, "Select a DOM element first.");
        var timeout = (float)context.RemainingMs;
        return property switch
        {
            UiProperty.Text => await locator.EvaluateAsync<string>("e => e.matches('input,textarea,select') ? e.value : (e.innerText ?? e.textContent ?? '')",
                options: new() { Timeout = timeout }),
            UiProperty.Checked => await locator.IsCheckedAsync(new() { Timeout = timeout }),
            UiProperty.Enabled => await locator.IsEnabledAsync(new() { Timeout = timeout }),
            UiProperty.Visible => await locator.IsVisibleAsync(),
            UiProperty.Selected => await locator.GetAttributeAsync("aria-selected", new() { Timeout = timeout }) switch
            { "true" => true, "false" => false, _ => throw new AutoUIFailure(FailureKind.Unsupported, "Element does not expose aria-selected.") },
            _ => throw new AutoUIFailure(FailureKind.Unsupported, $"Unsupported DOM property {property}.")
        };
    });
    public Task<IReadOnlyList<AutoUIProbeNode>> Tree(AutoUINode node, int depth, int limit, AutoUIOperationContext context) => Guard<IReadOnlyList<AutoUIProbeNode>>(async () =>
    {
        context.ThrowIfCancellationRequested();
        var target = (AutoUIBrowserTarget)node.Handle;
        if (target.Page is null) throw new AutoUIFailure(FailureKind.Unsupported, "Choose a browser tab for DOM probing.");
        var root = target.Locator ?? (target.Frame is null ? target.Page.Locator("html") : target.Frame.Locator("html"));
        var json = await root.EvaluateAsync<JsonElement>("""
            (root, options) => {
              const output = [];
              function walk(node, depth) {
                if (depth > options.depth || output.length >= options.limit) return;
                const r = node.getBoundingClientRect();
                output.push({ name: node.getAttribute('aria-label') || node.getAttribute('placeholder') || node.tagName,
                  id: node.id, role: node.getAttribute('role') || node.tagName.toLowerCase(),
                  x: Math.round(r.x), y: Math.round(r.y), width: Math.round(r.width), height: Math.round(r.height), depth });
                for (const child of node.children) { walk(child, depth + 1); if (output.length >= options.limit) break; }
                if (node.shadowRoot) for (const child of node.shadowRoot.children) {
                  walk(child, depth + 1); if (output.length >= options.limit) break;
                }
              }
              walk(root, 0); return output;
            }
            """, new { depth, limit });
        return json.EnumerateArray().Select(e => new AutoUIProbeNode("Browser", e.GetProperty("name").GetString()!,
            e.GetProperty("id").GetString()!, e.GetProperty("role").GetString()!,
            new(e.GetProperty("x").GetInt32(), e.GetProperty("y").GetInt32(), e.GetProperty("width").GetInt32(), e.GetProperty("height").GetInt32()),
            ["DOM"], e.GetProperty("depth").GetInt32())).ToArray();
    });
    internal static Task<Bitmap> Screenshot(AutoUINode node, AutoUIOperationContext context) => Guard(async () =>
    {
        var target = (AutoUIBrowserTarget)node.Handle;
        var bytes = target.Locator is not null
            ? await target.Locator.ScreenshotAsync(new() { Timeout = (float)context.RemainingMs })
            : await target.Page!.ScreenshotAsync(new() { Timeout = (float)context.RemainingMs });
        using var stream = new MemoryStream(bytes);
        using var image = new Bitmap(stream);
        return new Bitmap(image);
    });
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
