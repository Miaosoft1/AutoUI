using System.Collections.Concurrent;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace UiAutomation.Providers;

internal sealed record DesktopTarget(WindowIdentity Window, AutomationElement? Element = null);

internal sealed class DesktopProvider : IUiProvider
{
    private readonly BlockingCollection<Action> _jobs = new();
    private readonly Thread _thread;
    public DesktopProvider()
    {
        _thread = new Thread(() => { foreach (var job in _jobs.GetConsumingEnumerable()) job(); })
        { IsBackground = true, Name = "UIAutomation-MTA" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }
    private Task<T> OnThread<T>(Func<T> work, OperationContext context)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _jobs.Add(() =>
        {
            try { context.ThrowIfCancellationRequested(); completion.SetResult(work()); }
            catch (ElementNotAvailableException) { completion.SetException(new UiFailure(FailureKind.Unavailable, "UIA element became unavailable.")); }
            catch (ElementNotEnabledException) { completion.SetException(new UiFailure(FailureKind.Failed, "UIA element is disabled.")); }
            catch (COMException ex) { completion.SetException(new UiFailure(FailureKind.Unavailable, $"UIA failed (0x{ex.HResult:X}).")); }
            catch (Exception ex) { completion.SetException(ex); }
        }, context.Cancellation);
        return completion.Task;
    }

    public Task<IReadOnlyList<UiNode>> Find(Selector selector, UiNode? parent, OperationContext context) =>
        OnThread<IReadOnlyList<UiNode>>(() =>
        {
            if (selector.Provider == ProviderKind.Window)
            {
                if (parent is not null) throw new ArgumentException("Window selectors must be root selectors.");
                return NativeWindow.Find(selector).Select(w => Node(new(w))).ToArray();
            }
            if (parent?.Handle is not DesktopTarget target)
                throw new ArgumentException("UIA selectors require a desktop window/element scope.");
            target.Window.Verify();
            var root = target.Element ?? AutomationElement.FromHandle(target.Window.Handle);
            var conditions = new List<Condition>();
            if (selector.Value.Length > 0) conditions.Add(new PropertyCondition(AutomationElement.AutomationIdProperty, selector.Value));
            if (selector.Name is { } name) conditions.Add(new PropertyCondition(AutomationElement.NameProperty, name));
            if (selector.ControlType is { } type)
            {
                var controlType = typeof(ControlType).GetField(type)?.GetValue(null) as ControlType
                    ?? throw new ArgumentException($"Unknown UIA control type: {type}");
                conditions.Add(new PropertyCondition(AutomationElement.ControlTypeProperty, controlType));
            }
            if (selector.VisibleOnly) conditions.Add(new PropertyCondition(AutomationElement.IsOffscreenProperty, false));
            if (conditions.Count == 0) throw new ArgumentException("UIA name, id or control type is required.");
            var condition = conditions.Count == 1 ? conditions[0] : new AndCondition(conditions.ToArray());
            var elements = root.FindAll(TreeScope.Descendants, condition);
            return elements.Cast<AutomationElement>().Select(e => Node(new(target.Window, e))).ToArray();
        }, context);

    private static UiNode Node(DesktopTarget target)
    {
        if (target.Element is not { } element)
            return new(ProviderKind.Window, target, NativeWindow.Title(target.Window.Handle),
                Role: NativeWindow.Class(target.Window.Handle), Bounds: NativeWindow.Bounds(target.Window.Handle),
                Capabilities: ["Show", "Screenshot", "Ocr"]);
        var current = element.Current;
        var rect = current.BoundingRectangle;
        var bounds = rect.IsEmpty ? Rectangle.Empty : new Rectangle((int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height);
        return new(ProviderKind.Uia, target, current.Name, current.AutomationId,
            current.ControlType.ProgrammaticName, bounds, element.GetSupportedPatterns().Select(p => p.ProgrammaticName).ToArray());
    }

    public async Task Act(UiNode node, UiAction action, string? value, OperationContext context)
    {
        await context.Runtime.InputGate.WaitAsync(context.Cancellation);
        try
        {
            await OnThread(() =>
            {
                var target = (DesktopTarget)node.Handle;
                target.Window.Verify();
                context.ThrowIfCancellationRequested();
                if (action == UiAction.Show) { NativeWindow.Show(target.Window); return true; }
                if (action == UiAction.PressKey) { NativeWindow.Key(target.Window, value!, context); return true; }
                var element = target.Element;
                if (element is null) throw new UiFailure(FailureKind.Unsupported, "Choose an element before performing this action.");
                if (!element.Current.IsEnabled) throw new UiFailure(FailureKind.Failed, "Element is disabled.");
                if (action == UiAction.Click && element.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke))
                { ((InvokePattern)invoke).Invoke(); return true; }
                if (action is UiAction.Click or UiAction.Select && element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var select))
                { ((SelectionItemPattern)select).Select(); return true; }
                if (action == UiAction.Input && element.TryGetCurrentPattern(ValuePattern.Pattern, out var val))
                {
                    if (((ValuePattern)val).Current.IsReadOnly) throw new UiFailure(FailureKind.Failed, "Element is read-only.");
                    ((ValuePattern)val).SetValue(value!);
                    return true;
                }
                if (action is UiAction.Check or UiAction.Uncheck)
                {
                    if (!element.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle))
                        throw new UiFailure(FailureKind.Unsupported, "Element does not expose TogglePattern.");
                    var pattern = (TogglePattern)toggle;
                    var desired = action == UiAction.Check ? ToggleState.On : ToggleState.Off;
                    if (pattern.Current.ToggleState == ToggleState.Indeterminate)
                        throw new UiFailure(FailureKind.Unsupported, "Indeterminate toggle requires an application-specific action.");
                    if (pattern.Current.ToggleState != desired) pattern.Toggle();
                    return true;
                }
                NativeWindow.RequireForeground(target.Window);
                var bounds = NativeWindow.Bounds(target.Window.Handle);
                var rect = element.Current.BoundingRectangle;
                if (rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0)
                    throw new UiFailure(FailureKind.Unavailable, "Element has no visible bounds.");
                var point = new Point((int)(rect.X + rect.Width / 2), (int)(rect.Y + rect.Height / 2));
                if (action is UiAction.Click or UiAction.Hover)
                    NativeWindow.Move(target.Window, bounds, point, action == UiAction.Click, context);
                else if (action is UiAction.Input or UiAction.TypeText)
                {
                    NativeWindow.VerifyPoint(target.Window, bounds, point);
                    element.SetFocus();
                    context.ThrowIfCancellationRequested();
                    if (!element.Current.HasKeyboardFocus) throw new UiFailure(FailureKind.Failed, "Element did not receive keyboard focus.");
                    NativeWindow.Type(target.Window, value!, action == UiAction.Input, context);
                }
                else throw new UiFailure(FailureKind.Unsupported, $"Element does not support {action}.");
                return true;
            }, context);
        }
        finally { context.Runtime.InputGate.Release(); }
    }

    public Task<object?> Read(UiNode node, UiProperty property, OperationContext context) => OnThread<object?>(() =>
    {
        var target = (DesktopTarget)node.Handle;
        target.Window.Verify();
        var element = target.Element;
        if (property == UiProperty.Visible) return element is null
            ? NativeWindow.IsWindowVisible(target.Window.Handle) && !NativeWindow.IsIconic(target.Window.Handle)
            : !element.Current.IsOffscreen;
        if (property == UiProperty.Text) return element is null ? NativeWindow.Title(target.Window.Handle)
            : element.TryGetCurrentPattern(ValuePattern.Pattern, out var value) ? ((ValuePattern)value).Current.Value : element.Current.Name;
        if (element is not null)
        {
            if (property == UiProperty.Enabled) return element.Current.IsEnabled;
            if (property == UiProperty.Selected && element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var select))
                return ((SelectionItemPattern)select).Current.IsSelected;
            if (property == UiProperty.Checked && element.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle))
                return ((TogglePattern)toggle).Current.ToggleState switch { ToggleState.On => true, ToggleState.Off => false, _ => (bool?)null };
        }
        throw new UiFailure(FailureKind.Unsupported, $"Target does not expose {property}.");
    }, context);

    public Task<IReadOnlyList<ProbeNode>> Tree(UiNode node, int depth, int limit, OperationContext context) =>
        OnThread<IReadOnlyList<ProbeNode>>(() =>
        {
            var target = (DesktopTarget)node.Handle;
            target.Window.Verify();
            var result = new List<ProbeNode>();
            Walk(target.Element ?? AutomationElement.FromHandle(target.Window.Handle), 0);
            return result;
            void Walk(AutomationElement element, int level)
            {
                context.ThrowIfCancellationRequested();
                if (level > depth || result.Count >= limit) return;
                var item = Node(new(target.Window, element));
                result.Add(new("Uia", item.Name, item.AutomationId, item.Role, item.Bounds,
                    item.Capabilities ?? [], level, item.AutomationId.Length > 0 ? $"uia:id={item.AutomationId}" : $"uia:name={item.Name}"));
                var child = TreeWalker.ControlViewWalker.GetFirstChild(element);
                while (child is not null && result.Count < limit)
                {
                    Walk(child, level + 1);
                    child = TreeWalker.ControlViewWalker.GetNextSibling(child);
                }
            }
        }, context);
    public ValueTask DisposeAsync() { _jobs.CompleteAdding(); return ValueTask.CompletedTask; }
}
