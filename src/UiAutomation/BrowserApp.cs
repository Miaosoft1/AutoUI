using Microsoft.Playwright;
using UiAutomation.Providers;

namespace UiAutomation;

public enum BrowserKind { Auto, Edge, Chrome }

public sealed class BrowserApp : Control, IAsyncDisposable
{
    internal string ConnectionId { get; }
    internal BrowserApp(AutomationRuntime runtime, string id) : base(runtime, Selector.Web("session", id), null, "browser") => ConnectionId = id;
    public static Operation<BrowserApp?> Launch(BrowserKind kind = BrowserKind.Auto, AutomationRuntime? runtime = null, bool headless = false)
    {
        runtime ??= AutomationRuntime.Default;
        return new(runtime, "Launch", "browser", context => BrowserProvider.Launch(kind, headless, context), null);
    }
    public static Operation<BrowserApp?> Connect(string endpoint, AutomationRuntime? runtime = null)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "ws" or "wss"))
            throw new ArgumentException("A CDP HTTP(S) or WebSocket endpoint is required.", nameof(endpoint));
        runtime ??= AutomationRuntime.Default;
        return new(runtime, "Connect", "browser", context => BrowserProvider.Connect(endpoint, context), null);
    }
    public Operation<BrowserControl?> Open(string url) => New<BrowserControl?>("Open", async context =>
    {
        BrowserProvider.ValidateUrl(url);
        var connection = BrowserProvider.Connection(Runtime, ConnectionId);
        context.MarkActionDispatched();
        return await BrowserProvider.Guard(async () =>
        {
            var page = await connection.Context.NewPageAsync();
            var control = connection.Register(Runtime, page);
            // Register ownership before navigating; a navigation failure must never create a second tab.
            await page.GotoAsync(url, new() { Timeout = (float)context.RemainingMs, WaitUntil = WaitUntilState.DOMContentLoaded });
            context.ThrowIfCancellationRequested();
            return control;
        });
    }, null);
    public Operation<IReadOnlyList<BrowserControl>?> Tabs() => New<IReadOnlyList<BrowserControl>?>("Tabs", context =>
    {
        context.ThrowIfCancellationRequested();
        var connection = BrowserProvider.Connection(Runtime, ConnectionId);
        return Task.FromResult<IReadOnlyList<BrowserControl>?>(connection.Browser.Contexts
            .SelectMany(c => c.Pages).Where(p => !p.IsClosed).Select(p => connection.Register(Runtime, p)).ToArray());
    }, null);
    public async ValueTask DisposeAsync()
    {
        if (Runtime.Browsers.TryRemove(ConnectionId, out var connection)) await connection.DisposeAsync();
    }
}

public sealed class BrowserControl : Control
{
    internal BrowserControl(AutomationRuntime runtime, string pageId) : base(runtime, Selector.Web("page", pageId), null, "browser-page") { }
    public Operation NavigateTo(string url)
    {
        BrowserProvider.ValidateUrl(url);
        return new(New("NavigateTo", async context =>
        {
            var node = await Runtime.Resolve(this, context);
            var target = (BrowserTarget)node.Handle;
            context.MarkActionDispatched();
            await BrowserProvider.Guard(async () =>
            {
                await target.Page!.GotoAsync(url, new() { Timeout = (float)context.RemainingMs, WaitUntil = WaitUntilState.DOMContentLoaded });
                return true;
            });
            return true;
        }, false));
    }
    public Operation ClickBySelector(string css) => Click(Selector.Css(css));
}
