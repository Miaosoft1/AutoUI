using System.Drawing;
using Miaosoft.AutoUI.Providers;

namespace Miaosoft.AutoUI;

public class AutoUIControl
{
    public AutoUIRuntime Runtime { get; }
    public AutoUISelector Selector { get; }
    public string Id { get; }
    internal AutoUIControl? Parent { get; }
    public AutoUIControl Surface => Parent is null ? this : Parent.Surface;
    internal AutoUIAttachmentCache? Attachment { get; set; }
    internal AutoUIControl(AutoUIRuntime runtime, AutoUISelector selector, AutoUIControl? parent, string id)
    {
        selector.Validate();
        Runtime = runtime;
        Selector = selector;
        Parent = parent;
        Id = string.IsNullOrEmpty(id) ? selector.Provider.ToString() : id;
    }
    public static void SetRetryTimes(int times) => AutoUIRuntime.Default.Options = AutoUIRuntime.Default.Options with { Times = times };
    public static void SetRetryInterval(int milliseconds) => AutoUIRuntime.Default.Options = AutoUIRuntime.Default.Options with { IntervalMs = milliseconds };
    public AutoUIControl Child(AutoUISelector selector) => new(Runtime, selector, this, Id + "/child");
    public AutoUIOperation<AutoUIAttachedTarget?> Attach(AutoUIAttachRequest request) => Runtime.Attach(this, request);
    public AutoUIOperation<AutoUIAttachedTarget?> Attach(string name, params AutoUISelector[] candidates) =>
        Attach(new AutoUIAttachRequest(name, candidates));
    public AutoUIOperation<AutoUIControl?> Find(AutoUISelector selector) => FindControl(Child(selector));
    private AutoUISelector NameSelector(string name) => Selector.Provider == ProviderKind.Browser
        ? AutoUISelector.Text(name) : AutoUISelector.ByName(name);
    public AutoUIOperation<AutoUIControl?> FindByName(string name) => Find(NameSelector(name));
    public AutoUIOperation<AutoUIControl?> Find(string name) => FindByName(name);
    private AutoUIOperation<AutoUIControl?> FindControl(AutoUIControl child) => New<AutoUIControl?>("Find", async context =>
    {
        await Runtime.Resolve(child, context);
        return child;
    }, null);
    public AutoUIOperation<bool> Exist() => New("Exist", async context => { await Runtime.Resolve(this, context); return true; }, false);
    public AutoUIOperation<bool> Exist(AutoUISelector selector) => Child(selector).Exist();
    public AutoUIOperation<bool?> IsAbsent() => New("IsAbsent", context => Runtime.IsAbsent(this, context), (bool?)null);
    public AutoUIOperation Click() => Act(UiAction.Click);
    public AutoUIOperation Click(AutoUISelector selector) => Child(selector).Click();
    public AutoUIOperation Click(string name) => Child(NameSelector(name)).Click();
    public AutoUIOperation ClickByName(string name) => Click(name);
    public AutoUIOperation Input(string text) { ArgumentNullException.ThrowIfNull(text); return Act(UiAction.Input, text); }
    public AutoUIOperation TypeText(string text) { ArgumentNullException.ThrowIfNull(text); return Act(UiAction.TypeText, text); }
    public AutoUIOperation PressKey(string key) { ArgumentException.ThrowIfNullOrWhiteSpace(key); return Act(UiAction.PressKey, key); }
    public AutoUIOperation Check() => Act(UiAction.Check);
    public AutoUIOperation Uncheck() => Act(UiAction.Uncheck);
    public AutoUIOperation Select() => Act(UiAction.Select);
    public AutoUIOperation Hover() => Act(UiAction.Hover);
    public AutoUIOperation<bool> ShowIfNotShowing() => New("ShowIfNotShowing", async context =>
    {
        var node = await Runtime.Resolve(this, context);
        await Runtime.Provider(node.Provider).Act(node, UiAction.Show, null, context);
        return true;
    }, false);
    public AutoUIOperation<bool> Show() => ShowIfNotShowing();
    public AutoUIOperation<bool?> IsSelected() => Read<bool?>(UiProperty.Selected);
    public AutoUIOperation<bool?> IsChecked() => Read<bool?>(UiProperty.Checked);
    public AutoUIOperation<bool?> IsEnabled() => Read<bool?>(UiProperty.Enabled);
    public AutoUIOperation<bool?> IsVisible() => Read<bool?>(UiProperty.Visible);
    public AutoUIOperation<string?> GetText() => Read<string?>(UiProperty.Text);
    public AutoUIOperation<string?> GetUrl() => Read<string?>(UiProperty.Url);
    public AutoUIOperation<string?> GetHtml() => New<string?>(
        "Html",
        async context =>
        {
            var node = await Runtime.Resolve(this, context);
            if (node.Provider != ProviderKind.Browser)
                throw new AutoUIFailure(FailureKind.Unsupported, "HTML is available only for browser controls.");
            return await AutoUIBrowserProvider.Html(node, context);
        },
        null);
    public AutoUIOperation<T?> Check<T>(Func<AutoUIControl, Task<T>> check) where T : struct =>
        New<T?>("CheckStatus", async _ => await check(this), null);
    public AutoUIOperation<bool?> Check(Func<AutoUIControl, Task<bool?>> check) => New("CheckStatus", _ => check(this), (bool?)null);
    public AutoUIOperation<T> CheckStatus<T>(Func<AutoUIControl, Task<T>> check, T unknown) => New("CheckStatus", _ => check(this), unknown);

    public AutoUIOperation<AutoUIProbeResult?> Probe(int depth = 6, int limit = 400)
    {
        if (depth is < 0 or > 30 || limit is < 1 or > 10000) throw new ArgumentOutOfRangeException(nameof(limit));
        return New<AutoUIProbeResult?>("Probe", async context =>
        {
            var node = await Runtime.Resolve(this, context);
            var nodes = await Runtime.Provider(node.Provider).Tree(node, depth, limit + 1, context);
            return new(nodes.Take(limit).ToArray(), nodes.Count > limit);
        }, null);
    }
    public AutoUIOperation<Bitmap?> Screenshot() => New<Bitmap?>("Screenshot", async context =>
    {
        var node = await Runtime.Resolve(this, context);
        return node.Provider == ProviderKind.Browser
            ? await AutoUIBrowserProvider.Screenshot(node, context)
            : await AutoUIVisualProvider.Capture(node, context);
    }, null);
    public AutoUIOperation<IReadOnlyList<AutoUIOcrHit>?> ReadOcr() => New<IReadOnlyList<AutoUIOcrHit>?>("Ocr", async context =>
    {
        var node = await Runtime.Resolve(this, context);
        using var bitmap = await AutoUIVisualProvider.Capture(node, context);
        return await AutoUIVisualProvider.Recognize(bitmap, context);
    }, null);
    public AutoUIOperation<IReadOnlyList<AutoUIOcrHit>?> Recognize(Bitmap bitmap) =>
        New<IReadOnlyList<AutoUIOcrHit>?>("Recognize", async context => await AutoUIVisualProvider.Recognize(bitmap, context), null);

    protected internal AutoUIOperation<T> New<T>(string name, Func<AutoUIOperationContext, Task<T>> execute, T fallback) =>
        new(Runtime, name, Id, execute, fallback, this);
    private AutoUIOperation<T?> Read<T>(UiProperty property) => New<T?>(property.ToString(), async context =>
    {
        var node = await Runtime.Resolve(this, context);
        var result = await Runtime.Provider(node.Provider).Read(node, property, context);
        return result is null ? default : (T)result;
    }, default);
    private AutoUIOperation Act(UiAction action, string? value = null) => new(New(action.ToString(), async context =>
    {
        var node = await Runtime.Resolve(this, context);
        await Runtime.Provider(node.Provider).Act(node, action, value, context);
        return true;
    }, false));
}
