using AutoUIControl = Miaosoft.AutoUI.AutoUIControl;

[assembly: DoNotParallelize]

namespace Miaosoft.AutoUI.Tests;

[TestClass]
public sealed class CoreTests
{
    [TestMethod]
    [DataRow(0, 1)]
    [DataRow(1, 2)]
    [DataRow(3, 4)]
    public async Task MissingTargetUsesExactRetryCount(int retries, int lookups)
    {
        await using var runtime = new AutoUIRuntime(installProviders: false) { Options = new(0, 0, 1000) };
        var provider = new FakeProvider();
        runtime.Register(ProviderKind.Window, provider);
        AutoUIDiagnostic? error = null;
        runtime.Diagnostic += d => error = d;
        await runtime.Bind(AutoUISelector.Window("fixture")).Click().Retry(retries);
        Assert.AreEqual(lookups, provider.Finds);
        Assert.AreEqual(0, provider.Actions);
        Assert.AreEqual(FailureKind.Missing, error?.Kind);
        Assert.AreEqual(lookups, error?.Attempt);
    }
    [TestMethod]
    public async Task OperationIsLazyAndMultipleAwaitsExecuteOnlyOnce()
    {
        await using var runtime = new AutoUIRuntime(installProviders: false);
        var provider = new FakeProvider { Exists = true };
        runtime.Register(ProviderKind.Window, provider);
        var operation = runtime.Bind(AutoUISelector.Window("fixture")).Click().Retry(0).Interval(1);
        Assert.AreEqual(0, provider.Finds);
        await operation;
        await operation;
        Assert.AreEqual(1, provider.Actions);
        Assert.ThrowsExactly<InvalidOperationException>(() => operation.Retry(3));
    }
    [TestMethod]
    public async Task FoundTargetActionFailureIsLoggedNotRetriedOrThrown()
    {
        await using var runtime = new AutoUIRuntime(installProviders: false);
        var provider = new FakeProvider { Exists = true, FailAction = true };
        runtime.Register(ProviderKind.Window, provider);
        await runtime.Bind(AutoUISelector.Window("fixture")).Click().Retry(5).Interval(0);
        Assert.AreEqual(1, provider.Actions);
        Assert.AreEqual(1, runtime.FailureCount);
    }

    [TestMethod]
    public async Task ActionReceiptKeepsDispatchStateWhenTheProviderFails()
    {
        await using var runtime = new AutoUIRuntime(installProviders: false);
        var provider = new FakeProvider { Exists = true, FailAction = true };
        runtime.Register(ProviderKind.Window, provider);

        var receipt = await runtime.Bind(AutoUISelector.Window("fixture"))
            .Click()
            .Retry(0)
            .ReceiptAsync();

        Assert.IsFalse(receipt.Succeeded);
        Assert.AreEqual(AutoUIDispatchState.NotDispatched, receipt.DispatchState);
        Assert.AreEqual(FailureKind.Failed, receipt.FailureKind);
    }
    [TestMethod]
    public async Task EveryTopLevelOperationReportsItsFinalExternalOutcome()
    {
        await using var runtime = new AutoUIRuntime(installProviders: false);
        var provider = new FakeProvider { Exists = true };
        runtime.Register(ProviderKind.Window, provider);
        var completed = new List<AutoUIOperationDiagnostic>();
        runtime.OperationCompleted += completed.Add;
        var control = runtime.Bind(AutoUISelector.Window("fixture"), "fixture-window");

        await control.Exist().Retry(0);
        await control.Click().Retry(0);
        provider.Exists = false;
        await control.Click().Retry(0);

        Assert.HasCount(3, completed);
        Assert.IsTrue(completed[0].Succeeded);
        Assert.IsFalse(completed[0].ActionDispatched);
        Assert.IsTrue(completed[1].Succeeded);
        Assert.IsTrue(completed[1].ActionDispatched);
        Assert.IsFalse(completed[2].Succeeded);
        Assert.IsFalse(completed[2].ActionDispatched);
        Assert.AreEqual(FailureKind.Missing, completed[2].FailureKind);
        Assert.AreSame(control, completed[2].Source);
    }
    [TestMethod]
    public async Task DiagnosticSubscribersCannotChangeTheOperationResult()
    {
        await using var runtime = new AutoUIRuntime(installProviders: false);
        runtime.Register(ProviderKind.Window, new FakeProvider());
        AutoUIDiagnostic? observed = null;
        runtime.Diagnostic += _ => throw new InvalidOperationException("subscriber failure");
        runtime.Diagnostic += diagnostic => observed = diagnostic;

        await runtime.Bind(AutoUISelector.Window("missing")).Click().Retry(0);

        Assert.AreEqual(FailureKind.Missing, observed?.Kind);
        Assert.AreEqual(1, runtime.FailureCount);
    }
    [TestMethod]
    public async Task OperationCompletedSubscribersCannotChangeTheOperationResult()
    {
        await using var runtime = new AutoUIRuntime(installProviders: false);
        runtime.Register(ProviderKind.Window, new FakeProvider { Exists = true });
        AutoUIOperationDiagnostic? observed = null;
        runtime.OperationCompleted += _ => throw new InvalidOperationException("subscriber failure");
        runtime.OperationCompleted += diagnostic => observed = diagnostic;

        await runtime.Bind(AutoUISelector.Window("fixture")).Click().Retry(0);

        Assert.IsTrue(observed?.Succeeded);
        Assert.AreEqual(AutoUIDispatchState.Dispatched, observed?.DispatchState);
    }
    [TestMethod]
    public async Task StaticConvenienceCallsUseCurrentRuntimeAndNullableChecks()
    {
        await using var runtime = new AutoUIRuntime(installProviders: false);
        var provider = new FakeProvider { Exists = true };
        runtime.Register(ProviderKind.Window, provider);
        using (runtime.UseAsCurrent())
        {
            AutoUIControl.SetRetryTimes(0);
            Assert.AreEqual(0, runtime.Options.Times);
            var control = AutoUIDesktop.BindByName("fixture");
            Assert.AreSame(runtime, control.Runtime);
            Assert.IsFalse(await control.Check(_ => Task.FromResult(false)));
            Assert.IsTrue(await control.Exist());
        }
    }
    [TestMethod]
    public async Task MissingPostconditionCannotReplayAnAlreadyDispatchedAction()
    {
        await using var runtime = new AutoUIRuntime(installProviders: false) { Options = new(3, 0, 1000) };
        var provider = new FakeProvider { Exists = true };
        runtime.Register(ProviderKind.Window, provider);
        var control = runtime.Bind(AutoUISelector.Window("fixture"));
        var result = await control.Check(async c =>
        {
            await c.Click();
            provider.Exists = false;
            return await c.IsSelected();
        });
        Assert.IsNull(result);
        Assert.AreEqual(1, provider.Actions);
    }
    [TestMethod]
    public async Task BindingReevaluatesExistenceAndNewHandle()
    {
        await using var runtime = new AutoUIRuntime(installProviders: false) { Options = new(0, 0, 1000) };
        var provider = new FakeProvider();
        runtime.Register(ProviderKind.Window, provider);
        var control = runtime.Bind(AutoUISelector.Window("fixture"));
        Assert.IsFalse(await control.Exist());
        provider.Exists = true;
        await control.Click();
        var first = provider.LastHandle;
        provider.Exists = false;
        Assert.IsFalse(await control.Exist());
        provider.Exists = true;
        provider.Generation++;
        await control.Click();
        Assert.AreNotEqual(first, provider.LastHandle);
    }
    [TestMethod]
    public async Task AmbiguityDoesNotSilentlyChooseFirst()
    {
        await using var runtime = new AutoUIRuntime(installProviders: false);
        var provider = new FakeProvider { Exists = true, Multiple = true };
        runtime.Register(ProviderKind.Window, provider);
        await runtime.Bind(AutoUISelector.Window("fixture")).Click().Retry(5).Interval(0);
        Assert.AreEqual(0, provider.Actions);
        await runtime.Bind(AutoUISelector.Window("fixture").Nth(1)).Click();
        Assert.AreEqual(1, provider.Actions);
    }
    [TestMethod]
    public async Task FalseStatusIsNotRetriedAndNestedMissingUsesOuterBudget()
    {
        await using var runtime = new AutoUIRuntime(installProviders: false) { Options = new(3, 0, 1000) };
        var provider = new FakeProvider { Exists = true };
        runtime.Register(ProviderKind.Window, provider);
        var control = runtime.Bind(AutoUISelector.Window("fixture"));
        var calls = 0;
        Assert.IsFalse(await control.Check(async _ => { calls++; await Task.Yield(); return (bool?)false; }));
        Assert.AreEqual(1, calls);
        provider.Exists = false;
        Assert.IsNull(await control.Check(async c => await c.IsSelected()));
        Assert.AreEqual(4, provider.Finds);
    }
    [TestMethod]
    public async Task DefaultsAreSnapshottedAndPerOperationSettingsAreIsolated()
    {
        await using var runtime = new AutoUIRuntime(installProviders: false) { Options = new(1, 0, 1000) };
        var provider = new FakeProvider();
        runtime.Register(ProviderKind.Window, provider);
        var control = runtime.Bind(AutoUISelector.Window("fixture"));
        var old = control.Exist();
        runtime.Options = new(5, 0, 1000);
        await old;
        Assert.AreEqual(2, provider.Finds);
        await control.Exist().Retry(0);
        Assert.AreEqual(3, provider.Finds);
    }
    [TestMethod]
    public async Task CancelingRetryPreventsAnyLaterAttempt()
    {
        await using var runtime = new AutoUIRuntime(installProviders: false) { Options = new(3, 10000, 30000) };
        var provider = new FakeProvider();
        runtime.Register(ProviderKind.Window, provider);
        using var cancellation = new CancellationTokenSource();
        var task = runtime.Bind(AutoUISelector.Window("fixture")).Click().WithCancellation(cancellation.Token).AsTask();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await task);
        Assert.AreEqual(1, provider.Finds);
        Assert.AreEqual(0, provider.Actions);
    }
    [TestMethod]
    public async Task RetryIntervalAndTimeoutCoverWholeOperation()
    {
        var clock = new ManualClock();
        await using var runtime = new AutoUIRuntime(clock, false) { Options = new(3, 3000, 5000) };
        var provider = new FakeProvider();
        runtime.Register(ProviderKind.Window, provider);
        AutoUIDiagnostic? last = null;
        runtime.Diagnostic += d => last = d;
        var task = runtime.Bind(AutoUISelector.Window("fixture")).Exist().AsTask();
        clock.Advance(2999);
        Assert.AreEqual(1, provider.Finds);
        clock.Advance(1);
        await SpinUntil(() => provider.Finds == 2);
        clock.Advance(2000);
        Assert.IsFalse(await task.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.AreEqual(2, provider.Finds);
        Assert.AreEqual(FailureKind.Timeout, last?.Kind);
        Assert.AreEqual(TimeSpan.FromMilliseconds(5000), last?.Elapsed);
    }
    [TestMethod]
    public async Task RunUntilHasOneNonOverlappingLoopAndHonorsDeadline()
    {
        var clock = new ManualClock();
        await using var runtime = new AutoUIRuntime(clock, false);
        int calls = 0;
        var task = runtime.RunUntil(_ => { calls++; return Task.CompletedTask; }, clock.GetUtcNow().AddSeconds(5), TimeSpan.FromSeconds(3));
        Assert.AreEqual(1, calls);
        clock.Advance(3000);
        await SpinUntil(() => calls == 2);
        clock.Advance(2000);
        await task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreEqual(2, calls);
    }
    [TestMethod]
    public async Task ControlDoesNotImplicitlyShowBeforeAction()
    {
        await using var runtime = new AutoUIRuntime(installProviders: false);
        var provider = new FakeProvider { Exists = true };
        runtime.Register(ProviderKind.Window, provider);
        var control = runtime.Bind(AutoUISelector.Window("fixture"));
        await control.Click();
        Assert.AreEqual(0, provider.Shows);
        Assert.IsTrue(await control.ShowIfNotShowing());
        Assert.AreEqual(1, provider.Shows);
    }
    [TestMethod]
    public async Task AttachCachesFirstSuccessfulAccessAndRefreshesIdentity()
    {
        await using var runtime = new AutoUIRuntime(installProviders: false) { Options = new(0, 0, 1000) };
        var provider = new FakeProvider { Exists = true, RequiredProcess = "fixture" };
        runtime.Register(ProviderKind.Window, provider);
        var attached = await runtime.Attach(
            "fixture-window",
            AutoUISelector.Window("missing"),
            AutoUISelector.Window("fixture"));
        Assert.IsNotNull(attached);
        Assert.AreEqual("fixture", attached.AccessSelector.Process);
        var firstIdentity = attached.Identity;
        provider.Generation++;
        Assert.IsTrue(await attached.Exist());
        Assert.AreNotEqual(firstIdentity, attached.Identity);
        Assert.AreEqual(3, provider.Finds);
    }
    [TestMethod]
    public async Task AttachNeverDispatchesWhenAllCandidatesAreMissing()
    {
        await using var runtime = new AutoUIRuntime(installProviders: false) { Options = new(2, 0, 1000) };
        var provider = new FakeProvider { Exists = true, RequiredProcess = "fixture" };
        runtime.Register(ProviderKind.Window, provider);
        var attached = await runtime.Attach(
                "missing-window",
                AutoUISelector.Window("first"),
                AutoUISelector.Window("second"))
            .Retry(0);
        Assert.IsNull(attached);
        Assert.AreEqual(2, provider.Finds);
        Assert.AreEqual(0, provider.Actions);
    }
    private static async Task SpinUntil(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++) await Task.Delay(10);
        Assert.IsTrue(condition(), "Asynchronous continuation did not finish.");
    }
}

internal sealed class FakeProvider : IAutoUIProvider
{
    internal bool Exists, Multiple, FailAction;
    internal string? RequiredProcess;
    internal int Finds, Actions, Shows, Generation;
    internal object? LastHandle;
    public Task<IReadOnlyList<AutoUINode>> Find(AutoUISelector selector, AutoUINode? parent, AutoUIOperationContext context)
    {
        Interlocked.Increment(ref Finds);
        var matches = Exists && (RequiredProcess is null ||
            selector.Process?.Equals(RequiredProcess, StringComparison.OrdinalIgnoreCase) == true);
        IReadOnlyList<AutoUINode> nodes = !matches ? [] : Multiple
            ? [new(ProviderKind.Window, Generation), new(ProviderKind.Window, Generation + 1)]
            : [new(ProviderKind.Window, Generation)];
        return Task.FromResult(nodes);
    }
    public string Identify(AutoUINode node) => $"generation={node.Handle}";
    public Task Act(AutoUINode node, UiAction action, string? value, AutoUIOperationContext context)
    {
        context.ThrowIfCancellationRequested();
        LastHandle = node.Handle;
        if (action == UiAction.Show) Shows++;
        else Actions++;
        if (FailAction) throw new AutoUIFailure(FailureKind.Failed, "Fixture failure.");
        context.BeginActionDispatch();
        context.MarkActionDispatched();
        return Task.CompletedTask;
    }
    public Task<object?> Read(AutoUINode node, UiProperty property, AutoUIOperationContext context) => Task.FromResult<object?>(false);
    public Task<IReadOnlyList<AutoUIProbeNode>> Tree(AutoUINode node, int depth, int limit, AutoUIOperationContext context) =>
        Task.FromResult<IReadOnlyList<AutoUIProbeNode>>([]);
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class ManualClock : TimeProvider
{
    private long _milliseconds;
    private readonly List<ManualTimer> _timers = [];
    public override long TimestampFrequency => 1000;
    public override long GetTimestamp() => Interlocked.Read(ref _milliseconds);
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddMilliseconds(GetTimestamp());
    internal bool HasTimerAt(long milliseconds)
    {
        lock (_timers) return _timers.Any(timer => timer.Due == milliseconds);
    }
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        lock (_timers) { _timers.Add(timer); timer.Change(dueTime, period); }
        return timer;
    }
    internal void Advance(int milliseconds)
    {
        Interlocked.Add(ref _milliseconds, milliseconds);
        ManualTimer[] due;
        lock (_timers) due = _timers.Where(t => t.Due <= _milliseconds).ToArray();
        foreach (var timer in due) timer.Fire();
    }
    private sealed class ManualTimer(ManualClock clock, TimerCallback callback, object? state) : ITimer
    {
        internal long Due = long.MaxValue;
        public bool Change(TimeSpan dueTime, TimeSpan period) { Due = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : clock.GetTimestamp() + (long)dueTime.TotalMilliseconds; return true; }
        internal void Fire() { Due = long.MaxValue; callback(state); }
        public void Dispose() => Due = long.MaxValue;
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
