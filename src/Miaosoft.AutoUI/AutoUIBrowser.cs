using Microsoft.Playwright;
using Miaosoft.AutoUI.Providers;

namespace Miaosoft.AutoUI;

public enum BrowserKind { Auto, Edge, Chrome }

public sealed class AutoUIBrowser : AutoUIControl, IAsyncDisposable
{
    internal string ConnectionId { get; }
    internal AutoUIBrowser(AutoUIRuntime runtime, string id) : base(runtime, AutoUISelector.Web("session", id), null, "browser") => ConnectionId = id;
    /// <summary>
    /// Launches a dedicated browser and context. Permissions are granted on that context before any tab
    /// is opened, so a page behaves the same whether the browser is headed or headless. A permission
    /// that must not shape the page the operator authorizes on belongs in
    /// <see cref="GrantPermissions"/> instead, which applies it after that page has done its job.
    /// </summary>
    public static AutoUIOperation<AutoUIBrowser?> Launch(
        BrowserKind kind = BrowserKind.Auto,
        AutoUIRuntime? runtime = null,
        bool headless = false,
        IReadOnlyList<string>? permissions = null)
    {
        runtime ??= AutoUIRuntime.Default;
        return new(runtime, "Launch", "browser",
            context => AutoUIBrowserProvider.Launch(kind, headless, context, permissions), null);
    }

    /// <summary>
    /// Creates a fresh context in this launched browser with its own tabs, cookies and permissions.
    /// Disposing it closes only that context. Keep the original browser alive until its contexts finish.
    /// </summary>
    public AutoUIOperation<AutoUIBrowser?> CreateContext(IReadOnlyList<string>? permissions = null) =>
        New<AutoUIBrowser?>("CreateContext", context =>
            AutoUIBrowserProvider.CreateContext(ConnectionId, context, permissions), null);
    /// <summary>
    /// Grants permissions on this session's context after launch. A document keeps the permission state
    /// it loaded with, so the caller navigates the tab again when the page has to see the new grant;
    /// the dedicated context is the only one affected.
    /// </summary>
    public AutoUIOperation GrantPermissions(IReadOnlyList<string> permissions)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        if (permissions.Count == 0)
            throw new ArgumentException("At least one permission is required.", nameof(permissions));
        return new(New<bool>("GrantPermissions", async context =>
        {
            var connection = AutoUIBrowserProvider.Connection(Runtime, ConnectionId);
            await context.DispatchAsync(async () => await AutoUIBrowserProvider.Guard(async () =>
            {
                await connection.Context.GrantPermissionsAsync([.. permissions]);
                return true;
            }));
            context.ThrowIfCancellationRequested();
            return true;
        }, false));
    }
    public static AutoUIOperation<AutoUIBrowser?> Connect(string endpoint, AutoUIRuntime? runtime = null)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "ws" or "wss"))
            throw new ArgumentException("A CDP HTTP(S) or WebSocket endpoint is required.", nameof(endpoint));
        runtime ??= AutoUIRuntime.Default;
        return new(runtime, "Connect", "browser", context => AutoUIBrowserProvider.Connect(endpoint, context), null);
    }
    public AutoUIOperation<AutoUIBrowserControl?> Open(string url) => New<AutoUIBrowserControl?>("Open", async context =>
    {
        AutoUIBrowserProvider.ValidateUrl(url);
        var connection = AutoUIBrowserProvider.Connection(Runtime, ConnectionId);
        return await AutoUIBrowserProvider.Guard(async () =>
        {
            var page = await context.DispatchAsync(() => connection.Context.NewPageAsync());
            var control = connection.Register(Runtime, page);
            // Register ownership before navigating; a navigation failure must never create a second tab.
            await context.DispatchAsync(() => page.GotoAsync(url, new()
            {
                Timeout = (float)context.RemainingMs,
                WaitUntil = WaitUntilState.DOMContentLoaded
            }));
            context.ThrowIfCancellationRequested();
            return control;
        });
    }, null);
    public AutoUIOperation<IReadOnlyList<AutoUIBrowserControl>?> Tabs() => New<IReadOnlyList<AutoUIBrowserControl>?>("Tabs", context =>
    {
        context.ThrowIfCancellationRequested();
        var connection = AutoUIBrowserProvider.Connection(Runtime, ConnectionId);
        var pages = connection.IsExternal
            ? connection.Browser.Contexts.SelectMany(c => c.Pages)
            : connection.Context.Pages;
        return Task.FromResult<IReadOnlyList<AutoUIBrowserControl>?>(pages
            .Where(p => !p.IsClosed).Select(p => connection.Register(Runtime, p)).ToArray());
    }, null);
    public async ValueTask DisposeAsync()
    {
        if (Runtime.Browsers.TryRemove(ConnectionId, out var connection)) await connection.DisposeAsync();
    }
}

public sealed class AutoUIBrowserControl : AutoUIControl
{
    internal AutoUIBrowserControl(AutoUIRuntime runtime, string pageId) : base(runtime, AutoUISelector.Web("page", pageId), null, "browser-page") { }
    /// <summary>
    /// Brings this tab to the front inside the browser without showing or activating the native window.
    /// Use it for page-only work; use ShowIfNotShowing only when the operation needs the window itself.
    /// </summary>
    public AutoUIOperation<bool> ShowTab() => New("ShowTab", async context =>
    {
        var node = await Runtime.Resolve(this, context);
        await Runtime.Provider(node.Provider).Act(node, UiAction.ShowTab, null, context);
        return true;
    }, false);
    public AutoUIOperation<T?> EvaluateAsync<T>(string expression, object? arg = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        return New<T?>("Evaluate", async context =>
        {
            var node = await Runtime.Resolve(this, context);
            return await AutoUIBrowserProvider.EvaluateAsync<T>(node, expression, arg, context);
        }, default);
    }
    /// <summary>
    /// Subscribes to the current page. Request bodies, selected request headers and response text are
    /// opt-in; URL filters run before the corresponding event is collected or read.
    /// </summary>
    public AutoUIOperation<AutoUIBrowserNetworkSubscription?> SubscribeNetwork(
        Action<AutoUIBrowserRequestEvent> onRequest,
        Action<AutoUIBrowserResponseEvent>? onResponse = null,
        Action<AutoUIBrowserWebSocketEvent>? onWebSocket = null,
        bool includePostData = false,
        bool includeResponseText = false,
        IReadOnlyCollection<string>? includeRequestHeaders = null,
        Func<string, bool>? requestFilter = null,
        Func<string, bool>? responseFilter = null)
    {
        ArgumentNullException.ThrowIfNull(onRequest);
        return New<AutoUIBrowserNetworkSubscription?>("SubscribeNetwork", async context =>
        {
            var node = await Runtime.Resolve(this, context);
            return await AutoUIBrowserProvider.SubscribeNetworkAsync(
                node, onRequest, onResponse, onWebSocket, includePostData, includeResponseText,
                includeRequestHeaders, requestFilter, responseFilter, context);
        }, null);
    }
    public AutoUIOperation<AutoUIBrowserFetchResult?> SendRequest(
        AutoUIBrowserFetchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        return New<AutoUIBrowserFetchResult?>("SendRequest", async context =>
        {
            var node = await Runtime.Resolve(this, context);
            return await AutoUIBrowserProvider.SendRequestAsync(node, request, context);
        }, null);
    }
    public AutoUIOperation<AutoUIBrowserFetchReceipt> SendRequestWithReceipt(
        AutoUIBrowserFetchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        return New<AutoUIBrowserFetchReceipt>("SendRequestReceipt", async context =>
        {
            try
            {
                var node = await Runtime.Resolve(this, context);
                var response = await AutoUIBrowserProvider.SendRequestAsync(node, request, context);
                return new AutoUIBrowserFetchReceipt(context.DispatchState, response);
            }
            catch (AutoUIFailure error)
            {
                return new AutoUIBrowserFetchReceipt(
                    context.DispatchState,
                    null,
                    error.Kind,
                    error.Message);
            }
            catch (OperationCanceledException error) when (
                context.DispatchState != AutoUIDispatchState.NotDispatched)
            {
                return new AutoUIBrowserFetchReceipt(
                    context.DispatchState,
                    null,
                    FailureKind.Timeout,
                    error.Message);
            }
        }, new AutoUIBrowserFetchReceipt(
            AutoUIDispatchState.NotDispatched,
            null,
            FailureKind.Unavailable,
            "The browser request did not complete."));
    }
    public AutoUIOperation NavigateTo(string url)
    {
        AutoUIBrowserProvider.ValidateUrl(url);
        return new(New("NavigateTo", async context =>
        {
            var node = await Runtime.Resolve(this, context);
            var target = (AutoUIBrowserTarget)node.Handle;
            await AutoUIBrowserProvider.Guard(async () =>
            {
                await context.DispatchAsync(() => target.Page!.GotoAsync(url, new()
                {
                    Timeout = (float)context.RemainingMs,
                    WaitUntil = WaitUntilState.DOMContentLoaded
                }));
                return true;
            });
            return true;
        }, false));
    }
    public AutoUIOperation<bool> Reload() => New("Reload", async context =>
    {
        var node = await Runtime.Resolve(this, context);
        var target = (AutoUIBrowserTarget)node.Handle;
        if (target.Page is null)
            throw new AutoUIFailure(FailureKind.Unsupported, "Reload requires a browser tab.");
        await AutoUIBrowserProvider.Guard(async () =>
        {
            await context.DispatchAsync(() => target.Page.ReloadAsync(new()
            {
                Timeout = (float)context.RemainingMs,
                WaitUntil = WaitUntilState.DOMContentLoaded
            }));
            return true;
        });
        return true;
    }, false);
    public AutoUIOperation<bool> Close() => New("Close", async context =>
    {
        var node = await Runtime.Resolve(this, context);
        var target = (AutoUIBrowserTarget)node.Handle;
        if (target.Page is null)
            throw new AutoUIFailure(FailureKind.Unsupported, "Close requires a browser tab.");
        await AutoUIBrowserProvider.Guard(async () =>
        {
            await context.DispatchAsync(() => target.Page.CloseAsync());
            return true;
        });
        return true;
    }, false);
    // Overrides the tab viewport with the browser's own device-metrics emulation. A page laid out for a
    // fixed minimum size (a 1080p console) then fits a display whose CSS viewport is smaller, without
    // touching the page styles: the browser scales the whole tab, exactly like a browser zoom level.
    public AutoUIOperation<bool> SetViewport(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        return New("SetViewport", async context =>
        {
            var node = await Runtime.Resolve(this, context);
            var target = (AutoUIBrowserTarget)node.Handle;
            if (target.Page is null)
                throw new AutoUIFailure(FailureKind.Unsupported, "SetViewport requires a browser tab.");
            await AutoUIBrowserProvider.Guard(async () =>
            {
                await context.DispatchAsync(() => target.Page.SetViewportSizeAsync(width, height));
                return true;
            });
            return true;
        }, false);
    }
    public AutoUIOperation ClickBySelector(string css) => Click(AutoUISelector.Css(css));
}
