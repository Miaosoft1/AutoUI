using System.Collections.Concurrent;
using UiAutomation.Providers;
using NativeWindow = UiAutomation.Providers.NativeWindow;

namespace UiAutomation;

public sealed class AutomationRuntime : IAsyncDisposable
{
    private readonly Dictionary<ProviderKind, IUiProvider> _providers = [];
    private readonly AsyncLocal<OperationContext?> _operation = new();
    private readonly CancellationTokenSource _shutdown = new();
    private bool _disposed;
    private RetryOptions _options = new();
    private static readonly AsyncLocal<AutomationRuntime?> Ambient = new();
    private static readonly Lazy<AutomationRuntime> Fallback = new(() => new());
    public static AutomationRuntime Default => Ambient.Value ?? Fallback.Value;
    public IElementCatalog? Catalog { get; set; }
    public RetryOptions Options { get => _options; set => _options = value.Validate(); }
    public TimeProvider Clock { get; }
    public CancellationToken Cancellation => _shutdown.Token;
    public event Action<Diagnostic>? Diagnostic;
    public long FailureCount => Interlocked.Read(ref _failureCount);
    private long _failureCount;
    internal SemaphoreSlim InputGate { get; } = new(1, 1);
    internal OperationContext? CurrentOperation { get => _operation.Value; set => _operation.Value = value; }
    public OperationContext CurrentContext() => CurrentOperation
        ?? throw new InvalidOperationException("A status delegate must run inside Control.Check.");
    internal ConcurrentDictionary<string, BrowserConnection> Browsers { get; } = new();

    public AutomationRuntime(TimeProvider? clock = null, bool installProviders = true)
    {
        Clock = clock ?? TimeProvider.System;
        if (!installProviders) return;
        var desktop = new DesktopProvider();
        Register(ProviderKind.Window, desktop);
        Register(ProviderKind.Uia, desktop);
        var visual = new VisualProvider();
        Register(ProviderKind.Ocr, visual);
        Register(ProviderKind.Point, visual);
        Register(ProviderKind.Browser, new BrowserProvider(this));
    }
    public IDisposable UseAsCurrent()
    {
        ThrowIfDisposed();
        var previous = Ambient.Value;
        Ambient.Value = this;
        return new RuntimeScope(previous);
    }
    private sealed class RuntimeScope(AutomationRuntime? previous) : IDisposable
    {
        public void Dispose() => Ambient.Value = previous;
    }

    public void Register(ProviderKind kind, IUiProvider provider)
    {
        ThrowIfDisposed();
        _providers[kind] = provider;
    }
    internal IUiProvider Provider(ProviderKind kind) => _providers.TryGetValue(kind, out var provider)
        ? provider : throw new UiFailure(FailureKind.Unsupported, $"Provider {kind} is not installed.");
    internal void Report(Diagnostic diagnostic)
    {
        Interlocked.Increment(ref _failureCount);
        Console.Error.WriteLine($"[{diagnostic.Kind}] {diagnostic.Operation} {diagnostic.Target}: {diagnostic.Message}");
        Diagnostic?.Invoke(diagnostic);
    }
    internal void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
    public Control Bind(Selector selector, string id = "") => new(this, selector, null, id);
    public Operation<ProbeResult?> ProbeWindows() => new(this, "ProbeWindows", "desktop", context =>
    {
        context.ThrowIfCancellationRequested();
        IReadOnlyList<ProbeNode> nodes = NativeWindow.Find(new Selector { Provider = ProviderKind.Window })
            .Where(w => NativeWindow.Title(w.Handle).Length > 0)
            .Select(w => new ProbeNode("Window", NativeWindow.Title(w.Handle), "", NativeWindow.Class(w.Handle),
                NativeWindow.Bounds(w.Handle), ["Show", "UIA", "OCR"], SelectorHint: $"pid={w.ProcessId};hwnd=0x{w.Handle:X}")).ToArray();
        return Task.FromResult<ProbeResult?>(new(nodes, false));
    }, null);
    public Control Bind(string id)
    {
        var definition = (Catalog ?? throw new InvalidOperationException("Install an element catalog first.")).Get(id);
        return BindDefinition(definition);
    }
    public Control Bind(Enum id) => BindDefinition((Catalog ?? throw new InvalidOperationException("Install an element catalog first.")).Get(id));
    internal Control BindDefinition(ElementDefinition definition) =>
        new(this, definition.Selector, definition.PageId is null ? null : Bind(definition.PageId), definition.Id);

    internal async Task<UiNode> Resolve(Control control, OperationContext context)
    {
        context.ThrowIfCancellationRequested();
        var parent = control.Parent is null ? null : await Resolve(control.Parent, context).ConfigureAwait(false);
        return await ResolveSelector(control.Selector, parent, context).ConfigureAwait(false);
    }
    internal async Task<bool?> IsAbsent(Control control, OperationContext context)
    {
        UiNode? parent = null;
        if (control.Parent is not null)
        {
            try { parent = await Resolve(control.Parent, context); }
            catch (UiFailure error) when (error.Kind == FailureKind.Missing)
            { throw new UiFailure(FailureKind.Unavailable, "Cannot prove absence because the parent scope is missing."); }
        }
        try { await ResolveSelector(control.Selector, parent, context); return false; }
        catch (UiFailure error) when (error.Kind == FailureKind.Missing) { return true; }
    }
    private async Task<UiNode> ResolveSelector(Selector selector, UiNode? parent, OperationContext context)
    {
        var candidates = selector.Alternatives.Count == 0 ? new[] { selector } : selector.Alternatives;
        foreach (var candidate in candidates)
        {
            var found = await Provider(candidate.Provider).Find(candidate with { Alternatives = [], VisibleOnly = selector.VisibleOnly || candidate.VisibleOnly }, parent, context).ConfigureAwait(false);
            context.ThrowIfCancellationRequested();
            var index = selector.Index ?? candidate.Index;
            if (index is { } i)
            {
                if (i < found.Count) return found[i];
                continue;
            }
            if (found.Count > 1) throw new UiFailure(FailureKind.Ambiguous, $"Selector matched {found.Count} targets; scope it or use Nth explicitly.");
            if (found.Count == 1) return found[0];
        }
        throw new UiFailure(FailureKind.Missing, "Target was not found.");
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

public static class DesktopApp
{
    public static Control BindByName(string name) => AutomationRuntime.Default.Catalog?.Contains(name) == true
        ? AutomationRuntime.Default.Bind(name) : AutomationRuntime.Default.Bind(Selector.Window(process: name), name);
    public static Control BindById(string id) => AutomationRuntime.Default.Bind(id);
    public static Control BindById(Enum id) => AutomationRuntime.Default.Bind(id);
}
