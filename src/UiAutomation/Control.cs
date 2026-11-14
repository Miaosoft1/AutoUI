using System.Drawing;
using UiAutomation.Providers;

namespace UiAutomation;

public class Control
{
    public AutomationRuntime Runtime { get; }
    public Selector Selector { get; }
    public string Id { get; }
    internal Control? Parent { get; }
    internal Control(AutomationRuntime runtime, Selector selector, Control? parent, string id)
    {
        selector.Validate();
        Runtime = runtime;
        Selector = selector;
        Parent = parent;
        Id = string.IsNullOrEmpty(id) ? selector.Provider.ToString() : id;
    }
    public static void SetRetryTimes(int times) => AutomationRuntime.Default.Options = AutomationRuntime.Default.Options with { Times = times };
    public static void SetRetryInterval(int milliseconds) => AutomationRuntime.Default.Options = AutomationRuntime.Default.Options with { IntervalMs = milliseconds };
    public Control Child(Selector selector) => new(Runtime, selector, this, Id + "/child");
    public Control Child(Enum id)
    {
        var definition = (Runtime.Catalog ?? throw new InvalidOperationException("Install a catalog first.")).Get(id);
        // A catalog element with an explicit page must not accidentally resolve on its caller's page.
        return definition.PageId is null ? new(Runtime, definition.Selector, this, definition.Id) : Runtime.BindDefinition(definition);
    }
    public Operation<Control?> Find(Selector selector) => FindControl(Child(selector));
    public Operation<Control?> Find(Enum id) => FindControl(Child(id));
    private Selector NameSelector(string name) => Selector.Provider == ProviderKind.Browser
        ? Selector.Text(name) : Selector.ByName(name);
    public Operation<Control?> FindByName(string name) => Find(NameSelector(name));
    public Operation<Control?> Find(string name) => FindByName(name);
    private Operation<Control?> FindControl(Control child) => New<Control?>("Find", async context =>
    {
        await Runtime.Resolve(child, context);
        return child;
    }, null);
    public Operation<bool> Exist() => New("Exist", async context => { await Runtime.Resolve(this, context); return true; }, false);
    public Operation<bool> Exist(Selector selector) => Child(selector).Exist();
    public Operation<bool> Exist(Enum id) => Child(id).Exist();
    public Operation<bool?> IsAbsent() => New("IsAbsent", context => Runtime.IsAbsent(this, context), (bool?)null);
    public Operation Click() => Act(UiAction.Click);
    public Operation Click(Selector selector) => Child(selector).Click();
    public Operation Click(Enum id) => Child(id).Click();
    public Operation Click(string name) => Child(NameSelector(name)).Click();
    public Operation ClickByName(string name) => Click(name);
    public Operation Input(string text) { ArgumentNullException.ThrowIfNull(text); return Act(UiAction.Input, text); }
    public Operation TypeText(string text) { ArgumentNullException.ThrowIfNull(text); return Act(UiAction.TypeText, text); }
    public Operation PressKey(string key) { ArgumentException.ThrowIfNullOrWhiteSpace(key); return Act(UiAction.PressKey, key); }
    public Operation Check() => Act(UiAction.Check);
    public Operation Uncheck() => Act(UiAction.Uncheck);
    public Operation Select() => Act(UiAction.Select);
    public Operation Hover() => Act(UiAction.Hover);
    public Operation<bool> ShowIfNotShowing() => New("ShowIfNotShowing", async context =>
    {
        var node = await Runtime.Resolve(this, context);
        context.MarkActionDispatched();
        await Runtime.Provider(node.Provider).Act(node, UiAction.Show, null, context);
        return true;
    }, false);
    public Operation<bool> Show() => ShowIfNotShowing();
    public Operation<bool?> IsSelected() => Read<bool?>(UiProperty.Selected);
    public Operation<bool?> IsChecked() => Read<bool?>(UiProperty.Checked);
    public Operation<bool?> IsEnabled() => Read<bool?>(UiProperty.Enabled);
    public Operation<bool?> IsVisible() => Read<bool?>(UiProperty.Visible);
    public Operation<string?> GetText() => Read<string?>(UiProperty.Text);
    public Operation<string?> GetUrl() => Read<string?>(UiProperty.Url);
    public Operation<T?> Check<T>(Func<Control, Task<T>> check) where T : struct =>
        New<T?>("CheckStatus", async _ => await check(this), null);
    public Operation<bool?> Check(Func<Control, Task<bool?>> check) => New("CheckStatus", _ => check(this), (bool?)null);
    public Operation<T> CheckStatus<T>(Func<Control, Task<T>> check, T unknown) => New("CheckStatus", _ => check(this), unknown);

    public Operation<ProbeResult?> Probe(int depth = 6, int limit = 400)
    {
        if (depth is < 0 or > 30 || limit is < 1 or > 10000) throw new ArgumentOutOfRangeException(nameof(limit));
        return New<ProbeResult?>("Probe", async context =>
        {
            var node = await Runtime.Resolve(this, context);
            var nodes = await Runtime.Provider(node.Provider).Tree(node, depth, limit + 1, context);
            return new(nodes.Take(limit).ToArray(), nodes.Count > limit);
        }, null);
    }
    public Operation<Bitmap?> Screenshot() => New<Bitmap?>("Screenshot", async context =>
    {
        var node = await Runtime.Resolve(this, context);
        return node.Provider == ProviderKind.Browser
            ? await BrowserProvider.Screenshot(node, context)
            : await VisualProvider.Capture(node, context);
    }, null);
    public Operation<IReadOnlyList<OcrHit>?> ReadOcr() => New<IReadOnlyList<OcrHit>?>("Ocr", async context =>
    {
        var node = await Runtime.Resolve(this, context);
        using var bitmap = await VisualProvider.Capture(node, context);
        return await VisualProvider.Recognize(bitmap, context);
    }, null);
    public Operation<IReadOnlyList<OcrHit>?> Recognize(Bitmap bitmap) =>
        New<IReadOnlyList<OcrHit>?>("Recognize", async context => await VisualProvider.Recognize(bitmap, context), null);

    protected internal Operation<T> New<T>(string name, Func<OperationContext, Task<T>> execute, T fallback) =>
        new(Runtime, name, Id, execute, fallback);
    private Operation<T?> Read<T>(UiProperty property) => New<T?>(property.ToString(), async context =>
    {
        var node = await Runtime.Resolve(this, context);
        var result = await Runtime.Provider(node.Provider).Read(node, property, context);
        return result is null ? default : (T)result;
    }, default);
    private Operation Act(UiAction action, string? value = null) => new(New(action.ToString(), async context =>
    {
        var node = await Runtime.Resolve(this, context);
        context.MarkActionDispatched();
        await Runtime.Provider(node.Provider).Act(node, action, value, context);
        return true;
    }, false));
}
