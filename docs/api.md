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

## 输入与焦点

所有真实输入、截图和 OCR 前必须由调用方显式执行 `ShowIfNotShowing()`/`Show()`。provider 不隐式抢占前台。

物理输入会检查 DPI、前台、窗口身份、可见区域、几何与遮挡。`Input` 替换文本；`TypeText` 追加；`Check` 和 `Uncheck` 设置明确目标状态。

## 浏览器

`AutoUIBrowser.Launch` 管理专用浏览器，`Connect` 连接用户明确提供的 CDP endpoint。专用连接关闭自有浏览器；CDP 连接只断开，不关闭外部页面。

`Open` 创建页面，`NavigateTo` 导航已有页面，导航后不会因失败创建第二个标签。DOM 查找必须显式限定 page/frame/element。

## 一次性调度

```csharp
var schedule = AutoUISchedule.Parse(args);
if (schedule is not null)
    await schedule.WaitAsync(cancellation);
```

- `--at <ISO8601-with-offset>`：等待绝对时间。
- `--delay <positive TimeSpan>`：等待相对时间。
- 两项互斥；未知、重复/多余、无效、无 offset 或已过去的时间明确失败。
- 没有参数返回 `null`，调用方直接继续。
- 等待使用 `TimeProvider` 和 CancellationToken，只执行一次，不提供 cron、重叠任务或恢复策略。

## 配置

Runner 配置优先级为命令行 > JSON 配置 > 默认值。公开配置仅支持重试、超时、浏览器、CDP、日志级别和进程临时目录，不支持 selector map。

诊断不记录输入内容、Cookie 或账号。截图、OCR 和树探针可能包含窗口文字，只在显式命令下输出。

Runner 退出码：0 表示初始化/探针成功，1 表示目标或后置条件不满足，2 表示参数/配置错误，130 表示取消。
