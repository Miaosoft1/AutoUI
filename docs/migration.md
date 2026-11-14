# 迁移覆盖与验证边界

本次保留的是界面适配事实，不保留旧业务数据或旧源码副本。目录中的 Source 是原实现/探针的来源标记，不表示这些旧文件仍存在。

已逐项核对旧默认配置的 **39 个目标**，均有新目录映射及旧 key 别名。替代工程通过 **27 项自动测试**，Release 构建无警告、无错误；已生成 win-x64 自包含包。

## 对照

| 旧对象组 | 新位置 |
| --- | --- |
| companion.window / obs.window / wechat.picker | AppId.Companion / AppId.Obs / PageId.WeChatPicker |
| 开播设置独立窗 FinderLiveStartLiveWnd | PageId.CompanionStart；标题、可见范围、开始直播等元素已改绑 |
| companion.contactSearch / companion.confirm | WeChatElement.Search / Confirm，属于微信选择窗 |
| companion.start/openDialog/titleBox/startLive/micContinue/visibility* / end/endConfirm/exitConfirm/close | CompanionElement 同类成员；保留旧逻辑 key 别名 |
| weixin.allow / 原生权限文字锚点 | WeChatElement.Allow / ChannelsElement.PermissionMarker、PermissionAllow |
| obs.camOn/camOff/camStart / 媒体源 UIA / 图标时间判断 | ObsElement、OBS.MediaIsSelected、OBS.MediaIsPlaying |
| web.login.* / web.product.* / web.popup.close | ChannelsElement、PageId 的页面 URL；保留旧逻辑 key |
| 商品 ID、行内复选框、弹层、删除确认、统计、橱窗、二维码 | ChannelsElement 与 Channels 参数化 selector 工厂 |
| UIA dump/find、DOM 探查、OCR、焦点探针 | 同一 provider/resolver 上的 Probe、ReadOcr、ShowIfNotShowing |
| 登录/OBS/彩排/商品/开关播/守卫 | examples 中的分类普通 C# 过程 |
| 菜单、watchdog、恢复快照、定时业务引擎 | 不迁移，由纯净宿主与通用 RunUntil 取代基础运行职责 |

稳定程序身份保留为：`finderlive + FinderLiveMainWnd`、`finderlive + FinderLiveStartLiveWnd`、`Weixin + Qt51514QWindowIcon + 微信谁可以看`、`obs64 + OBS 标题前缀`。OBS 媒体源采用 UIA `Name=媒体 / ListItem / SelectionItemPattern`，不是假造按钮 ID。

## 旧候选中不自动启用的内容

- 微信登录授权弹窗没有可靠的旧独立窗体 ID；PageId.WeChatLogin 需要校准覆盖后才允许绑定。
- BrowserPermission 需要限定到用户明确选择的原生浏览器窗口；不允许整屏找到“允许”就点。
- `VisibleRangeSelectWnd` 与“微信谁可以看”的历史记录有冲突，没有当成已验证的等价窗口。
- `companion.end` 相对点 `[0.679, 0.962]`、`companion.close` 点 `[0.986, 0.013]` 仅作为历史校准信息；结束不启用坐标兜底，关闭点需要显式覆盖。
- 旧导航候选 `a[href='javascript:;']` 的第 4 项（index=3、maxX=240、minWidth=20）、提交按钮 minY=300、关闭按钮 maxY=400 不再被当成身份。改用已迁移的精确文字/角色/作用域；这些旧几何过滤仅作迁移记录。
- OBS class=`OBSBasic` 是旧 UIA 探针候选，当前目录采用进程+标题前缀；必要时可覆盖。
- 全选、整行、第一项、双击等候选不再作为自动业务兜底；目录保留控件定义，调用者必须显式选择动作和索引。

区域保留：状态条 `[0.45,0.86,0.50,0.14]`、下半窗 `[0,0.60,1,0.40]`、窗口全区域；微信结果 `[0.02,0.10,0.45,0.82]`、已选区 `[0.47,0.06,0.50,0.78]` 仍需真实界面校准。

OBS 图标锚点保留“滤镜/设置”及水平偏移 `0.0505/0.1215`；图标裁剪比例 `0.0185/0.015`。这是特定界面适配，不是跨主题、跨版本的通用识别保证。

## 验证与未验证

自动测试覆盖重试数量/间隔/总超时、取消、一次执行、动态窗口绑定、UIA Value/Toggle、合成 OCR、DOM/iframe/shadow、选中状态、导航、CDP 所有权、参数、枚举映射及本地商品添加/删除示例。

这些测试使用独立测试窗口、无账号浏览器、本地页面及合成图片；不会对真实微信、直播助手或商品列表执行写操作。

**真实平台业务端到端未验收**：微信主窗/授权、联系人区域、已选摘要、当前版本弹窗文字、OBS 主题和媒体状态图标都可能需要校准。目录 Historical/Unverified 不是生产认证；RequiresOverride 会明确阻止使用。

尚未验证的选择器不会被标注为可用，也不会因原项目历史日志曾成功就宣称本次重写已经通过真实平台验证。
