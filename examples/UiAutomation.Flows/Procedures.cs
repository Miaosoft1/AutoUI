using UiAutomation.Catalog;

namespace UiAutomation.Flows;

public static class Procedures
{
    public static async Task<bool> EnvironmentCheck(AutomationRuntime runtime, CancellationToken cancellation)
    {
        foreach (var id in new[] { AppId.Obs, AppId.WeChat, AppId.Companion })
            if (!await runtime.Bind(id).Exist().WithCancellation(cancellation)) return false;
        return true;
    }

    public static async Task<BrowserControl?> Login(BrowserApp browser, ApplicationCatalog catalog,
        Control? permission, Control? wechatLogin, CancellationToken cancellation)
    {
        var page = await browser.Open(catalog.PageUrl(PageId.ChannelsLogin)).WithCancellation(cancellation);
        if (page is null) return null;
        await page.Click(ChannelsElement.QuickLogin).WithCancellation(cancellation);
        if (permission is not null && await permission.Exist().Retry(0).WithCancellation(cancellation))
        {
            if (!await permission.ShowIfNotShowing().WithCancellation(cancellation)) return null;
            await permission.Click(ChannelsElement.PermissionAllow).WithCancellation(cancellation);
        }
        if (wechatLogin is not null && await wechatLogin.Exist().WithCancellation(cancellation))
        {
            if (!await wechatLogin.ShowIfNotShowing().WithCancellation(cancellation)) return null;
            if (!await wechatLogin.Exist(WeChatElement.LoginMarker).Retry(0).WithCancellation(cancellation)) return null;
            await wechatLogin.Click(WeChatElement.Allow).Retry(1).Interval(5000).WithCancellation(cancellation);
        }
        return await WaitFor(async () => await page.Check(Channels.IsLoggedIn).WithCancellation(cancellation) == true,
            TimeSpan.FromSeconds(60), cancellation) ? page : null;
    }

    public static async Task<bool> PrepareObs(Control obs, CancellationToken cancellation)
    {
        if (!await obs.ShowIfNotShowing().WithCancellation(cancellation)) return false;
        var media = await obs.Find(ObsElement.MediaSource).WithCancellation(cancellation);
        if (media is null) return false;
        await media.Select().WithCancellation(cancellation);
        if (await obs.Check(OBS.MediaIsSelected).WithCancellation(cancellation) != true) return false;
        if (await obs.Exist(ObsElement.CameraOff).Retry(0).WithCancellation(cancellation))
            await obs.Click(ObsElement.StartCamera).WithCancellation(cancellation);
        return await obs.Exist(ObsElement.CameraOn).WithCancellation(cancellation);
    }
    public static async Task<bool> SetMediaPlaying(Control obs, bool playing, CancellationToken cancellation)
    {
        if (!await obs.ShowIfNotShowing().WithCancellation(cancellation)) return false;
        var state = await obs.Check(OBS.MediaIsPlaying).WithCancellation(cancellation);
        if (state is null) return false;
        if (state != playing) await obs.Click(ObsElement.PlayPause).WithCancellation(cancellation);
        return await obs.Check(OBS.MediaIsPlaying).WithCancellation(cancellation) == playing;
    }

    public static async Task<bool> ConfigureRehearsal(AutomationRuntime runtime, string contact, CancellationToken cancellation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contact);
        var companion = runtime.Bind(AppId.Companion);
        if (!await companion.ShowIfNotShowing().WithCancellation(cancellation)) return false;
        await companion.Click(CompanionElement.Start).WithCancellation(cancellation);
        var dialog = runtime.Bind(PageId.CompanionStart);
        if (!await dialog.ShowIfNotShowing().WithCancellation(cancellation)) return false;
        await dialog.Click(CompanionElement.Visibility).WithCancellation(cancellation);
        await dialog.Click(CompanionElement.Rehearsal).WithCancellation(cancellation);
        await dialog.Click(CompanionElement.FromChat).WithCancellation(cancellation);
        var picker = runtime.Bind(PageId.WeChatPicker);
        if (!await picker.ShowIfNotShowing().WithCancellation(cancellation)) return false;
        var search = await picker.Find(WeChatElement.Search).WithCancellation(cancellation);
        if (search is null) return false;
        await search.Input(contact).WithCancellation(cancellation);
        var catalog = (ApplicationCatalog)runtime.Catalog!;
        var match = await picker.Find(WeChat.ContactResult(catalog, contact)).WithCancellation(cancellation);
        if (match is null) return false;
        await match.Click().WithCancellation(cancellation);
        if (!await picker.Exist(WeChat.ContactSelected(catalog, contact)).WithCancellation(cancellation)) return false;
        await picker.Click(WeChatElement.Confirm).WithCancellation(cancellation);
        if (!await dialog.ShowIfNotShowing().WithCancellation(cancellation)) return false;
        return await dialog.Exist(CompanionElement.RehearsalSelected).WithCancellation(cancellation);
    }

    public static async Task<bool> AddProduct(BrowserControl page, string productId, CancellationToken cancellation)
    {
        var product = Channels.Product(productId);
        await page.Click(ChannelsElement.AddButton).WithCancellation(cancellation);
        var dialog = await page.Find(ChannelsElement.Dialog).WithCancellation(cancellation);
        if (dialog is null) return false;
        var item = await dialog.Find(product).WithCancellation(cancellation);
        if (item is null) return false;
        var row = await item.Find(Channels.CandidateRow).WithCancellation(cancellation);
        if (row is null) return false;
        var checkbox = await row.Find(Channels.Checkbox).WithCancellation(cancellation);
        if (checkbox is null) return false;
        await checkbox.Check().WithCancellation(cancellation);
        if (await row.Check(Channels.IsCommoditySelected).WithCancellation(cancellation) != true) return false;
        await dialog.Click(ChannelsElement.Submit).WithCancellation(cancellation);
        if (await dialog.IsAbsent().WithCancellation(cancellation) != true) return false;
        return await page.Exist(product).WithCancellation(cancellation);
    }
    public static async Task<bool> RemoveProduct(BrowserControl page, string productId, CancellationToken cancellation)
    {
        var row = await ProductRow(page, productId, cancellation);
        if (row is null) return false;
        await row.Hover().WithCancellation(cancellation);
        await row.Click(ChannelsElement.Remove).WithCancellation(cancellation);
        if (!await page.Exist(ChannelsElement.RemovePrompt).WithCancellation(cancellation)) return false;
        var dialog = await page.Find(ChannelsElement.Dialog).WithCancellation(cancellation);
        if (dialog is null) return false;
        await dialog.Click(ChannelsElement.RemoveConfirm).WithCancellation(cancellation);
        return await page.Child(Channels.Product(productId)).IsAbsent().WithCancellation(cancellation) == true;
    }
    public static async Task<bool> ExplainProduct(BrowserControl page, string productId, CancellationToken cancellation)
    {
        var row = await ProductRow(page, productId, cancellation);
        if (row is null) return false;
        await row.Click(ChannelsElement.Explain).WithCancellation(cancellation);
        return await row.Exist(Channels.Explaining).WithCancellation(cancellation);
    }
    private static async Task<Control?> ProductRow(BrowserControl page, string productId, CancellationToken cancellation)
    {
        var item = await page.Find(Channels.Product(productId)).WithCancellation(cancellation);
        return item is null ? null : await item.Find(Channels.ProductRow).WithCancellation(cancellation);
    }

    public static async Task<bool> StartBroadcast(AutomationRuntime runtime, string title, CancellationToken cancellation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        var companion = runtime.Bind(AppId.Companion);
        if (!await companion.ShowIfNotShowing().WithCancellation(cancellation)) return false;
        if (await companion.Check(CompanionStatus.IsLive).WithCancellation(cancellation) != false) return false;
        await companion.Click(CompanionElement.Start).WithCancellation(cancellation);
        var dialog = runtime.Bind(PageId.CompanionStart);
        if (!await dialog.ShowIfNotShowing().WithCancellation(cancellation)) return false;
        var input = await dialog.Find(CompanionElement.TitleBox).WithCancellation(cancellation);
        if (input is null) return false;
        await input.Input(title).WithCancellation(cancellation);
        if (!await SetMediaPlaying(runtime.Bind(AppId.Obs), true, cancellation)) return false;
        if (!await dialog.ShowIfNotShowing().WithCancellation(cancellation)) return false;
        await dialog.Click(CompanionElement.StartLive).WithCancellation(cancellation);
        if (!await companion.ShowIfNotShowing().WithCancellation(cancellation)) return false;
        return await WaitFor(async () => await companion.Check(CompanionStatus.IsLive).WithCancellation(cancellation) == true,
            TimeSpan.FromSeconds(30), cancellation);
    }
    public static async Task<bool> EndBroadcast(AutomationRuntime runtime, CancellationToken cancellation)
    {
        var companion = runtime.Bind(AppId.Companion);
        if (!await companion.ShowIfNotShowing().WithCancellation(cancellation)) return false;
        if (await companion.Check(CompanionStatus.IsLive).WithCancellation(cancellation) != true) return false;
        await companion.Click(CompanionElement.End).WithCancellation(cancellation);
        if (await companion.Exist(CompanionElement.EndConfirm).Retry(0).WithCancellation(cancellation))
            await companion.Click(CompanionElement.EndConfirm).WithCancellation(cancellation);
        var ended = await WaitFor(async () => await companion.Check(CompanionStatus.IsLive).WithCancellation(cancellation) == false,
            TimeSpan.FromSeconds(30), cancellation);
        if (!ended) return false;
        return await SetMediaPlaying(runtime.Bind(AppId.Obs), false, cancellation);
    }
    public static Task Guard(AutomationRuntime runtime, DateTimeOffset ending,
        Func<CancellationToken, Task> onWarning, CancellationToken cancellation) =>
        runtime.RunUntil(async token =>
        {
            var companion = runtime.Bind(AppId.Companion);
            if (await companion.Exist().Retry(0).WithCancellation(token) && await companion.ShowIfNotShowing().WithCancellation(token) &&
                await companion.Check(CompanionStatus.HasWarning).WithCancellation(token) == true)
                await onWarning(token);
        }, ending, TimeSpan.FromSeconds(30), cancellation);

    private static async Task<bool> WaitFor(Func<Task<bool>> check, TimeSpan timeout, CancellationToken cancellation)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed < timeout)
        {
            cancellation.ThrowIfCancellationRequested();
            if (await check()) return true;
            await Task.Delay(500, cancellation);
        }
        return false;
    }
}
