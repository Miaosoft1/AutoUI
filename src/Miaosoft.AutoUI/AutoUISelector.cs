using System.Drawing;
using System.Text.RegularExpressions;

namespace Miaosoft.AutoUI;

public enum ProviderKind { Window, Uia, Browser, Ocr, Point }
public enum MatchMode { Exact, Contains, Regex, StartsWith }
public enum UiAction { Click, Input, TypeText, Check, Uncheck, Select, Hover, Show, ShowTab, PressKey }
public enum UiProperty { Text, Selected, Checked, Enabled, Visible, Url }

public sealed record AutoUISelector
{
    public required ProviderKind Provider { get; init; }
    public string Value { get; init; } = "";
    public string Method { get; init; } = "";
    public string? Process { get; init; }
    public int? ProcessId { get; init; }
    public string? ClassName { get; init; }
    public string? Name { get; init; }
    public string? ControlType { get; init; }
    public MatchMode Match { get; init; } = MatchMode.Exact;
    public RectangleF Region { get; init; } = new(0, 0, 1, 1);
    public bool Invert { get; init; }
    public bool VisibleOnly { get; init; }
    public int? Index { get; init; }
    public IReadOnlyList<AutoUISelector> Alternatives { get; init; } = [];

    public static AutoUISelector Window(string? process = null, string? className = null, string? title = null,
        MatchMode match = MatchMode.Exact, int? processId = null) =>
        new() { Provider = ProviderKind.Window, Process = process, ProcessId = processId, ClassName = className, Name = title, Match = match };
    public static AutoUISelector ByName(string name, string? controlType = null) =>
        new() { Provider = ProviderKind.Uia, Name = name, ControlType = controlType };
    public static AutoUISelector ByControlType(string controlType) =>
        new() { Provider = ProviderKind.Uia, ControlType = controlType };
    public static AutoUISelector ByAutomationId(string id) => new() { Provider = ProviderKind.Uia, Value = id };
    public static AutoUISelector Css(string css) => Web("css", css);
    public static AutoUISelector XPath(string xpath) => Web("xpath", xpath);
    public static AutoUISelector Text(string text, MatchMode match = MatchMode.Exact) => Web("text", text) with { Match = match };
    public static AutoUISelector Role(string role, string? name = null) => Web("role", role) with { Name = name };
    public static AutoUISelector Label(string text) => Web("label", text);
    public static AutoUISelector Placeholder(string text) => Web("placeholder", text);
    public static AutoUISelector Frame(string css) => Web("frame", css);
    public static AutoUISelector Ocr(string text, MatchMode match = MatchMode.Exact, RectangleF? region = null, bool invert = false) =>
        new() { Provider = ProviderKind.Ocr, Value = text, Match = match, Region = region ?? new(0, 0, 1, 1), Invert = invert };
    public static AutoUISelector Point(float x, float y) =>
        new() { Provider = ProviderKind.Point, Region = new(x, y, 0, 0) };
    public static AutoUISelector AnchorPoint(string text, float horizontalOffset) =>
        new() { Provider = ProviderKind.Point, Method = "anchor", Value = text, Region = new(horizontalOffset, 0, 0, 0) };
    public static AutoUISelector AnyOf(params AutoUISelector[] selectors) => selectors.Length == 0
        ? throw new ArgumentException("At least one selector is required.")
        : selectors[0] with { Alternatives = selectors.SelectMany(s => s.Alternatives.Count == 0 ? [s] : s.Alternatives).ToArray() };
    public AutoUISelector Nth(int index) => index < 0 ? throw new ArgumentOutOfRangeException(nameof(index)) : this with { Index = index };
    public AutoUISelector First() => Nth(0);
    public AutoUISelector Visible() => this with { VisibleOnly = true };
    internal static AutoUISelector Web(string method, string value) => new() { Provider = ProviderKind.Browser, Method = method, Value = value };

    public void Validate()
    {
        if (!Enum.IsDefined(Provider) || !Enum.IsDefined(Match)) throw new ArgumentException("Unknown selector provider or match mode.");
        if (Provider == ProviderKind.Browser && (string.IsNullOrWhiteSpace(Value) ||
            Method is not ("css" or "xpath" or "text" or "role" or "label" or "placeholder" or "frame" or "url" or "page" or "session")))
            throw new ArgumentException("Browser selectors require a known method and nonempty value.");
        if (Provider == ProviderKind.Ocr && string.IsNullOrWhiteSpace(Value)) throw new ArgumentException("OCR text cannot be empty.");
        if (Index < 0) throw new ArgumentOutOfRangeException(nameof(Index));
        if (Match == MatchMode.Regex) _ = new Regex(Name ?? Value, RegexOptions.None, TimeSpan.FromSeconds(1));
        if (ProcessId <= 0) throw new ArgumentOutOfRangeException(nameof(ProcessId));
        if (Provider is ProviderKind.Ocr or ProviderKind.Point &&
            (!float.IsFinite(Region.X) || !float.IsFinite(Region.Y) || !float.IsFinite(Region.Width) ||
             !float.IsFinite(Region.Height) || Region.X < 0 || Region.Y < 0 ||
             Region.Width < 0 || Region.Height < 0 || Region.Right > 1 || Region.Bottom > 1))
            throw new ArgumentException("Visual regions must be finite window-relative ratios in [0,1].");
        if (Provider == ProviderKind.Point && string.IsNullOrEmpty(Method) &&
            (Region.X >= 1 || Region.Y >= 1))
            throw new ArgumentException("Point coordinates must be less than 1.");
        if (Provider == ProviderKind.Window && ProcessId is null && string.IsNullOrEmpty(Process) &&
            string.IsNullOrEmpty(ClassName) && string.IsNullOrEmpty(Name))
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

public sealed record AutoUINode(ProviderKind Provider, object Handle, string Name = "", string AutomationId = "",
    string Role = "", Rectangle Bounds = default, IReadOnlyList<string>? Capabilities = null);

public interface IAutoUIProvider : IAsyncDisposable
{
    Task<IReadOnlyList<AutoUINode>> Find(AutoUISelector selector, AutoUINode? parent, AutoUIOperationContext context);
    string Identify(AutoUINode node);
    Task Act(AutoUINode node, UiAction action, string? value, AutoUIOperationContext context);
    Task<object?> Read(AutoUINode node, UiProperty property, AutoUIOperationContext context);
    Task<IReadOnlyList<AutoUIProbeNode>> Tree(AutoUINode node, int depth, int limit, AutoUIOperationContext context);
}

public sealed record AutoUIProbeNode(string Provider, string Name, string AutomationId, string Role,
    Rectangle Bounds, IReadOnlyList<string> Capabilities, int Depth = 0, string? SelectorHint = null);
public sealed record AutoUIProbeResult(IReadOnlyList<AutoUIProbeNode> Nodes, bool Truncated);
