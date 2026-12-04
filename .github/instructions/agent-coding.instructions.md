---
description: Repository rules for the open-source Miaosoft.AutoUI Windows automation infrastructure.
applyTo: '**/*'
---

# Agent 编码规范

## 边界

- `src\Miaosoft.AutoUI` 是无业务依赖的基础库。
- `src\Miaosoft.AutoUI.Runner` 仅包含探针和空副作用宿主。
- `src\Miaosoft.AutoUI.Sample` 仅使用顶层语句演示一次性调度、本地浏览器和 Notepad。
- `tests\Miaosoft.AutoUI.Tests` 使用 MSTest、可控 provider/时钟和本地 fixture。
- `private\`、账号、真实平台 selector、截图、Cookie、profile、日志和业务配置不得提交、打包或发布。
- 通用库不得反向引用 Runner、Sample 或 `private\`。

## 命名

- 项目、NuGet 包和命名空间使用 `Miaosoft.AutoUI`。
- 类使用 `AutoUI...`，不保留 `UiAutomation` 兼容 API。
- 不声明业务 AppId/PageId/元素 enum、Catalog、selector override 或应用状态 delegate。
- 下游流程显式提供名称、URL、selector 和后置条件；参考文本只能由对应流程显式读取。

## Selector、attach 与 provider

- Window、UIA、Browser、OCR 和 Point 保持独立语义，不跨 provider 猜测。
- attach 按声明顺序尝试候选；只在 Missing 时继续，歧义不静默选第一个。
- attach 只缓存 provider、访问 selector 与身份摘要。每次操作动态解析，不缓存裸 HWND/UIA element/DOM node。
- 窗口匹配尽量使用 PID/process/class/title；处理关闭、重建和 PID/HWND 重用。
- selector、正则、范围、URL 和 schedule 参数先校验；参数错误不转成 not found。
- DOM 操作显式限定 page/frame/element；UIA action 必须验证 pattern。

## Operation、重试与输入安全

- 使用 `AutoUIOperation<T>` / `AutoUIOperation` 的惰性 awaitable 契约，同一实例只执行一次。
- Retry 仅覆盖未找到目标，不重放已发出点击、输入、打开页面、授权或提交。
- target retry 与完整业务意图的 scoped recovery 严格分层：前者不能获得已派发后的重放能力；后者允许未派发且 checkpoint 仍有效时从 Resolve 重跑，checkpoint 失效或已派发时必须先唯一恢复并验证；`Unknown` 不授权 dispatch。先读 [重试与恢复原理](../../docs/retry-recovery.md)。
- 复用单次 timeout、interval、取消和嵌套 operation 预算。
- 所有真实输入、OCR 和截图由调用方显式 `ShowIfNotShowing()`；provider 不隐式抢前台。
- 真实输入前验证正确交互式桌面、DPI、窗口身份、几何、可见区域和焦点。
- 取消后不得继续输入；预期失败记录结构化诊断，配置错误和取消正常抛出。
- 诊断不得记录输入文本、Cookie、账号、敏感 URL 查询串或无关页面内容。

## 浏览器与调度

- `AutoUIBrowser.Launch` 管理专用实例；`Connect` 仅连接显式 CDP endpoint。
- 释放外部 CDP 连接不关闭用户浏览器、context 或页面。
- `SubscribeNetwork` 默认只交付请求/响应元数据；POST body、请求头和响应正文必须逐项 opt-in。
- 网络正文或敏感头只能通过 allowlist/filter 捕获；filter 必须在读取正文前生效，不允许先读取全部响应再由下游丢弃。
- `AutoUIBrowserNetworkSubscription.DisposeAsync` 必须等待响应读取队列结束；回调异常显式传播，不做 success-shaped fallback。
- `AutoUISchedule.Parse` 支持一次性 `--at`/`--delay`；无参数返回 null。
- `AutoUISchedule.ParseWindow` 支持互斥的 `--ending`/`--duration` 窗口，并提供可注入的 `start`、默认时长和 `TimeProvider`。
- `AutoUISchedule.RunWhileAsync` 提供基础库级的定时循环；下游业务不得复制相对时间计算或截止时间等待逻辑。
- 过去的 `--at` 明确失败，等待接受 `TimeProvider` 和 CancellationToken。
- Sample 入口只有顶层语句，不声明 class/method，不访问互联网或真实业务。

## 测试和文档

- 使用现有 MSTest；新行为增加聚焦测试。
- 优先 Fake provider、ManualClock、本地浏览器、自建 UIA 窗口和合成图片。
- 测试不得访问真实账号或生产平台执行登录、授权、提交、删除或直播操作。
- 公共 API 改动同步更新 README 和 docs/api；破坏性迁移更新 docs/migration。
- 验证顺序：测试、solution build、library pack、必要时 publish。
- 报告本轮实际运行的命令和结果，不把历史结果说成本次验证。
