using System.Text.Json;

namespace Miaosoft.AutoUI;

/// <summary>
/// A filtered browser request. Post data and headers are present only when explicitly requested.
/// </summary>
public sealed record AutoUIBrowserRequestEvent(
    string Method,
    string Url,
    string? PostData,
    string ResourceType,
    IReadOnlyDictionary<string, string>? Headers = null);

public sealed record AutoUIBrowserResponseEvent(
    string Url,
    int Status,
    bool Ok,
    string? Text = null,
    string? Diagnostic = null);

public sealed record AutoUIBrowserWebSocketEvent(
    string Url,
    string Direction,
    string? Text,
    byte[]? Binary);

public sealed record AutoUIBrowserFetchRequest(
    string Url,
    string Method = "GET",
    string? JsonBody = null,
    IReadOnlyDictionary<string, string>? Headers = null,
    int TimeoutMs = 30000)
{
    public void Validate()
    {
        if (!Uri.TryCreate(Url, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https"))
            throw new ArgumentException("Browser fetch requires an absolute HTTP(S) URL.", nameof(Url));
        if (Method is not ("GET" or "POST" or "PUT" or "PATCH" or "DELETE"))
            throw new ArgumentException("Unsupported browser fetch method.", nameof(Method));
        if (JsonBody is not null)
        {
            try { using var json = JsonDocument.Parse(JsonBody); }
            catch (JsonException error) { throw new ArgumentException("Browser fetch JSON body is invalid.", nameof(JsonBody), error); }
        }
        if (TimeoutMs <= 0) throw new ArgumentOutOfRangeException(nameof(TimeoutMs));
    }
}

public sealed record AutoUIBrowserFetchResult(
    int Status,
    bool Ok,
    string Text);

public sealed record AutoUIBrowserFetchReceipt(
    AutoUIDispatchState DispatchState,
    AutoUIBrowserFetchResult? Response,
    FailureKind? FailureKind = null,
    string? Diagnostic = null);

public sealed class AutoUIBrowserNetworkSubscription : IAsyncDisposable
{
    private readonly Func<Task> _unsubscribe;
    private int _disposed;

    internal AutoUIBrowserNetworkSubscription(Func<Task> unsubscribe) => _unsubscribe = unsubscribe;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _unsubscribe();
    }
}
