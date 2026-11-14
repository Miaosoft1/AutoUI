# API 与运行契约

## 结构

- `src\UiAutomation`：无应用业务依赖的公共库，包含操作契约、运行上下文与各 provider。
- `src\UiAutomation.Catalog`：应用/页面/元素枚举、定位映射与状态委托。
- `src\UiAutomation.Runner`：启动参数、纯净 UserFlow、探针与显式示例入口。
- `examples\UiAutomation.Flows`：普通 C# 过程，不直接依赖 Playwright、UIA 或 Win32。

库消费者创建 `await using var runtime = new AutomationRuntime { Catalog = new ApplicationCatalog() };`，通过 `using var scope = runtime.UseAsCurrent();` 将静态简写绑定到该上下文。也可以始终显式使用 `runtime.Bind(...)`，无需全局状态。

## 控件和 selector

| 方法 | 含义 |
| --- | --- |
| `runtime.Bind(Selector.Window(...))` | 保存窗口定位条件，进程/类名/标题取 AND |
| `DesktopApp.BindById(enum/string)` | 使用目录逻辑 ID，不是 HWND 或 UIA AutomationId |
| `DesktopApp.BindByName(name)` | 优先目录别名；没有别名时作为进程名 |
| `control.Child(selector/enum)` | 产生子作用域定位，不立即查找 |
| `await control.Find(selector/enum)` | 动态查找，成功返回同定位的 Control，否则 null |
| `Selector.AnyOf(...)` | 按声明顺序尝试替代定位；匹配歧义时停止 |
| `selector.Nth(index)` / `.First()` | 显式选择多匹配中的某项 |
| `selector.Visible()` | 将查找限定到可见元素 |

UIA 使用 `ByName`、`ByAutomationId`；浏览器使用 `Css/Role/Text/Label/Placeholder/XPath/Frame`；自绘应用使用窗口范围内的 `Ocr` 或经过校准的 `Point/AnchorPoint`。

`Find("名称")/FindByName/Click("名称")/ClickByName` 在桌面映射到 UIA Name，在网页映射到精确文本；需要无障碍名称或指定角色时显式使用 Role/Label。输入框的 GetText 返回当前值，普通 DOM 节点返回可见文本。自绘控件请使用已配置 OCR 的枚举，而不是假定 UIA Name 一定可用。

CSS 不能用于微信原生窗口。浏览器 iframe 要显式 `page.Child(Selector.Frame("iframe..."))`；常规 Playwright selector 支持开放 shadow DOM，但 XPath 不跨 shadow root。原生模态框应单独绑定，不将“同进程任意窗口”当成原窗口。

目录中的原生元素携带其页面归属；例如从主窗口请求“标题输入框”会定位到独立开播设置窗。网页元素仍相对于调用者的实际页面/弹层/行查找。

## Operation

```csharp
await control.Click().Retry(1).Interval(5000).Timeout(12000).WithCancellation(token);
Control? child = await control.Find(Selector.ByAutomationId("button-id"));
Task task = control.Click().Retry(0).AsTask();
```

方法调用本身不执行；首次 await/AsTask 才启动。同一操作只运行一次，启动后再改参数会抛 InvalidOperationException。重试参数在创建操作时从 runtime 快照，链式修改仅影响本次操作。

仅目标未找到时重试；首次查找不等待，后续查找之间等待 Interval。总超时包含间隔。已发出操作、歧义、失焦、不可用或不支持能力均不重放动作。Open 创建页面后不会因导航失败再创建第二页。

检查委托内的嵌套操作共享外层预算与动作派发标记，不会将多层默认重试相乘。UIA/操作系统已接收的同步命令无法撤回；取消阻止后续派发，浏览器将可取消的动作准备与有界的最终派发分离，不能保证撤销正在执行的命令。

## 读写和状态

- `Click/Input/TypeText/PressKey/Select/Check/Uncheck/Hover` await 后无业务返回值。
- `Input` 替换文本；`TypeText` 追加。物理键盘只在已验证的前台作用域执行。
- 无参数 `Check()` 是勾选；带委托 `Check(...)` 是状态检查。
- `IsSelected/IsChecked/IsEnabled/IsVisible` 返回 bool?；`GetText/GetUrl` 返回 string?。
- `Check(Func<Control, Task<bool?>>)` 支持未知状态；值类型委托可用泛型 Check，失败返回 null。复杂快照可用 `CheckStatus(check, unknown)` 明确指定未知值。
- `Exist()` 的 false 必须结合诊断判断；`IsAbsent()` 仅在父作用域仍可验证且目标确实不存在时返回 true。
- 配置错误与取消不会转成普通交互失败；预期错误通过 Diagnostic 输出，不静默吞掉。

## 焦点和视觉

`ShowIfNotShowing()` 成功表示已显示、非最小化且确认为前台；已满足返回 true。Windows 拒绝前置时返回 false，不模拟“成功”。

UIA 模式与 DOM 操作可在后台工作；真实输入/OCR 要求前台。屏幕截图检查窗口身份、覆盖区域、虚拟屏幕范围与几何变化。无法确定视觉内容来自正确窗口时失败，不自动切换至全屏 OCR。DPI 宿主必须声明 PerMonitorV2，Runner 已配置。

`Screenshot()` 返回由调用者 Dispose 的 Bitmap；`ReadOcr()` 读取当前窗口；`Recognize(bitmap)` 识别给定图片，不读取桌面。大图片按 Windows OCR 最大尺寸缩放，返回坐标映射回原图。

OBS 播放检查使用同一截图的文字锚点和白色图标；时间推进只能证明播放，时间静止不能证明暂停。选中源、暂停、播放和未知保持分离。

## 浏览器和探针

Launch 启动专用临时浏览器；Auto 按 Edge、Chrome 安装顺序选择。Connect 要求既有 CDP 端点。Tabs 返回实际标签页，Open 明确创建新标签页，NavigateTo 导航已有页。

释放专用连接会关闭其浏览器；释放 CDP 连接仅断开，不关闭外部页面。调用 Open 在外部浏览器新建的页面也归外部实例，断开后保留。

浏览器原生窗口前置依赖 CDP 进程映射；无法映射本地进程或窗口不唯一时明确失败，不猜选窗口。浏览器原生授权不是 DOM，必须使用校准后的独立窗口 selector。

`Probe(depth, limit)` 使用相同 provider，返回 Nodes 与 Truncated；节点包括 provider、名称、AutomationId、角色、边界、能力、深度和定位提示。DOM 探针不自动跨 iframe，需指定 frame；开放 shadow root 会遍历。UIA 树与 DOM 树不得作为长期节点引用缓存。

## 配置与宿主

运行参数覆盖配置，配置覆盖默认值。不自动加载旧配置、登录态或状态文件。

常用参数：`--config`、`--retry-times`、`--retry-interval-ms`、`--timeout-ms`、`--browser`、`--cdp-endpoint`、`--log-level`、`--temp-dir`。未知、重复或无效参数报错。`--temp-dir` 只修改当前宿主进程的环境，结束时恢复。

selector 覆盖示例（其中身份值必须来自实际探针，不要照填）：

```json
{
  "version": 1,
  "selectors": {
    "PageId.WeChatLogin": {
      "provider": "Window",
      "process": "Weixin",
      "className": "实际探针确认的类名",
      "name": "实际窗口标题"
    }
  }
}
```

日志默认只报告错误类别、操作与目标逻辑 ID，不保存截图、输入或登录数据；`info` 额外输出操作 ID、次数和耗时。`error` 与 `warning` 都保留操作失败信息，不能通过日志级别隐藏失败。截图、OCR、树输出可能包含用户界面文字，只在显式探针调用时输出；导出文件由使用者管理。

`RunUntil(Func<CancellationToken,Task>, DateTimeOffset, TimeSpan, CancellationToken)` 顺序等待每轮检查，按单一 interval 休眠，到截止时取消等待；不接受 async void，不自动下播。调用委托必须配合传入 token；不合作的用户代码无法由库强制终止。

Runner 退出码：0 表示空流程完成/明确后置条件成立，1 表示探针或过程不满足，2 表示参数/配置错误，130 表示取消。真实授权、邀请、商品修改及开播流程需要显式 `examples --execute`。
