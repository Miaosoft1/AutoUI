using System.Collections.Concurrent;
using Miaosoft.AutoUI.Providers;
using AutoUINativeWindow = Miaosoft.AutoUI.Providers.AutoUINativeWindow;

namespace Miaosoft.AutoUI;

public sealed class AutoUIRuntime : IAsyncDisposable
{
    private readonly Dictionary<ProviderKind, IAutoUIProvider> _providers = [];
    private readonly AsyncLocal<AutoUIOperationContext?> _operation = new();
    private readonly CancellationTokenSource _shutdown = new();
    private bool _disposed;
    private AutoUIRetryOptions _options = new();
    private static readonly AsyncLocal<AutoUIRuntime?> Ambient = new();
    private static readonly Lazy<AutoUIRuntime> Fallback = new(() => new());
    public static AutoUIRuntime Default => Ambient.Value ?? Fallback.Value;
    public AutoUIRetryOptions Options { get => _options; set => _options = value.Validate(); }
    public TimeProvider Clock { get; }
    public CancellationToken Cancellation => _shutdown.Token;
    public event Action<AutoUIDiagnostic>? Diagnostic;
    public event Action<AutoUIOperationDiagnostic>? OperationCompleted;
    public long FailureCount => Interlocked.Read(ref _failureCount);
    private long _failureCount;
    internal SemaphoreSlim InputGate { get; } = new(1, 1);
    internal AutoUIOperationContext? CurrentOperation { get => _operation.Value; set => _operation.Value = value; }
    public AutoUIOperationContext CurrentContext() => CurrentOperation
        ?? throw new InvalidOperationException("A status delegate must run inside AutoUIControl.Check.");
    internal ConcurrentDictionary<string, AutoUIBrowserConnection> Browsers { get; } = new();

    public AutoUIRuntime(TimeProvider? clock = null, bool installProviders = true)
    {
        Clock = clock ?? TimeProvider.System;
        if (!installProviders) return;
        var desktop = new AutoUIDesktopProvider();
        Register(ProviderKind.Window, desktop);
        Register(ProviderKind.Uia, desktop);
        var visual = new AutoUIVisualProvider();
        Register(ProviderKind.Ocr, visual);
        Register(ProviderKind.Point, visual);
        Register(ProviderKind.Browser, new AutoUIBrowserProvider(this));
    }
    public IDisposable UseAsCurrent()
    {
        ThrowIfDisposed();
        var previous = Ambient.Value;
        Ambient.Value = this;
        return new AutoUIRuntimeScope(previous);
    }
    private sealed class AutoUIRuntimeScope(AutoUIRuntime? previous) : IDisposable
    {
        public void Dispose() => Ambient.Value = previous;
    }

    public void Register(ProviderKind kind, IAutoUIProvider provider)
    {
        ThrowIfDisposed();
        _providers[kind] = provider;
    }
    internal IAutoUIProvider Provider(ProviderKind kind) => _providers.TryGetValue(kind, out var provider)
        ? provider : throw new AutoUIFailure(FailureKind.Unsupported, $"Provider {kind} is not installed.");
    // Diagnostics are reported through the event only: a library must not write to the console of the
    // application that drives it, and that application is the only one that can filter a line it does
    // not own.
    internal void Report(AutoUIDiagnostic diagnostic)
    {
        Interlocked.Increment(ref _failureCount);
        AutoUICallbacks.Invoke(Diagnostic, diagnostic);
    }
    internal void ReportOperation(AutoUIOperationDiagnostic diagnostic) =>
        AutoUICallbacks.Invoke(OperationCompleted, diagnostic);
    internal void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
    public AutoUIControl Bind(AutoUISelector selector, string id = "") => new(this, selector, null, id);
    public AutoUIOperation<AutoUIProbeResult?> ProbeWindows() => new(this, "ProbeWindows", "desktop", context =>
    {
        context.ThrowIfCancellationRequested();
        IReadOnlyList<AutoUIProbeNode> nodes = AutoUINativeWindow.Find(new AutoUISelector { Provider = ProviderKind.Window })
            .Where(w => AutoUINativeWindow.Title(w.Handle).Length > 0)
            .Select(w => new AutoUIProbeNode("Window", AutoUINativeWindow.Title(w.Handle), "", AutoUINativeWindow.Class(w.Handle),
                AutoUINativeWindow.Bounds(w.Handle), ["Show", "UIA", "OCR"], SelectorHint: $"pid={w.ProcessId};hwnd=0x{w.Handle:X}")).ToArray();
        return Task.FromResult<AutoUIProbeResult?>(new(nodes, false));
    }, null);
    public AutoUIOperation<AutoUIAttachedTarget?> Attach(AutoUIAttachRequest request) => Attach(null, request);
    public AutoUIOperation<AutoUIAttachedTarget?> Attach(string name, params AutoUISelector[] candidates) =>
        Attach(new AutoUIAttachRequest(name, candidates));
    internal AutoUIOperation<AutoUIAttachedTarget?> Attach(AutoUIControl? parent, AutoUIAttachRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(this, "Attach", request.Name, async context =>
        {
            var parentNode = parent is null ? null : await Resolve(parent, context).ConfigureAwait(false);
            foreach (var candidate in request.Candidates)
            {
                AutoUINode node;
                AutoUISelector selected;
                try
                {
                    (node, selected) = await ResolveSelectorDetailed(candidate, parentNode, context).ConfigureAwait(false);
                }
                catch (AutoUIFailure error) when (error.Kind == FailureKind.Missing) { continue; }
                var identity = AttachmentIdentity(node);
                return new AutoUIAttachedTarget(this, parent, selected, identity.Provider, identity.Scope, request.Name);
            }
            throw new AutoUIFailure(FailureKind.Missing, "No attach candidate matched.");
        }, null);
    }

    internal async Task<AutoUINode> Resolve(AutoUIControl control, AutoUIOperationContext context)
    {
        context.ThrowIfCancellationRequested();
        var parent = control.Parent is null ? null : await Resolve(control.Parent, context).ConfigureAwait(false);
        var selector = control.Attachment?.Selected ?? control.Selector;
        var node = await ResolveSelector(selector, parent, context).ConfigureAwait(false);
        if (control.Attachment is { } attachment)
        {
            var identity = AttachmentIdentity(node);
            if (identity.Provider != attachment.Provider)
                throw new AutoUIFailure(FailureKind.Unavailable, "The attached target changed provider.");
            attachment.Identity = identity;
        }
        return node;
    }
    internal async Task<bool?> IsAbsent(AutoUIControl control, AutoUIOperationContext context)
    {
        AutoUINode? parent = null;
        if (control.Parent is not null)
        {
            try { parent = await Resolve(control.Parent, context); }
            catch (AutoUIFailure error) when (error.Kind == FailureKind.Missing)
            { throw new AutoUIFailure(FailureKind.Unavailable, "Cannot prove absence because the parent scope is missing."); }
        }
        try { await ResolveSelector(control.Selector, parent, context); return false; }
        catch (AutoUIFailure error) when (error.Kind == FailureKind.Missing) { return true; }
    }
    private async Task<AutoUINode> ResolveSelector(AutoUISelector selector, AutoUINode? parent,
        AutoUIOperationContext context) =>
        (await ResolveSelectorDetailed(selector, parent, context).ConfigureAwait(false)).Node;

    private async Task<(AutoUINode Node, AutoUISelector Selected)> ResolveSelectorDetailed(
        AutoUISelector selector, AutoUINode? parent, AutoUIOperationContext context)
    {
        var candidates = selector.Alternatives.Count == 0 ? new[] { selector } : selector.Alternatives;
        foreach (var candidate in candidates)
        {
            var found = await Provider(candidate.Provider).Find(candidate with { Alternatives = [], VisibleOnly = selector.VisibleOnly || candidate.VisibleOnly }, parent, context).ConfigureAwait(false);
            context.ThrowIfCancellationRequested();
            var index = selector.Index ?? candidate.Index;
            var selected = candidate with
            {
                Alternatives = [],
                Index = index,
                VisibleOnly = selector.VisibleOnly || candidate.VisibleOnly
            };
            if (index is { } i)
            {
                if (i < found.Count) return (found[i], selected);
                continue;
            }
            if (found.Count > 1) throw new AutoUIFailure(FailureKind.Ambiguous, $"AutoUISelector matched {found.Count} targets; scope it or use Nth explicitly.");
            if (found.Count == 1) return (found[0], selected);
        }
        throw new AutoUIFailure(FailureKind.Missing, "Target was not found.");
    }
    private AutoUIAttachmentIdentity AttachmentIdentity(AutoUINode node)
    {
        var scope = Provider(node.Provider).Identify(node);
        if (string.IsNullOrWhiteSpace(scope))
            throw new AutoUIFailure(FailureKind.Unsupported, "Provider did not expose an attachment identity.");
        return new(node.Provider, scope);
    }

    public async Task RunUntil(Func<CancellationToken, Task> step, DateTimeOffset ending,
        TimeSpan interval, CancellationToken cancellation = default)
    {
        if (interval < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval));
        var remaining = ending - Clock.GetUtcNow();
        if (remaining <= TimeSpan.Zero) return;
        using var deadline = new CancellationTokenSource(remaining, Clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, Cancellation, deadline.Token);
        try
        {
            while (true)
            {
                linked.Token.ThrowIfCancellationRequested();
                await step(linked.Token).ConfigureAwait(false);
                await Task.Delay(interval, Clock, linked.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellation.IsCancellationRequested && !Cancellation.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _shutdown.CancelAsync();
        foreach (var browser in Browsers.Values) await browser.DisposeAsync();
        Browsers.Clear();
        foreach (var provider in _providers.Values.Distinct()) await provider.DisposeAsync();
        _shutdown.Dispose();
    }
}

public static class AutoUIDesktop
{
    public static AutoUIControl BindByName(string name) =>
        AutoUIRuntime.Default.Bind(AutoUISelector.Window(process: name), name);
}
