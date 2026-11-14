# UI Automation

Windows UI 自动化公共库与纯净运行环境。主程序只编排流程；UIA、Win32、OCR、图像判断和浏览器 DOM 由适配层处理。

**默认运行不启动应用、不登录、不点击、不执行示例流程。** 旧 AutoLive 业务入口、状态恢复、发布包和项目内旧数据已由本次迁移替换。真实平台选择器的兼容状态见 [迁移说明](docs/migration.md)。

## 开始使用

修改 [UserFlow.cs](src/UiAutomation.Runner/UserFlow.cs)，在 `Run` 中组织自己的流程：

```csharp
Control.SetRetryInterval(3000);
Control.SetRetryTimes(3);

var obs = DesktopApp.BindById(AppId.Obs);
if (!await obs.Exist().WithCancellation(cancellation))
    return;
if (!await obs.ShowIfNotShowing().WithCancellation(cancellation))
    return;

var media = await obs.Find(ObsElement.MediaSource).Retry(1);
if (media is null)
    return;
await media.Select();
bool? selected = await obs.Check(OBS.MediaIsSelected);
bool? playing = await obs.Check(OBS.MediaIsPlaying);
```

添加 `using UiAutomation.Catalog;` 即可引用应用枚举和状态委托。Runner 已安装目录并设置当前运行上下文，无需接触底层 UI 库。

```powershell
dotnet run --project .\src\UiAutomation.Runner -- run
dotnet run --project .\src\UiAutomation.Runner -- --help
dotnet test .\tests\UiAutomation.Tests\UiAutomation.Tests.csproj -c Release
powershell -NoProfile -File .\tools\publish.ps1
```

开发使用 .NET 10 SDK；桌面功能要求 Windows 交互式桌面。浏览器使用已安装的 Edge/Chrome，不自动下载浏览器。OCR 需要 Windows OCR 语言包。

若本机策略禁止执行 PowerShell 脚本，不必修改系统策略，可直接构建发布：

```powershell
dotnet publish .\src\UiAutomation.Runner -c Release -r win-x64 --self-contained true -o .\artifacts\UiAutomation-win-x64
```

## 核心约定

- `Bind` 只保存 selector，同一实例可反复检查窗口出现、关闭和重新打开。
- `await control.Click(...).Retry(1).Interval(5000)`：只在未找到目标时额外查找一次；只发出一次动作。未填写使用默认 `3` 次重试、间隔 `3000ms`，整次操作默认上限 `30000ms`。
- `Click/Input` 的 await 没有结果；`Find/Open` 返回控件或 null。返回的是可等待 `Operation`，需要普通 Task 时用 `.AsTask()`。
- 预期交互错误产生日志和 `runtime.Diagnostic` 事件，不由 Click 抛出；**await 完成不代表业务成功**，之后检查元素、URL 或状态。
- 参数/配置错误仍抛异常，取消正常传播。`IsSelected/IsChecked/Check` 用 null 表示无法判断。
- `Exist` 失败返回 false 并给出诊断。证明某元素消失应使用 `IsAbsent() == true`，不能把父页面失联或歧义当成删除成功。
- `ShowIfNotShowing()` 是显式的恢复/前置调用；其他操作不抢前台。真实鼠标键盘和屏幕 OCR 在失焦、遮挡时拒绝执行。
- 重复 await **同一个 Operation** 不会再次执行；每次新建操作才重新定位。
- “媒体源已选中”不等于“正在播放”，分别使用 `OBS.MediaIsSelected` 和 `OBS.MediaIsPlaying`。

## 浏览器

```csharp
await using var browser = await BrowserApp.Launch(BrowserKind.Auto, runtime);
if (browser is null) return;
var page = await browser.Open("https://example.com");
if (page is null) return;
await page.Click(Selector.Role("button", "登录")).Retry(1);
string? url = await page.GetUrl();
```

连接已开启调试接口的浏览器使用 `BrowserApp.Connect(endpoint, runtime)`。退出只断开外部实例，不关闭它的页面；专用实例由运行环境关闭。普通已打开但未启用调试连接的浏览器，不能假定支持 DOM 控制。

原生权限弹窗不属于网页 DOM，需独立的窗口绑定和显式操作；不会自动批准。

## 统一探针

```powershell
dotnet run --project .\src\UiAutomation.Runner -- probe windows
dotnet run --project .\src\UiAutomation.Runner -- probe tree --target AppId.Obs
dotnet run --project .\src\UiAutomation.Runner -- probe find --target AppId.Obs --name 媒体
dotnet run --project .\src\UiAutomation.Runner -- probe ocr --target AppId.Obs --show
```

探针默认只读，`--show` 才请求前置。浏览器探针可用 `--cdp-endpoint` 连接一个已有标签页，或 `--url` 明确新建专用页面。截图必须提供 `--out`，不会覆盖已有文件。

## 参数与示例

`--config .\config.json` 加载新格式配置；命令行覆盖配置，配置覆盖默认值。支持重试、超时、浏览器、CDP、日志级别和 selector 覆盖，参见 [API 与配置](docs/api.md)。

分类示例位于 [Procedures.cs](examples/UiAutomation.Flows/Procedures.cs)：环境检查、登录、OBS 准备/播放、彩排设置、商品添加/删除/讲解、开播/下播、守卫。

```powershell
# 仅预览，不执行：
dotnet run --project .\src\UiAutomation.Runner -- examples --flow rehearsal
```

执行示例必须另加 `--execute`。这些示例不是旧生产系统，不包含故障恢复、自动调度或无人值守保障。未校准的真实应用定位不要直接用于开播、授权或商品修改。

若系统临时目录不可写，可显式传入 `--temp-dir .\runtime-temp`；只修改宿主进程的 TEMP/TMP，不修改系统环境变量。
