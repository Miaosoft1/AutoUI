# 迁移说明

## 从旧 UiAutomation 命名迁移

公开项目已整体重命名：

| 旧名称 | 新名称 |
| --- | --- |
| `UiAutomation` | `Miaosoft.AutoUI` |
| `UiAutomation.Runner` | `Miaosoft.AutoUI.Runner` |
| `UiAutomation.Tests` | `Miaosoft.AutoUI.Tests` |
| `AutomationRuntime` | `AutoUIRuntime` |
| `Control` | `AutoUIControl` |
| `Selector` | `AutoUISelector` |
| `Operation` | `AutoUIOperation` |
| `BrowserApp` | `AutoUIBrowser` |

这是破坏性重命名，不保留旧命名兼容层。

## Catalog 与业务代码

公开仓库删除了：

- `UiAutomation.Catalog`；
- `AppId`/`PageId`/元素 enum；
- ElementDefinition、IElementCatalog 与 selector override；
- 示例业务流程和业务状态 delegate。

具体窗口、按钮、链接、OCR 词、页面关系和业务后置条件应由下游流程显式提供。参考文本只能由对应流程显式读取，不能被公共 runtime 自动解析。

本地业务可放在 `private\Miaosoft.AutoUI.Flows`。`.gitignore`、solution、NuGet 和发布脚本都不得包含 `private\`。

## attach 替代目录 ID

使用 `runtime.Attach` 或已 attach 父目标的 `Attach`：

```csharp
var target = await runtime.Attach(
    "target-window",
    AutoUISelector.Window(process: "process-name"),
    AutoUISelector.Window(className: "WindowClass"));
```

候选仅是本次流程的局部字符串，不是全局应用 ID。attach 缓存成功访问方式与身份摘要，后续操作仍动态验证并可能更新身份。

## Sample 替代公开业务示例

公开 Sample 只包含：

1. 一次性 `--at`/`--delay` 解析。
2. 本地 `data:` 浏览器页面按钮交互。
3. 新启动 Notepad 的 PID 限定窗口与 UIA 编辑控件交互。

Sample 不声明 class 或 method。它不是旧生产流程的兼容入口，也不会连接真实账号。

## 验证边界

自动测试使用 Fake provider、ManualClock、自建 UIA 窗口、合成 OCR、无账号 Playwright 页面和本地浏览器。公开测试不对真实平台执行授权、提交、删除、开播或登录操作。

真实下游应用 selector 的兼容性必须由对应业务仓库自行校准，不在本基础设施仓库声明平台兼容。
