using System.Drawing;
using System.Text.RegularExpressions;

namespace UiAutomation;

public enum ProviderKind { Window, Uia, Browser, Ocr, Point }
public enum MatchMode { Exact, Contains, Regex, StartsWith }
public enum UiAction { Click, Input, TypeText, Check, Uncheck, Select, Hover, Show, PressKey }
public enum UiProperty { Text, Selected, Checked, Enabled, Visible, Url }

public sealed record Selector
{
    public required ProviderKind Provider { get; init; }
    public string Value { get; init; } = "";
    public string Method { get; init; } = "";
    public string? Process { get; init; }
    public string? ClassName { get; init; }
    public string? Name { get; init; }
    public string? ControlType { get; init; }
    public MatchMode Match { get; init; } = MatchMode.Exact;
    public RectangleF Region { get; init; } = new(0, 0, 1, 1);
    public bool Invert { get; init; }
    public bool VisibleOnly { get; init; }
    public int? Index { get; init; }
    public IReadOnlyList<Selector> Alternatives { get; init; } = [];

    public static Selector Window(string? process = null, string? className = null, string? title = null,
        MatchMode match = MatchMode.Exact) =>
        new() { Provider = ProviderKind.Window, Process = process, ClassName = className, Name = title, Match = match };
    public static Selector ByName(string name, string? controlType = null) =>
        new() { Provider = ProviderKind.Uia, Name = name, ControlType = controlType };
    public static Selector ByAutomationId(string id) => new() { Provider = ProviderKind.Uia, Value = id };
    public static Selector Css(string css) => Web("css", css);
    public static Selector XPath(string xpath) => Web("xpath", xpath);
    public static Selector Text(string text, MatchMode match = MatchMode.Exact) => Web("text", text) with { Match = match };
    public static Selector Role(string role, string? name = null) => Web("role", role) with { Name = name };
    public static Selector Label(string text) => Web("label", text);
    public static Selector Placeholder(string text) => Web("placeholder", text);
    public static Selector Frame(string css) => Web("frame", css);
    public static Selector Ocr(string text, MatchMode match = MatchMode.Exact, RectangleF? region = null, bool invert = false) =>
        new() { Provider = ProviderKind.Ocr, Value = text, Match = match, Region = region ?? new(0, 0, 1, 1), Invert = invert };
    public static Selector Point(float x, float y) =>
        new() { Provider = ProviderKind.Point, Region = new(x, y, 0, 0) };
    public static Selector AnchorPoint(string text, float horizontalOffset) =>
        new() { Provider = ProviderKind.Point, Method = "anchor", Value = text, Region = new(horizontalOffset, 0, 0, 0) };
    public static Selector AnyOf(params Selector[] selectors) => selectors.Length == 0
        ? throw new ArgumentException("At least one selector is required.")
        : selectors[0] with { Alternatives = selectors.SelectMany(s => s.Alternatives.Count == 0 ? [s] : s.Alternatives).ToArray() };
    public Selector Nth(int index) => index < 0 ? throw new ArgumentOutOfRangeException(nameof(index)) : this with { Index = index };
    public Selector First() => Nth(0);
    public Selector Visible() => this with { VisibleOnly = true };
    internal static Selector Web(string method, string value) => new() { Provider = ProviderKind.Browser, Method = method, Value = value };

    public void Validate()
    {
        if (!Enum.IsDefined(Provider) || !Enum.IsDefined(Match)) throw new ArgumentException("Unknown selector provider or match mode.");
        if (Provider == ProviderKind.Browser && (string.IsNullOrWhiteSpace(Value) ||
            Method is not ("css" or "xpath" or "text" or "role" or "label" or "placeholder" or "frame" or "url" or "page" or "session")))
            throw new ArgumentException("Browser selectors require a known method and nonempty value.");
        if (Provider == ProviderKind.Ocr && string.IsNullOrWhiteSpace(Value)) throw new ArgumentException("OCR text cannot be empty.");
        if (Index < 0) throw new ArgumentOutOfRangeException(nameof(Index));
        if (Match == MatchMode.Regex) _ = new Regex(Name ?? Value, RegexOptions.None, TimeSpan.FromSeconds(1));
        if (Provider is ProviderKind.Ocr or ProviderKind.Point &&
            (!float.IsFinite(Region.X) || !float.IsFinite(Region.Y) || !float.IsFinite(Region.Width) ||
             !float.IsFinite(Region.Height) || Region.X < 0 || Region.Y < 0 ||
             Region.Width < 0 || Region.Height < 0 || Region.Right > 1 || Region.Bottom > 1))
            throw new ArgumentException("Visual regions must be finite window-relative ratios in [0,1].");
        if (Provider == ProviderKind.Window && string.IsNullOrEmpty(Process) && string.IsNullOrEmpty(ClassName) && string.IsNullOrEmpty(Name))
            throw new ArgumentException("A window identity is required.");
        foreach (var candidate in Alternatives) candidate.Validate();
    }

    internal bool Matches(string actual, string expected) => Match switch
    {
        MatchMode.Exact => actual.Equals(expected, StringComparison.Ordinal),
        MatchMode.Contains => actual.Contains(expected, StringComparison.Ordinal),
        MatchMode.StartsWith => actual.StartsWith(expected, StringComparison.Ordinal),
        MatchMode.Regex => Regex.IsMatch(actual, expected, RegexOptions.None, TimeSpan.FromSeconds(1)),
        _ => throw new ArgumentOutOfRangeException()
    };
}

public sealed record ElementDefinition(string Id, Selector Selector, string? PageId = null,
    string Evidence = "Unverified", string Source = "");

public interface IElementCatalog
{
    bool Contains(string id);
    ElementDefinition Get(string id);
    ElementDefinition Get(Enum id);
}

public sealed record UiNode(ProviderKind Provider, object Handle, string Name = "", string AutomationId = "",
    string Role = "", Rectangle Bounds = default, IReadOnlyList<string>? Capabilities = null);

public interface IUiProvider : IAsyncDisposable
{
    Task<IReadOnlyList<UiNode>> Find(Selector selector, UiNode? parent, OperationContext context);
    Task Act(UiNode node, UiAction action, string? value, OperationContext context);
    Task<object?> Read(UiNode node, UiProperty property, OperationContext context);
    Task<IReadOnlyList<ProbeNode>> Tree(UiNode node, int depth, int limit, OperationContext context);
}

public sealed record ProbeNode(string Provider, string Name, string AutomationId, string Role,
    Rectangle Bounds, IReadOnlyList<string> Capabilities, int Depth = 0, string? SelectorHint = null);
public sealed record ProbeResult(IReadOnlyList<ProbeNode> Nodes, bool Truncated);
