using System.Drawing;

namespace UiAutomation.Catalog;

public enum AppId { Obs, WeChat, Companion, Edge, Chrome }
public enum PageId { CompanionStart, WeChatPicker, WeChatLogin, BrowserPermission, ChannelsLogin, ChannelsPlatform, ChannelsProducts }
public enum ObsElement { MediaSource, CameraOn, CameraOff, StartCamera, Filter, Settings, PlayPause }
public enum WeChatElement { Search, Confirm, Allow, LoginMarker, SelectedRegion, ResultsRegion }
public enum CompanionElement
{
    Start, OpenDialog, TitleBox, StartLive, MicContinue, Visibility, Rehearsal, Public, PublicSelected,
    FromChat, RehearsalSelected, PopupDismiss, End, EndConfirm, ExitConfirm, Close
}
public enum ChannelsElement
{
    QuickLogin, SwitchAccount, Account, ExistingRow, Empty, Navigation, AddButton, RowCheckbox,
    SelectAll, Row, Submit, Explain, PopupClose, Dialog, IdText, Remove, RemovePrompt, RemoveConfirm,
    Total, ShowcaseEntry, ShowcaseHeading, ShowcaseRows, QrCode, PermissionMarker, PermissionAllow
}

public sealed class ApplicationCatalog : IElementCatalog
{
    private readonly Dictionary<string, ElementDefinition> _definitions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _aliases = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyCollection<ElementDefinition> Definitions => _definitions.Values;
    public ApplicationCatalog()
    {
        Add(AppId.Obs, Selector.Window("obs64", title: "OBS", match: MatchMode.StartsWith), source: "AutomationConfig:197; SelectObsSource:11", alias: "obs.window");
        Add(AppId.WeChat, Selector.Window("Weixin", title: "微信"), source: "User application binding; exact main title requires calibration", evidence: "Unverified");
        Add(AppId.Companion, Selector.Window("finderlive", "FinderLiveMainWnd"), source: "AutomationConfig:190", alias: "companion.window");
        Add(AppId.Edge, Selector.Window("msedge", "Chrome_WidgetWin_1"), source: "FocusProbe:41", evidence: "Candidate");
        Add(AppId.Chrome, Selector.Window("chrome", "Chrome_WidgetWin_1"), source: "FocusProbe:41", evidence: "Candidate");
        Add(PageId.CompanionStart, Selector.Window("finderlive", "FinderLiveStartLiveWnd"), source: "DialogProbe:21; ui-test-log independent dialog");
        Add(PageId.WeChatPicker, Selector.Window("Weixin", "Qt51514QWindowIcon", "微信谁可以看"), source: "AutomationConfig:203", alias: "wechat.picker");
        // No stable login-window identity was established by the old probes. A caller must supply it.
        Add(PageId.WeChatLogin, Selector.Window("Weixin", title: "__configure_login_window_identity__"), evidence: "RequiresOverride", source: "Old weixin.allow was unsafe unscoped OCR");
        Add(PageId.BrowserPermission, Selector.Window("msedge", "Chrome_WidgetWin_1"), evidence: "RequiresOverride", source: "Bind to the explicitly selected browser's native permission window");
        Add(PageId.ChannelsLogin, Url("https://channels.weixin.qq.com/"), source: "Config:268");
        Add(PageId.ChannelsPlatform, Url("https://channels.weixin.qq.com/platform"), source: "Config:269", alias: "web.login.platform");
        Add(PageId.ChannelsProducts, Url("https://channels.weixin.qq.com/platform/live/commodity/onsale/index"), source: "AutomationConfig:456", alias: "web.product.onsale");

        Add(ObsElement.MediaSource, Selector.ByName("媒体", "ListItem"), AppId.Obs, source: "SelectObsSource:20; UIA SelectionItemPattern");
        Ocr(ObsElement.CameraOn, AppId.Obs, ["停止虚拟摄像机"], alias: "obs.camOn", invert: true);
        Ocr(ObsElement.CameraOff, AppId.Obs, ["启动虚拟摄像机"], alias: "obs.camOff", invert: true);
        Ocr(ObsElement.StartCamera, AppId.Obs, ["启动虚拟摄像机"], alias: "obs.camStart", invert: true);
        Ocr(ObsElement.Filter, AppId.Obs, ["滤镜"]);
        Ocr(ObsElement.Settings, AppId.Obs, ["设置"]);
        Add(ObsElement.PlayPause, Selector.AnyOf(Selector.AnchorPoint("滤镜", .0505f), Selector.AnchorPoint("设置", .1215f)),
            AppId.Obs, source: "ObsController:183/184; window-relative anchored media control");

        Ocr(WeChatElement.Search, PageId.WeChatPicker, ["搜索"], alias: "companion.contactSearch");
        Ocr(WeChatElement.Confirm, PageId.WeChatPicker, ["确定"], alias: "companion.confirm", invert: true);
        Ocr(WeChatElement.Allow, PageId.WeChatLogin, ["允许"], alias: "weixin.allow", invert: true);
        Ocr(WeChatElement.LoginMarker, PageId.WeChatLogin, ["申请使用"], match: MatchMode.Contains);
        Add(WeChatElement.ResultsRegion, Selector.Ocr(".+", MatchMode.Regex, new(0.02f, 0.10f, 0.45f, 0.82f)),
            PageId.WeChatPicker, "Unverified", "AutomationConfig:583; left results calibration pending");
        Add(WeChatElement.SelectedRegion, Selector.Ocr(".+", MatchMode.Regex, new(0.47f, 0.06f, 0.50f, 0.78f)),
            PageId.WeChatPicker, "Unverified", "AutomationConfig:590; selected summary location uncertain");

        Ocr(CompanionElement.Start, AppId.Companion, ["开始", "重新开播"], new(0, .60f, 1, .40f), true, alias: "companion.start");
        Ocr(CompanionElement.OpenDialog, PageId.CompanionStart, ["主题可吸引更多观众", "开播设置"], alias: "companion.openDialog");
        Ocr(CompanionElement.TitleBox, PageId.CompanionStart, ["主题可吸引更多观众"], alias: "companion.titleBox");
        Ocr(CompanionElement.StartLive, PageId.CompanionStart, ["开始直播"], invert: true, alias: "companion.startLive");
        Ocr(CompanionElement.MicContinue, PageId.CompanionStart, ["继续开播"], invert: true, alias: "companion.micContinue");
        Ocr(CompanionElement.Visibility, PageId.CompanionStart, ["谁可以看"], match: MatchMode.Contains, alias: "companion.visibility");
        Ocr(CompanionElement.Rehearsal, PageId.CompanionStart, ["彩排", "不会被公开推荐"], invert: true, match: MatchMode.Contains, alias: "companion.visibilityRehearsal");
        Ocr(CompanionElement.Public, PageId.CompanionStart, ["公开"], alias: "companion.visibilityPublic");
        Ocr(CompanionElement.PublicSelected, PageId.CompanionStart, ["谁可以看:公开", "谁可以看：公开"], alias: "companion.visibilityRowPublic");
        Ocr(CompanionElement.FromChat, PageId.CompanionStart, ["从聊天中选择"], alias: "companion.visibilityFromChat");
        Ocr(CompanionElement.RehearsalSelected, PageId.CompanionStart, ["谁可以看:彩排", "谁可以看：彩排", "谁可以看:部分可见", "谁可以看：部分可见"], alias: "companion.visibilityRowRehearsal");
        Ocr(CompanionElement.PopupDismiss, AppId.Companion, ["我知道了", "知道了", "稍后再说", "下次再说"], invert: true, alias: "companion.popupDismiss");
        Ocr(CompanionElement.End, AppId.Companion, ["结束"], new(.45f, .86f, .50f, .14f), true, alias: "companion.end");
        Ocr(CompanionElement.EndConfirm, AppId.Companion, ["结束直播"], alias: "companion.endConfirm");
        Ocr(CompanionElement.ExitConfirm, AppId.Companion, ["确认退出", "确定", "退出"], alias: "companion.exitConfirm");
        Add(CompanionElement.Close, Selector.Point(.986f, .013f), AppId.Companion, "RequiresOverride", "Legacy relative point; unsafe until calibrated", "companion.close");

        Web(ChannelsElement.QuickLogin, Selector.AnyOf(Selector.Css("button.js_quick_login_btn"), Selector.Text("微信快捷登录", MatchMode.Contains)), "web.login.quick");
        Web(ChannelsElement.SwitchAccount, Texts("使用其他头像、昵称或账号", "切换账号", "使用其他账号"), "web.login.switchAccount");
        Web(ChannelsElement.Account, Selector.AnyOf(Selector.Css(".finder-nickname"),
            Selector.Css("header, [role='banner'], [aria-label='账号信息'], [aria-label='当前账号'], [class*='finder-nickname'], [class*='finder-uniq-id']")));
        Web(ChannelsElement.ExistingRow, Css("tbody tr", ".ant-table-tbody tr", "[class*='product-list'] [class*='item']",
            "[class*='productList'] [class*='item']", "[class*='goods-list'] [class*='item']", "[class*='goodsList'] [class*='item']"), "web.product.existingRow");
        Web(ChannelsElement.Empty, Texts("暂无商品", "暂无在售商品", "还没有商品", "暂无数据", "暂无直播商品"), "web.product.empty");
        Web(ChannelsElement.Navigation, Selector.Text("直播商品管理"), "web.product.nav");
        Web(ChannelsElement.AddButton, Selector.Text("添加商品"), "web.product.addButton");
        Web(ChannelsElement.RowCheckbox, Css("tbody tr input[type=checkbox]", "tbody tr .ant-checkbox-input", "tbody tr [role=checkbox]"), "web.product.rowCheckbox");
        Web(ChannelsElement.SelectAll, Css("thead input[type=checkbox]", "thead .ant-checkbox-input"), "web.product.selectAll");
        Web(ChannelsElement.Row, Selector.Css("tbody tr"), "web.product.row");
        Web(ChannelsElement.Submit, Selector.Text(@"^\s*添加\s*[\(（]?\s*\d*\s*[\)）]?\s*$", MatchMode.Regex), "web.product.submit");
        Web(ChannelsElement.Explain, Selector.AnyOf(Selector.Text("讲解"), Css("button:has-text('讲解')", "[role=button]:has-text('讲解')")), "web.product.explain");
        Web(ChannelsElement.PopupClose, Css(".ant-modal-close", ".ant-drawer-close", "[class*='modal'] [class*='close']",
            "[class*='dialog'] [class*='close']", "[class*='Close']"), "web.popup.close");
        Web(ChannelsElement.Dialog, Selector.Css("[role=dialog]:visible, .weui-desktop-dialog:visible, [class*=drawer]:visible, [class*=modal]:visible"));
        Web(ChannelsElement.IdText, Selector.Text(@"ID[:：]?\s*(\d{6,})", MatchMode.Regex));
        Web(ChannelsElement.Remove, Selector.Text("^(移除|删除)$", MatchMode.Regex));
        Web(ChannelsElement.RemovePrompt, Selector.Text("删除商品|移除商品", MatchMode.Regex));
        Web(ChannelsElement.RemoveConfirm, Selector.Role("button", "删除"));
        Web(ChannelsElement.Total, Selector.Css(".ant-pagination-total-text, [aria-label='商品总数']"));
        Web(ChannelsElement.ShowcaseEntry, Selector.AnyOf(Selector.Role("link", "商品橱窗"), Selector.Role("menuitem", "橱窗管理"), Selector.Role("button", "我的橱窗")));
        Web(ChannelsElement.ShowcaseHeading, Selector.Text("^(商品橱窗|橱窗管理|我的橱窗)$", MatchMode.Regex));
        Web(ChannelsElement.ShowcaseRows, Selector.Css("tbody tr, [role='rowgroup'] [role='row']"));
        Web(ChannelsElement.QrCode, Selector.Css("img[src*='qrcode'], img[src*='qr'], [class*='qrcode'] img, canvas[class*='qr']"));
        Ocr(ChannelsElement.PermissionMarker, PageId.BrowserPermission, ["访问此设备上的其他应用和服务"], match: MatchMode.Contains);
        Ocr(ChannelsElement.PermissionAllow, PageId.BrowserPermission, ["允许"]);

        Alias("obs", AppId.Obs); Alias("wechat", AppId.WeChat); Alias("微信", AppId.WeChat);
        Alias("视频号直播助手", AppId.Companion); Alias("视频号直播伴侣", AppId.Companion);
        Alias("edge", AppId.Edge); Alias("chrome", AppId.Chrome);
        Alias("wechatPopupLogin", PageId.WeChatLogin); Alias("wechatPopupRehearsal", PageId.WeChatPicker);
    }

    private static Selector Url(string url) => new() { Provider = ProviderKind.Browser, Method = "url", Value = url, Match = MatchMode.StartsWith };
    private static Selector Css(params string[] values) => Selector.AnyOf(values.Select(Selector.Css).ToArray());
    private static Selector Texts(params string[] values) => Selector.AnyOf(values.Select(s => Selector.Text(s)).ToArray());
    public static string Key(Enum id) => $"{id.GetType().Name}.{id}";
    private void Alias(string alias, Enum id) => _aliases.Add(alias, Key(id));
    private void Add(Enum id, Selector selector, Enum? page = null, string evidence = "Historical",
        string source = "AutomationConfig default target; revalidation required", string? alias = null)
    {
        var key = Key(id);
        _definitions.Add(key, new(key, selector, page is null ? null : Key(page), evidence, source));
        if (alias is not null) _aliases.Add(alias, key);
    }
    private void Ocr(Enum id, Enum page, string[] texts, RectangleF? region = null, bool invert = false,
        MatchMode match = MatchMode.Exact, string? alias = null) =>
        Add(id, Selector.AnyOf(texts.Select(t => Selector.Ocr(t, match, region, invert)).ToArray()), page, alias: alias);
    private void Web(Enum id, Selector selector, string? alias = null) => Add(id, selector,
        source: "AutomationConfig web targets; ChannelsFlow and DOM probes", alias: alias);

    public ElementDefinition Get(string id)
    {
        var key = _aliases.GetValueOrDefault(id, id);
        if (!_definitions.TryGetValue(key, out var definition)) throw new ArgumentException($"Unknown catalog id: {id}");
        if (definition.Evidence == "RequiresOverride")
            throw new ArgumentException($"Catalog target {id} needs a calibrated selector override before use.");
        return definition;
    }
    public bool Contains(string id) => _definitions.ContainsKey(_aliases.GetValueOrDefault(id, id));
    public ElementDefinition Get(Enum id) => Get(Key(id));
    public void Override(Enum id, Selector selector) => Override(Key(id), selector);
    public void Override(string id, Selector selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        selector.Validate();
        var key = _aliases.GetValueOrDefault(id, id);
        if (!_definitions.TryGetValue(key, out var definition)) throw new ArgumentException($"Unknown catalog id: {id}");
        _definitions[key] = definition with { Selector = selector, Evidence = "UserConfigured" };
    }
    public string PageUrl(PageId page) => Get(page).Selector is { Provider: ProviderKind.Browser, Method: "url" } selector
        ? selector.Value : throw new ArgumentException("Page is not a URL definition.");
}
