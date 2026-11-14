---
description: Repository-wide agent coding rules for the Windows UI automation library, catalogue, runner, and example flows.
applyTo: '**/*'
---

# Agent 编码规范

## 目标与项目结构

- 项目是面向 Windows 的 .NET 10 UI 自动化类库和运行环境。主程序/宿主负责组织流程；UIA、Win32、OCR、视觉判断和 Playwright DOM 由公共适配层处理。
- 保持项目边界和单向依赖：
  - `src/UiAutomation`：通用 selector、Control、Operation、runtime 和 providers。
  - `src/UiAutomation.Catalog`：应用、页面、元素定义及应用级状态判断。
  - `src/UiAutomation.Runner`：启动参数、纯净宿主与探针入口。
  - `examples/UiAutomation.Flows`：可选的流程示例。
  - `tests/UiAutomation.Tests`：契约和可控 UI 测试。
- 依赖方向为 `Catalog -> UiAutomation`、`Runner -> Catalog/Examples`、`Examples -> Catalog/UiAutomation`。**通用库不得依赖应用目录、Runner 或具体业务流程；Example 不得直接依赖 Playwright、UIA 或 Win32。**
- 沿用现有 C# 风格：文件范围 namespace、nullable reference types、隐式 using、异步 API 和现有格式。新依赖只在确实需要且更新 `.csproj` 等依赖清单后引入。

## 分层和职责

- 通用库只处理交互机制、定位、错误/诊断、取消、资源生命周期和能力边界；不得加入微信登录、直播状态机、商品策略、调度、自动恢复或告警处置规则。
- 应用差异放入 Catalog：稳定 enum ID、页面归属、selector、状态 delegate，以及来源/校准状态。复用现有定义，不在流程代码里散布界面文本、坐标或 CSS。
- 流程放入 Runner 中明确选择的用户流程，或 `examples/` 独立过程；默认空流程必须不启动应用、不连接浏览器、不读取账号状态、不发出 UI 输入。
- 一个逻辑控件由稳定 selector 描述；不要把 HWND、UIA element、DOM node、截图坐标或 Playwright locator 当作可长期复用的身份。
- 优先精准的最小改动。不要以重构为由恢复已移除的生产业务系统或增加配置层、插件框架、工作流 DSL、模糊定位兜底。

## Selector 与 provider

- 保留平台语义：Win32 负责窗口和 HWND 生命周期；UIA 负责原生可访问性树和 Pattern；Browser 负责 Playwright DOM、frame 和支持的 shadow DOM；OCR/视觉只用于明确校准的自绘界面。
- 不得把 CSS、XPath、UIA AutomationId、窗口类名和 OCR 文案混为同一 selector 类型。不得声称一种 provider 可以直接定位另一种 provider 的元素。
- selector 必须显式声明范围、匹配模式和应用归属。窗口身份过滤要精确；多匹配默认报歧义。只有调用者显式请求 `.First()`/`.Nth()` 或有依据的 alternatives 时才可选取候选，禁止静默选第一个。
- `AnyOf` 只表示有序候选，不得用它掩盖匹配歧义或扩大窗口身份。检查候选结果时保留实际 provider 和失败原因。
- 每次操作动态重新解析 selector，并验证父作用域与窗口/进程身份；处理窗口关闭、重建和 HWND/PID 重用。不能用“初次绑定成功”推断后续句柄仍有效。
- 新增或迁移应用定位时保留来源和证据状态。区分源码旧候选、历史观测、夹具验证、实机校准、用户覆盖；没有验证的数据必须标为待校准，不能编造 AutomationId 或宣称真实应用兼容。
- selector、配置和用户输入先做明确校验。非法 selector/正则/范围属于参数错误，不得吞掉后返回空结果或伪装成未找到。
- 不跨 frame/shadow root 猜测元素对应关系；业务 ID 去重、账号核对等业务规则属于应用流程。

## Operation、重试和错误处理

- UI 动作与查找按现有 awaitable `Operation` / `Operation<T>` 约定实现。链式参数只对本次 operation 生效；必须在首次 await/`AsTask()` 前配置。重复 await 同一 operation 不得重复执行副作用。
- Retry 次数表示“首次查找后额外尝试次数”。**只有目标未找到可重试**；不得为完成业务后置检查而重放点击、输入、打开页面、授权或提交操作。
- 重试必须受单次总超时、interval、取消令牌和共享的嵌套 operation 预算约束。不得将默认 retry 乘法叠加，或创建不受外层 deadline 管理的轮询。
- 操作 await 正常完成不代表业务成功。动作发出后的成功条件由调用流程显式检查 URL、控件状态、页面变化或状态 delegate。
- 找不到、歧义、失焦、不可用、无此能力、超时等预期交互失败，按库契约记录结构化诊断并返回相应的 null/false/unknown；不得用成功形返回值或吞掉异常。配置/参数错误仍抛出明确异常，取消正常传播，未预期缺陷不得被宽泛 `catch` 静默处理。
- catch 必须限定异常类型和恢复范围；资源清理失败不得覆盖原始异常。诊断避免记录输入文本、Cookie、账号、敏感 URL 查询串和无关页面内容。
- 校验所有默认值和覆盖值。状态读取失败用 `null`/显式 unknown，不把“不可观察”简化为 `false`；对空值不增加隐式合理化或静默默认。

## UI 输入和焦点安全

- 所有可能发出真实输入的步骤必须由调用者显式执行 `ShowIfNotShowing()`/`Show()`；Find、Click、Input、Check、导航及 provider 不得暗中抢前台。
- 显示/前置要核验请求实际成功、窗口身份未变且不是最小化状态。失败返回约定结果并记录诊断，不能只检查 Windows API 的请求返回值。
- 真实鼠标、键盘和屏幕截图/OCR 前要校验正确交互式桌面、DPI、前台、窗口几何、可见/未遮挡范围和元素仍处于预期窗口。无法证明安全时停止该操作，不按旧坐标猜测。
- 多窗口/弹窗分别绑定清晰 owner/page；“同进程”不等于任意同进程窗口可操作。截图跨窗口/弹窗时使用正确窗口范围，不以全屏 OCR 命中替代授权弹窗归属。
- 串行化物理输入，逐次检查取消和截止时间；取消后不得继续发送键盘/鼠标事件。截图及 Bitmap、浏览器、provider 和 OS handle 必须明确释放。
- 输入方法区分替换文本与逐字追加。操作后验证焦点/状态，不声称已输入成功。Toggle/Check/Select 应设定明确目标状态，不用不确定状态的盲目翻转。
- OCR、图像和坐标规则是特定应用适配，不是通用坐标工具；坐标必须相对显式窗口/区域，分辨率、缩放或布局变化时要拒绝陈旧目标。

## 浏览器

- 使用 `BrowserApp.Launch` 管理专用实例，或使用用户显式提供的 CDP endpoint 连接现有调试实例。不能因 Edge/Chrome 已运行就假定可以接管 DOM。
- 清楚区分本进程启动的浏览器资源与外部连接资源。释放外部 CDP 连接只能断开，不能关闭用户浏览器、context 或现有页面。
- `Open` 创建页面，`NavigateTo` 导航已有页面；区分创建失败、已创建后导航失败，不得重试而产生重复标签页/副作用。
- DOM 操作以 page/frame/元素为显式作用域；原生浏览器权限窗口走 desktop provider，不用页面 DOM 替代。
- Playwright 错误分类不能依赖易变的模糊字符串去重试副作用；导出的错误信息必须对敏感 URL 做保护。

## Catalog 与状态 delegate

- 新增应用定位时在对应的 `AppId`、`PageId` 或元素 enum 中定义稳定逻辑 ID，并在 Catalog 集中登记 selector、窗口/页面归属、来源和证据状态。
- 状态 delegate 只计算可观察的应用状态并返回 true/false/unknown 或明确定义的快照；不执行隐式点击、不做轮询、不修改 UI。
- 不混淆相似状态：例如“OBS 媒体源已选中”不同于“媒体正在播放”；选中通过 SelectionItem，播放通过已校准图标/时间证据。
- 应用级识别词、OCR 区域、图标、颜色、正则和页面 URL 都从 Catalog/专用 helper 复用；语言/页面变化要失败为 unknown 或诊断，不误报状态。
- 目录覆盖必须验证 enum/ID 存在和 selector 有效；未校准或高风险 selector 应拒绝使用，直到获得显式覆盖或证据。

## Runner、流程和配置

- 参数优先级固定为命令行 > 新版本配置 > 默认值；未知参数、重复项、非法数字/枚举/URL/版本明确失败。不得为兼容旧配置而悄悄把旧业务状态、账号或会话加载到新运行时。
- 启动默认保持空流程。探针默认只读；有副作用的流程、授权、选择、提交或删除必须由用户明确选择，示例运行需要显式执行标志。
- 流程是普通可测试的 async C# 方法：依次执行、检查前置条件和业务后置条件、传递 `CancellationToken`；禁止 `async void`、无界轮询、重叠轮询及把异常/诊断的缺失当成功。
- 通用 `RunUntil` 仅做可取消的异步轮询和 deadline 管理；异常处置、告警、是否下播或人工确认由调用方决定。
- 示例必须用安全可控输入，不写入真实账号、商品 ID、Cookie、Webhook、登录目录或用户本地路径。
- 新增或调整公开 API 时同步更新 `README.md` 和 `docs/api.md`；调整历史定位、校准状态或迁移事实时更新 `docs/migration.md`。

## 测试与验证

- 使用现有 MSTest 与 `.NET 10` 工程，不引入第二个测试框架。行为改动增加少量聚焦测试，不写只复述实现的测试。
- 优先可控 provider/时钟、合成图像、自建 UIA 窗口和本地浏览器 fixture；测试不得访问真实账号或生产平台做授权、开播、选品、提交、下播或删除。
- 覆盖边界：首次查找 + N 次重试、interval/deadline/cancel、歧义、窗口关闭重建、取消后不再输入、动作不被重复派发、unknown 与业务后置检查、资源 owner。
- 浏览器测试用本地页面验证 DOM、frame、shadow、表单、状态和资源生命周期；不要依赖真实平台结构。
- 验证默认 Runner 空流程不触碰 UI；发布包不携带旧业务、用户数据、截图、日志、浏览器 profile 或运行时凭据。
- 通常先运行 `dotnet test .\tests\UiAutomation.Tests\UiAutomation.Tests.csproj -c Release`，再按改动范围运行 `dotnet build .\UiAutomation.slnx -c Release` 和发布验证。报告真实运行的命令和实际结果，不把旧历史结果说成本次验证。

## 改动方式

- 编辑前先读被修改文件及其直接调用者、相关测试与契约文档；尊重已有未相关改动。
- 使用小范围、一致的改动；不重置、删除或格式化无关内容。删除旧数据/产物前必须先确认它们是明确在本项目、明确属于清理范围且不跨越 reparse point/符号链接。
- public API 要维持 nullable 与异步语义，避免无必要的 `as any` 等降级类型手段、静态可变全局状态及隐藏生命周期。
- 代码注释仅解释不显然的安全、状态或 provider 约束；命名优先表达能力、作用域与是否有副作用。
- 完成时说明变更、测试、不能完成的真实应用校准或环境限制；不要承诺未实际验证的界面兼容性。
