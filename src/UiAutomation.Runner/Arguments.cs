using System.Text.Json;
using System.Text.Json.Serialization;
using UiAutomation.Catalog;

namespace UiAutomation.Runner;

public sealed record RuntimeConfiguration
{
    public int Version { get; init; } = 1;
    public RetryOptions Retry { get; init; } = new();
    public BrowserKind Browser { get; init; } = BrowserKind.Auto;
    public string? CdpEndpoint { get; init; }
    public string LogLevel { get; init; } = "warning";
    public string? TemporaryDirectory { get; init; }
    public Dictionary<string, Selector> Selectors { get; init; } = [];
}

public sealed record Arguments(RuntimeConfiguration Configuration, string Command, string? Verb,
    IReadOnlyDictionary<string, string> Values, bool Show, bool Execute, bool Help)
{
    public string? Value(string key) => Values.GetValueOrDefault(key);
    public string Required(string key) => Value(key) ?? throw new ArgumentException($"--{key} is required.");
    public static JsonSerializerOptions Json { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };
    private static readonly HashSet<string> Options = new(StringComparer.Ordinal)
    {
        "config", "retry-times", "retry-interval-ms", "timeout-ms", "browser", "cdp-endpoint", "log-level", "temp-dir",
        "target", "process", "class", "title", "name", "automation-id", "css", "text", "url", "out",
        "depth", "limit", "property", "flow", "contact", "product-id", "ending"
    };
    public static Arguments Parse(string[] args)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var words = new List<string>();
        bool show = false, execute = false, help = false;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--help") { help = true; continue; }
            if (args[i] == "--show") { show = true; continue; }
            if (args[i] == "--execute") { execute = true; continue; }
            if (!args[i].StartsWith("--", StringComparison.Ordinal)) { words.Add(args[i]); continue; }
            var key = args[i][2..];
            if (!Options.Contains(key)) throw new ArgumentException($"Unknown argument --{key}.");
            if (++i >= args.Length || args[i].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException($"Missing value for --{key}.");
            if (!values.TryAdd(key, args[i])) throw new ArgumentException($"Duplicate argument --{key}.");
        }
        if (words.Count > 2) throw new ArgumentException("Too many positional arguments.");
        var command = words.FirstOrDefault() ?? "run";
        if (command is not ("run" or "probe" or "examples")) throw new ArgumentException($"Unknown command {command}.");
        var configuration = values.TryGetValue("config", out var path)
            ? JsonSerializer.Deserialize<RuntimeConfiguration>(File.ReadAllText(path), Json)
                ?? throw new ArgumentException("Configuration cannot be null.")
            : new RuntimeConfiguration();
        if (configuration.Version != 1 || configuration.Retry is null || configuration.Selectors is null)
            throw new ArgumentException("Invalid runtime configuration. Legacy AutoLive configuration is not supported.");
        var retry = configuration.Retry with
        {
            Times = Number("retry-times", configuration.Retry.Times),
            IntervalMs = Number("retry-interval-ms", configuration.Retry.IntervalMs),
            TimeoutMs = Number("timeout-ms", configuration.Retry.TimeoutMs)
        };
        retry.Validate();
        var browser = configuration.Browser;
        if (!Enum.IsDefined(browser)) throw new ArgumentException("Unknown browser kind in configuration.");
        if (values.TryGetValue("browser", out var browserText) &&
            (!Enum.TryParse(browserText, true, out browser) || !Enum.IsDefined(browser)))
            throw new ArgumentException("--browser must be auto, edge or chrome.");
        var level = values.GetValueOrDefault("log-level", configuration.LogLevel);
        if (level is not ("warning" or "info" or "error")) throw new ArgumentException("--log-level must be warning, info or error.");
        var endpoint = values.TryGetValue("cdp-endpoint", out var configuredEndpoint) ? configuredEndpoint : configuration.CdpEndpoint;
        if (endpoint is not null && (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https" or "ws" or "wss"))) throw new ArgumentException("Invalid CDP endpoint.");
        var temporary = values.TryGetValue("temp-dir", out var temporaryValue) ? Path.GetFullPath(temporaryValue) : configuration.TemporaryDirectory;
        return new(configuration with { Retry = retry, Browser = browser, CdpEndpoint = endpoint, LogLevel = level, TemporaryDirectory = temporary },
            command, words.ElementAtOrDefault(1), values, show, execute, help);
        int Number(string key, int fallback) => !values.TryGetValue(key, out var text) ? fallback
            : int.TryParse(text, out var number) ? number : throw new ArgumentException($"--{key} requires an integer.");
    }
}
