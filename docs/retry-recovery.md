# 重试与恢复

`AutoUIRetryExecutor` 与 `AutoUIScopedRetryExecutor` 解决不同问题，不能互相替代。

## 两层责任

### target retry

`AutoUIOperation` / `AutoUIRetryExecutor` 只重试目标解析或其他明确未派发的失败。普通 operation 一旦发出 click、input、navigation 或 submit，就不再因后置检查失败盲目重放。`ActionDispatched=true` 是硬门禁。

### scoped business-intent recovery

`AutoUIScopedRetryExecutor` 为一个完整、无业务绑定的意图管理一个共享窗口。它可在唯一恢复路径重建已命名检查点后，重新执行：

- `SingleStep`：一个必须完整 Resolve、Dispatch、Verify 的局部步骤。
- `Bundled`：共享同一检查点、必须一起重放的一组步骤。

跨系统或边界不同的动作不要放进一个万能 scope；上层按顺序组合多个独立 scope。

### 多实现执行

当同一业务意图存在多个可兼容实现时，使用 `ExecuteImplementationsAsync` 包装一组独立的
`AutoUIScopedRetryScope<T>`。每个实现先在自己的 window 内完成完整重试/恢复状态机；只有该执行结果
标记 `CanSwitchImplementation=true` 时才会进入下一个实现。这个标记仅代表已证明当前候选未完成且可安全
尝试其他候选：未派发失败，或派发后显式证明 postcondition 未达到且恢复没有额外派发。

`Unknown`、`Aborted`、取消及无法证明可切换的失败都会停止整个序列。`Unknown` 不会因为存在另一个
实现而变成可重试。实现的名称必须唯一；所有实现的 `BusinessDeadline` 必须一致。`TotalTimeout` 是每个
实现各自的预算，累计执行仍受共享业务 deadline 限制。调用方负责按兼容性与历史结果确定传入顺序；
公共 executor 不解释候选含义，也不记录或排序兼容性状态。

```csharp
var implementations = new[]
{
    new AutoUIScopedRetryImplementation<bool>(
        "protocol",
        protocolScope,
        new(TimeSpan.FromSeconds(10), BusinessDeadline: businessDeadline)),
    new AutoUIScopedRetryImplementation<bool>(
        "ui",
        uiScope,
        new(TimeSpan.FromSeconds(10), BusinessDeadline: businessDeadline))
};

var result = await AutoUIScopedRetryExecutor.ExecuteImplementationsAsync(
    implementations, clock, cancellation);
```

## 状态机

1. 先观察最终 postcondition。已经完成时直接成功，不派发。
2. 验证当前 scope 的已命名 checkpoint。
3. 只有 checkpoint 已验证时才执行完整 scope；每次从 Resolve/读取当前状态开始，不复用旧目标。
4. attempt 返回 `Succeeded / Retry / Recover / Unknown / Failed`，并显式记录派发和 postcondition 证据。
5. `Retry` / `Recover` 若明确未派发，先重新验证 checkpoint。checkpoint 仍有效时只等待 bounded backoff，然后从完整 Resolve 重新执行整个 scope，不需要 recovery route；这是 target/focus 变化后的无状态重试。
6. checkpoint 不再有效，或 attempt 已派发时，failure evidence 才与每个 route 的 `Matches` 匹配：
   - 0 条：没有自动恢复；请求自动重试时返回 `RecoveryUnavailable`。
   - 1 条：执行该 route。
   - 多于 1 条：返回 `RecoveryAmbiguous`，不得选择第一个。
7. recovery action 使用同一个 window、deadline、取消令牌和 dispatch budget。
8. recovery 返回 `Recovered` 后，executor 必须再次验证 checkpoint；只说“命令已返回”不算恢复。
9. 先重新观察最终 postcondition。尚未完成且派发安全证据成立时，才重放完整 scope。
10. window、dispatch、验证或取消预算耗尽时停止。

恢复是 **reset-to-checkpoint**，不是 transaction rollback。route 负责把当前状态带回已验证 checkpoint，不要求撤销每个底层动作。

## 派发安全门禁

已派发的 attempt 只有同时满足以下条件才可能重放：

1. attempt 明确返回 `PostconditionNotReached=true`，证明最终状态没有达到；
2. 有且仅有一条匹配 recovery route；
3. route 返回 `Recovered`；
4. checkpoint 的验证回调在 recovery 后返回 `true`；
5. 最终 postcondition 仍未完成，并且 dispatch budget 尚未耗尽。

`Unknown` 只能继续观察或执行 recovery；验证 checkpoint 后仍不得授权下一次 dispatch。如果 recovery 期间最终 postcondition 已达成，可以收敛为成功。

未派发的 `Retry` / `Recover` 不涉及副作用撤销或 checkpoint 重建。只要 checkpoint 重新验证成功，就可以退避后从完整 Resolve 重跑；即使 scope 没登记 recovery route 也可以这样做。若 checkpoint 已失效，则零 route 仍返回 `RecoveryUnavailable`。

确定性参数、兼容性、身份或权限失败不登记自动 route，应返回 `Failed`。缺少已校准 route 时不要空实现、坐标 fallback 或 success-shaped result。

## API

```csharp
var window = new AutoUIScopedRetryWindow(
    TimeSpan.FromSeconds(20),
    BusinessDeadline: clock.GetUtcNow().AddSeconds(15),
    MaximumDispatches: 2,
    VerificationTimeout: TimeSpan.FromSeconds(2),
    MinimumDelay: TimeSpan.FromMilliseconds(100),
    MaximumDelay: TimeSpan.FromSeconds(1));

var scope = new AutoUIScopedRetryScope<bool>(
    "complete-intent",
    AutoUIRetryScopeKind.Bundled,
    new AutoUIScopedRetryCheckpoint(
        "ready",
        cancellation => checkpointProvider.VerifyReadyAsync(cancellation)),
    cancellation => ObserveFinalStateAsync(cancellation),
    async context =>
    {
        await ResolveCurrentTargetsAsync(context.Cancellation);
        context.MarkActionDispatched();
        await DispatchEntireScopeAsync(context.Cancellation);
        return AutoUIScopedRetryAttemptResult<bool>.Retry(
            new TimeoutException("Postcondition was not verified."),
            actionDispatched: true,
            postconditionNotReached: true);
    },
    [
        new AutoUIScopedRetryRoute(
            "reset-to-ready",
            evidence => evidence.Disposition == AutoUIScopedRetryDisposition.Retry,
            async context =>
            {
                await ResetStateAsync(context.Cancellation);
                return AutoUIScopedRetryRecoveryResult.Recovered();
            })
    ],
    AutomaticRetry: true);

var execution = await AutoUIScopedRetryExecutor.ExecuteAsync(
    scope, window, TimeProvider.System, cancellation);
```

`MarkActionDispatched()` 必须紧接在真实副作用之前调用；它在 dispatch 前消耗共享预算并在耗尽时阻止动作。`ActionDispatched` 仍作为 attempt/recovery 的结构化证据返回，两者必须一致。

`AutoUIScopedRetryExecution<T>` 保留首次业务异常于 `Error`。route 异常、checkpoint 未验证和 route unavailable 只进入 `RecoveryDiagnostics`，不会覆盖原始异常。

`AutoUIScopedRetryAttemptResult<T>.Failure` 可带 `postconditionNotReached: true`，但调用方必须有明确证据证明该
派发未达到 postcondition；这才允许切换兼容实现。`Abort(error)` 表示不可继续尝试其他实现的终止条件，
例如权限或账号级限制。

## Retry window

一个 business intent 只有一个 window 所有者。`TotalTimeout` 与可选 `BusinessDeadline` 的较早者是最终 deadline；attempt、verify、recovery、backoff 和 replay 共用它。

- `MaximumDispatches` 覆盖完整 scope 和 recovery action，不由子步骤各自追加。
- 未派发、checkpoint 仍有效的 fresh Resolve retry 不消费 dispatch budget；它仍受 deadline、verify timeout、backoff 和取消预算约束。
- `VerificationTimeout` 单独限制每次 postcondition/checkpoint probe，禁止无限观察。
- delay 使用 fixed、linear 或 exponential 策略，并始终受 minimum/maximum 限制。
- `TimeProvider` 和 `CancellationToken` 使时间、取消和 deadline 可测。
- 取消优先返回 `Cancelled`；deadline 返回 `DeadlineExceeded`。

## 路由登记清单

登记 route 前明确：

1. scope 的 `SingleStep` / `Bundled` 边界；
2. checkpoint 名称和可独立验证的 proof；
3. 完整 steps 和每次重放时必须重新 Resolve 的目标；
4. 成功 postcondition；
5. 允许重发的 postcondition/precondition 证据；
6. `Matches` 唯一识别的 failure evidence；
7. recovery action 及其可能产生的 dispatch；
8. recovery 后 checkpoint proof；
9. shared window 与 deterministic failure 分类；
10. original error 和 diagnostics 的日志字段。

## 测试

优先固定 `TimeProvider`、fake state provider 和本地 fixture。重点覆盖：

- total/business deadline 的较早边界；
- maximum dispatch、bounded backoff、verify timeout 和取消；
- 0/1/多 route；
- recovery 后 checkpoint 验证；
- SingleStep/Bundled 的完整重放；
- `Unknown` 不再派发；
- 多实现执行先耗尽单一 scope 的重试，再按明确的安全证据切换；`Unknown` 和 `Aborted` 停止序列；
- recovery、ambiguity、deadline 后仍保留 original error。

测试不得访问生产端点执行真实副作用。
