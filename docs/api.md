# API 与运行契约

## 结构

- `src\Miaosoft.AutoUI`：selector、attach、operation、runtime、调度与 provider。
- `src\Miaosoft.AutoUI.Runner`：显式探针参数与空副作用宿主。
- `src\Miaosoft.AutoUI.Sample`：仅含顶层语句的浏览器/记事本示例。
- `tests\Miaosoft.AutoUI.Tests`：契约与可控 UI 测试。

## attach

```csharp
AutoUIAttachedTarget? window = await runtime.Attach(
    "target-window",
    AutoUISelector.Window(process: "target"),
    AutoUISelector.Window(className: "TargetWindowClass"));

AutoUIAttachedTarget? button = window is null ? null : await window.Attach(
    "target-button",
    AutoUISelector.ByAutomationId("Save"),
    AutoUISelector.ByName("Save"));
```

- 名称用于诊断，只是调用方提供的局部标签，不是全局 ID。
- 候选按声明顺序尝试；只有 Missing 才进入下一个候选。
- Ambiguous、参数错误、失焦、不可用与不支持能力不会回退。
- 成功缓存 provider、已命中 selector 和身份摘要。
- 后续动作动态解析已命中 selector，更新窗口/页面身份；不持有长期裸 HWND、UIA element 或 DOM node。
- `AccessProvider`、`AccessSelector`、`Identity` 是只读 attach 结果。

## selector

| 方法 | 含义 |
| --- | --- |
| `AutoUISelector.Window(process/className/title/processId)` | 精确范围的 Win32 窗口身份 |
| `ByName` / `ByAutomationId` / `ByControlType` | UIA 元素语义 |
| `Css` / `XPath` / `Role` / `Text` / `Label` / `Placeholder` | DOM selector |
| `Frame` | 显式 iframe 作用域 |
| `Ocr` / `Point` / `AnchorPoint` | 已校准窗口视觉定位 |
| `AnyOf` | 有序替代 selector，不消除多匹配歧义 |
| `Nth` / `First` | 调用方显式选取多匹配 |

CSS、UIA AutomationId、窗口类名和 OCR 文案不会被当成同一种身份。

## operation

```csharp
await target.Click().Retry(1).Interval(500).Timeout(5000).WithCancellation(token);
AutoUIControl? child = await target.Find(AutoUISelector.ByName("Name"));
Task task = target.Click().Retry(0).AsTask();
```

operation 首次 await/`AsTask()` 才执行，同一实例只执行一次。Retry 只覆盖未找到目标的查找；已发出点击、输入、提交或导航不会因后置检查失败重放。

预期交互失败返回 `null`/`false`/`unknown` 并发出 `AutoUIDiagnostic`。非法参数、非法 selector 和取消仍分别抛出异常。

`AutoUIRetryExecutor` 是 UI operation 与其他 transport 可复用的统一重试原语。它支持 None、Step、Flow，fixed/linear/exponential delay、deadline/cancellation 和显式 `Succeeded / Retryable / Failed / Unknown / Cancelled / NotDispatched`。`ActionDispatched=true` 的 Retryable 不再重试。

`AutoUIRuntime.OperationCompleted` 在每个顶层 operation 结束时交付成功、失败类型、尝试次数、dispatch state 与耗时。provider 在交付外部动作前调用 `BeginActionDispatch()`，动作明确完成后调用 `MarkActionDispatched()`；在已开始但无法确认完成的失败中，状态是 `Unknown`。`Diagnostic` 与 `OperationCompleted` 的每个订阅器互相隔离，订阅器异常不会改变 operation 结果，也不会阻止其他订阅器执行。

## scoped retry / recovery

`AutoUIScopedRetryExecutor` 是完整业务意图的独立执行层，不改变 `AutoUIOperation` 或 `AutoUIRetryExecutor` 的一次派发语义。

```csharp
var scope = new AutoUIScopedRetryScope<bool>(
    "complete-intent",
    AutoUIRetryScopeKind.Bundled,
    new("ready", VerifyCheckpointAsync),
    ObserveSuccessAsync,
    ExecuteWholeScopeAsync,
    [
        new("reset-to-ready", MatchesFailure, RecoverToCheckpointAsync)
    ],
    AutomaticRetry: true);

var result = await AutoUIScopedRetryExecutor.ExecuteAsync(
    scope,
    new AutoUIScopedRetryWindow(
        TimeSpan.FromSeconds(20),
        BusinessDeadline: businessDeadline,
        MaximumDispatches: 2,
        VerificationTimeout: TimeSpan.FromSeconds(2),
        MinimumDelay: TimeSpan.FromMilliseconds(100),
        MaximumDelay: TimeSpan.FromSeconds(1)),
    clock,
    cancellation);
```

- `AutoUIRetryScopeKind` 区分 `SingleStep` 和 `Bundled`；跨边界动作由上层组合独立 scope。
- `AutoUIScopedRetryCheckpoint` 提供名称和验证委托。recovery route 返回 `Recovered` 后仍必须通过该验证。
- `AutoUIScopedRetryRoute` 的匹配必须唯一：需要恢复时 0 条返回 `RecoveryUnavailable`，多条返回 `RecoveryAmbiguous`。未派发且 checkpoint 仍验证成功时，不需要 route，可退避后从 Resolve 重跑完整 scope。
- `AutoUIScopedRetryAttemptResult<T>` 显式表达 `Retry / Recover / Unknown / Failed`、派发和 postcondition 证据。
- 已派发 attempt 只有 `PostconditionNotReached=true`，并且 recovery 后 checkpoint 已验证，才允许完整重放。
- `AutoUIScopedRetryContext.MarkActionDispatched()` 必须在副作用前调用，整个 scope 与 recovery 共用 dispatch budget。
- `Error` 保留首次业务异常；recovery/verification 失败保存在 `RecoveryDiagnostics`。
- total/business deadline 取较早者；verify、delay 和 recovery 均使用同一 window、`TimeProvider` 与取消令牌。

机制、状态机和扩展方式见 [重试与恢复原理](retry-recovery.md)。

## OBS WebSocket

`ObsWebSocketClient` 使用内置 `ClientWebSocket` 实现 obs-websocket v5，不需要额外 NuGet：

```csharp
await using var obs = new ObsWebSocketClient(
    new ObsWebSocketConnectionOptions(
        new Uri("ws://127.0.0.1:4455"),
        password));

await obs.ConnectAsync(cancellation);
ObsVersion version = await obs.GetVersionAsync(cancellation);
IReadOnlyList<ObsSceneItem> items =
    await obs.GetSceneItemListAsync("Scene", cancellation);
await obs.SetSceneItemEnabledAsync("Scene", items[0].SceneItemId, true, cancellation);
```

- `CreateAuthentication` 实现标准 `base64(sha256(base64(sha256(password+salt))+challenge))`。
- 一个 receive loop 关联 requestId，一个序列化 send path 避免并发帧交错；事件在独立 channel 泵中回调。
- API 覆盖输入查询/创建/删除/设置、场景和场景项查询/增删、可见性/变换、媒体状态/播放/暂停/停止、音频监听/静音和虚拟摄像头。
- `requestStatus.result=true` 是写请求成功证明；正常路径不追加 GET。`result=false` 是明确失败。发送后断线/超时抛出 `ObsOperationUnknownException`，调用方只允许只读 reconcile，不得自动重发。
- `OperationCompleted` 提供 requestId、requestType、脱敏 request/response JSON、dispatch state、RPC status/comment、异常类型/消息与耗时；request/response 字段中的 password/token/cookie/authorization/credential 等值会被替换为 `[REDACTED]`。订阅器异常不会影响请求结果。
- 密码、salt、challenge、auth 不进入连接/错误的 `ToString()`。
- `ObsAudioMonitorType.MonitorOnly` 只能反映查询结果，不可写入。

## 输入与焦点

所有真实输入、截图和 OCR 前必须由调用方显式执行 `ShowIfNotShowing()`/`Show()`。provider 不隐式抢占前台。

物理输入会检查 DPI、前台、窗口身份、可见区域、几何与遮挡。`Input` 替换文本；`TypeText` 追加；`Check` 和 `Uncheck` 设置明确目标状态。

## 浏览器

`AutoUIBrowser.Launch` 管理专用浏览器，`Connect` 连接用户明确提供的 CDP endpoint。专用连接关闭自有浏览器；CDP 连接只断开，不关闭外部页面。

对 `Launch` 返回的浏览器可调用 `CreateContext(permissions)`。每个返回值有独立的 Cookie、权限和页面；`Tabs()` 只列该上下文的页面，`DisposeAsync()` 只关闭该上下文。原浏览器须活到其所有子上下文结束；关闭原浏览器会一起关闭子上下文。CDP 保留原有枚举行为，不支持 `CreateContext`。

`Launch` 的 `permissions` 在第一个标签打开前授予整个 context。`AutoUIBrowser.GrantPermissions` 在会话启动后补授权限：文档保留加载时的权限状态，所以调用方在补授后重新导航，让后续页面看到新授权。需要“登录页看不到、登录后才能用”的能力（例如本地服务访问）用后者，不要因为浏览器模式不同而让页面长期缺少权限。

`Open` 创建页面，`NavigateTo` 导航已有页面，导航后不会因失败创建第二个标签。DOM 查找必须显式限定 page/frame/element。

受控浏览器能力位于 `AutoUIBrowserControl`：

- `EvaluateAsync<T>` 在指定页面上下文执行调用方提供的脚本，并传播取消。
- `SubscribeNetwork` 按指定页面监听请求、响应和 WebSocket 帧；订阅可释放且不暴露业务 URL。回调运行在独立的长生命周期泵上，不继承订阅操作的超时预算；从回调发起的浏览器操作使用自己的完整超时。
- `SendRequest` 使用浏览器关联的 API request context 发送受控 HTTP(S) 请求，只接受明确方法和 JSON/form 输入。

浏览器 DOM action 与 `SendRequest` 只在 actionability/resolve 成功后进入 dispatch。请求已经交付但返回状态无法确认时报告 `Unknown`；尚未交付的 actionability、selector 或取消失败保持 `NotDispatched`。成功响应确认 `Dispatched`。

公共 API 不包含平台拉黑规则、Cookie 自动读取、请求头持久化或账号字段。监听和请求方必须限制 URL、目标用户和作用域，且不得重试已发送但未确认的写入请求。

网络订阅默认只返回请求/响应元数据。下游可以显式选择：

- `includePostData=true`：交付请求 POST body。
- `includeRequestHeaders`：仅交付名称 allowlist 中的请求头。
- `includeResponseText=true`：读取响应正文。
- `requestFilter` / `responseFilter`：在采集正文或事件前按 URL 限定范围。

```csharp
await using var subscription = await page.SubscribeNetwork(
    onRequest,
    onResponse,
    includePostData: true,
    includeResponseText: true,
    includeRequestHeaders: ["x-required-header"],
    requestFilter: url => new Uri(url).AbsolutePath == "/calibrated/request",
    responseFilter: url => new Uri(url).AbsolutePath == "/calibrated/response");
```

正文和敏感请求头只在 opt-in 时读取；响应 filter 必须在正文读取前执行。`DisposeAsync` 释放事件并等待已排队响应读取结束，回调异常不会被转成成功。

## 外部认证与二维码

`ExternalAuthenticationSession` 通过注入二维码截取、挑战展示和状态轮询委托，异步返回：

- `Succeeded`
- `Failed`
- `TimedOut`
- `Cancelled`
- `Unavailable`

公共实现不包含平台账号、URL、截图持久化或平台兼容 ID。二维码挑战可由调用方展示在页面或窗口中；轮询不重放已发出的提交或授权操作。

## 浏览器保活

`AutoUIKeepAlive.Start` 为一个保活 tab 维护周期刷新和登录状态检查：

- 默认和抖动由调用方配置；刷新只作用于保活 tab。
- `ResetActivity` 和 `RunOperationAsync` 重置下一次刷新计时。
- 业务操作与刷新互斥，避免刷新和点击、输入或导航并发。
- 状态检查返回 `false` 或无法判定时，保活进入结构化异常状态。
- 可选的 `FixedHeartbeat` 使用无抖动的固定节拍，活动不推迟下一拍；业务占用同一个操作门时跳过该拍，不产生失败结果。它使用调用方提供的可取消 `Probe` 替代默认刷新检查。超时会请求取消并等待检查退出，不启动并行补拍。`ShouldContinue` 在操作门内收到实际检查结果，可决定是否停止，不得在回调内重新进入同一个操作门。
- 可选的 `OnStopped` 在保活因失败停止时收到最终的 `AutoUIFailure`；观察者异常不会替换或清除原来的失败状态。

## 一次性调度

```csharp
var schedule = AutoUISchedule.Parse(args);
if (schedule is not null)
    await schedule.WaitAsync(cancellation);

var window = AutoUISchedule.ParseWindow(
    ["--duration", "30"],
    start: plannedStart,
    clock: runtime.Clock);
await window.RunWhileAsync(
    async linkedCancellation =>
    {
        await SampleAsync(linkedCancellation);
        return true;
    },
    TimeSpan.FromSeconds(30),
    cancellation);
```

- `--at <ISO8601-with-offset>`：等待绝对时间。
- `--delay <positive TimeSpan>`：等待相对时间。
- `ParseWindow` 支持互斥的一次性 `--ending <ISO8601-with-offset>` 或 `--duration <positive-seconds>`；可提供 `start` 作为相对时长锚点，或提供 `defaultDuration` 用于无参数默认窗口。默认拒绝已过期的显式结束时间；重放固定窗口并由调用方判定过期时，可使用 `requireFutureEnding: false` 的重载。结束仍须晚于传入的 `start`。
- `ParseStart` 接受带日期的绝对时间，或只有本地时刻的 `HH:mm` / `HH:mm:ss`；只有时刻时取该时刻的下一次出现（今日尚未到用今日，否则用明日），按本地时区和该日期自身的 offset 计算。带日期的值原样返回，已过去的时间由调用方拒绝。
- `RunWhileAsync` 持续执行回调到窗口结束或回调返回 `false`；每次等待使用 `TimeProvider` 和 CancellationToken。
- 两项互斥；未知、重复/多余、无效、无 offset 或已过去的时间明确失败。
- 没有参数返回 `null`，调用方直接继续。
- 等待使用 `TimeProvider` 和 CancellationToken，只执行一次，不提供 cron、重叠任务或恢复策略。

## 配置

Runner 配置优先级为命令行 > JSON 配置 > 默认值。公开配置仅支持重试、超时、浏览器、CDP、日志级别和进程临时目录，不支持 selector map。

诊断不记录输入内容、Cookie 或账号。截图、OCR 和树探针可能包含窗口文字，只在显式命令下输出。

Runner 退出码：0 表示初始化/探针成功，1 表示目标或后置条件不满足，2 表示参数/配置错误，130 表示取消。
