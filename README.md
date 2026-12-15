# Miaosoft.AutoUI

面向 Windows 的 .NET 10 UI 自动化基础设施。`Miaosoft.AutoUI` 统一封装 Win32/UIA、浏览器 DOM、OCR/视觉访问、可取消 operation、attach 与一次性调度。

公开项目不包含账号、登录、直播、商品、窗口目录或具体平台 selector。业务流程应放在独立下游项目中。

## 项目

- `src\Miaosoft.AutoUI`：可打包的公共库。
- `src\Miaosoft.AutoUI.Runner`：只读探针和无业务副作用的宿主。
- `src\Miaosoft.AutoUI.Sample`：顶层语句示例，串行操作本地浏览器页面和新启动的记事本。
- `tests\Miaosoft.AutoUI.Tests`：MSTest 测试。
- `private\`：默认忽略的本地业务目录，不加入 solution、NuGet 包或发布产物。

## 要求

- Windows 交互式桌面。
- .NET 10 SDK。
- 已安装 Edge 或 Chrome；库不会下载浏览器。
- OCR 功能需要 Windows OCR 语言包。
- 发出真实输入的宿主必须声明 PerMonitorV2 DPI 感知。
- Playwright 默认只随发布复制 Windows x64 Node 驱动；其他平台不受支持。

## Sample

Sample 先解析一次性调度参数；没有调度参数时立即执行。

```powershell
dotnet run --project .\src\Miaosoft.AutoUI.Sample
dotnet run --project .\src\Miaosoft.AutoUI.Sample -- --delay 00:00:05
dotnet run --project .\src\Miaosoft.AutoUI.Sample -- --at 2026-12-01T09:00:00+08:00
```

Sample 打开本地 `data:` 页面并点击固定按钮，随后启动一个新 Notepad 进程，使用 PID 限定窗口，通过 UIA 自动化 ID 或 Edit ControlType attach，输入固定非敏感文本，验证后清空。Sample 不声明 class 或 method，不访问网络、账号或业务平台。

## 调度

`AutoUISchedule.Parse` 解析一次性 `--at`/`--delay`；`AutoUISchedule.ParseWindow` 解析 `--ending`/`--duration` 窗口；`AutoUISchedule.ParseStart` 解析开始时间，带日期的值按绝对时间，只有本地时刻（`HH:mm` 或 `HH:mm:ss`）时取该时刻的下一次出现——今日尚未到用今日，否则用明日。

## OBS WebSocket

`Miaosoft.AutoUI.Obs` 提供不含任何业务场景或账号的 obs-websocket v5 客户端：

- Hello/Identify 鉴权、requestId 关联、RPC 状态和事件回调。
- 输入/场景/场景项查询、媒体状态与播放控制、创建/删除输入与场景项、设置与变换。
- 音频监听/静音、场景项可见性、虚拟摄像头状态与开关。
- 正常写请求以 `requestStatus.result=true` 为成功；连接中断后已发送、未响应的操作返回 `Unknown`，不会自动重发。
- `MONITOR_ONLY` 不接受写入；OBS 33 会将该值静默改成 `MONITOR_AND_OUTPUT`。
- `OperationCompleted` 诊断包含关联 ID、脱敏 request/response 数据、dispatch state、RPC status/comment、异常与耗时；单个订阅器异常不会改变请求结果。

公共库不读取 OBS 原生配置、不知道密码文件位置，也不包含直播流程、场景名称或素材路径。

## attach 与 selector

```csharp
await using var runtime = new AutoUIRuntime();

var window = await runtime.Attach(
    "notepad",
    AutoUISelector.Window(processId: processId))
    .Retry(10).Interval(250);

var editor = window is null ? null : await window.Attach(
    "editor",
    AutoUISelector.ByAutomationId("ContentRichEditBox"),
    AutoUISelector.ByControlType("Edit"));
```

attach 按顺序尝试候选，只在未找到时继续。歧义不会静默选择第一个。成功后仅缓存 provider、访问 selector 和身份摘要；每次操作动态解析目标并重新验证窗口/页面身份，不缓存裸 HWND、UIA element 或 DOM node。

下游业务必须显式提供搜索字段、URL 和后置检查。公开库没有应用 ID、页面 ID、Catalog 或 selector override。

## target retry 与 scoped recovery

`AutoUIOperation` / `AutoUIRetryExecutor` 只重试明确未派发的目标解析；已经发出的 click、input、navigation 或 submit 不会因后置检查失败而盲目重放。

顶层 operation 通过 `OperationCompleted` 报告 `NotDispatched`、`Dispatched` 或无法确认的 `Unknown`。浏览器 action 在 actionability resolve 后才开始 dispatch；诊断与完成订阅器相互隔离。

完整业务意图使用独立的 `AutoUIScopedRetryExecutor`。scope 可以是 `SingleStep` 或 `Bundled`。未派发且 checkpoint 仍有效时，可以退避后重新 Resolve 整个 scope 而无需 recovery route；checkpoint 失效或已派发时，只有唯一匹配 route 恢复并验证 checkpoint 后才允许完整重放。它与 target retry 不共享执行语义，并使用同一个 total/business deadline、dispatch budget、verify timeout、bounded backoff、`TimeProvider` 和取消令牌。`Unknown` 只能观察或恢复，不能授权再次派发。

详见 [重试与恢复原理](docs/retry-recovery.md)。

## 浏览器会话与权限

`AutoUIBrowser.Launch` 打开专用浏览器，`permissions` 在第一个标签打开前授予整个 context。`AutoUIBrowser.GrantPermissions` 在会话启动后补授权限；调用方随后重新导航，让新文档看到授权。登录页和登录后页面需要不同权限时这样做，不要按浏览器模式让页面长期缺少能力。

在专用浏览器上调用 `CreateContext()` 可新建隔离的 Cookie、权限和标签环境。各子上下文可单独释放；原浏览器最后释放。

## 浏览器网络订阅

`AutoUIBrowserControl.SubscribeNetwork` 默认只返回请求/响应元数据。请求体、响应正文和请求头均为 opt-in；可在读取正文前通过 URL filter 限定范围，并用 header allowlist 限制敏感字段。订阅在释放时等待已排队响应读取结束。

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

## Runner

```powershell
dotnet run --project .\src\Miaosoft.AutoUI.Runner
dotnet run --project .\src\Miaosoft.AutoUI.Runner -- probe windows
dotnet run --project .\src\Miaosoft.AutoUI.Runner -- probe tree --process notepad
dotnet run --project .\src\Miaosoft.AutoUI.Runner -- probe find --process notepad --automation-id ContentRichEditBox
dotnet run --project .\src\Miaosoft.AutoUI.Runner -- --help
```

`run` 和无参数只初始化基础设施，不启动应用、不连接浏览器、不读取账号、不发出 UI 输入。探针默认只读，`--show` 才请求前置。

## 构建与测试

```powershell
dotnet test .\tests\Miaosoft.AutoUI.Tests\Miaosoft.AutoUI.Tests.csproj -c Release
dotnet build .\Miaosoft.AutoUI.slnx -c Release
dotnet pack .\src\Miaosoft.AutoUI\Miaosoft.AutoUI.csproj -c Release
```

详见 [API 契约](docs/api.md) 和 [迁移说明](docs/migration.md)。

## 许可证

MIT。详见 [LICENSE](LICENSE)。
