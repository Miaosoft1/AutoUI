using System.Drawing;
using System.Text.RegularExpressions;
using UiAutomation.Providers;

namespace UiAutomation.Catalog;

public enum PlaybackIcon { Unknown, Play, Pause }
public sealed record MediaSnapshot(PlaybackIcon Icon, double? CurrentSeconds, double? TotalSeconds);

public static class OBS
{
    public static Func<Control, Task<bool?>> MediaIsSelected { get; } =
        async control => await control.Child(ObsElement.MediaSource).IsSelected();
    public static Func<Control, Task<bool?>> MediaIsPlaying { get; } = async control =>
    {
        var first = await Inspect(control);
        if (first.Icon == PlaybackIcon.Pause) return true;
        if (first.Icon == PlaybackIcon.Play) return false;
        var context = control.Runtime.CurrentContext();
        await Task.Delay(1200, context.Cancellation);
        var second = await Inspect(control);
        // A static clock alone cannot distinguish paused, stalled, and ended media.
        return first.CurrentSeconds is { } a && second.CurrentSeconds is { } b && b > a + .2 ? true : null;
    };
    public static async Task<MediaSnapshot> Inspect(Control control)
    {
        using var bitmap = await control.Screenshot();
        if (bitmap is null) throw new UiFailure(FailureKind.Unavailable, "Cannot inspect OBS media.");
        var hits = await control.Recognize(bitmap);
        if (hits is null) throw new UiFailure(FailureKind.Unavailable, "Cannot recognize OBS media.");
        var pair = hits.Select(h => ParseTimes(h.Text)).FirstOrDefault(t => t is not null);
        var anchor = hits.FirstOrDefault(h => h.Text.Contains("滤镜", StringComparison.Ordinal));
        var ratio = .0505;
        if (anchor is null) { anchor = hits.FirstOrDefault(h => h.Text.Contains("设置", StringComparison.Ordinal)); ratio = .1215; }
        var icon = PlaybackIcon.Unknown;
        if (anchor is not null)
        {
            var x = anchor.Bounds.Right + (int)(bitmap.Width * ratio);
            var y = anchor.Bounds.Top + anchor.Bounds.Height / 2;
            var halfWidth = Math.Max(12, (int)(bitmap.Width * .0185));
            var halfHeight = Math.Max(12, (int)(bitmap.Height * .015));
            icon = Classify(bitmap, new(x - halfWidth, y - halfHeight, halfWidth * 2, halfHeight * 2));
        }
        return new(icon, pair?.Current, pair?.Total);
    }
    public static (double Current, double Total)? ParseTimes(string text)
    {
        var match = Regex.Match(text, @"(?<cur>\d{1,2}:\d{2}(?::\d{2})?)\s*[/／]\s*[^\d]{0,3}(?<total>\d{1,2}:\d{2}(?::\d{2})?)",
            RegexOptions.None, TimeSpan.FromSeconds(1));
        if (!match.Success) return null;
        var a = Seconds(match.Groups["cur"].Value); var b = Seconds(match.Groups["total"].Value);
        return a is { } current && b is { } total ? (current, total) : null;
    }
    private static double? Seconds(string text)
    {
        var parts = text.Split(':').Select(int.Parse).ToArray();
        if (parts.Skip(1).Any(p => p >= 60)) return null;
        return parts.Aggregate(0d, (total, value) => total * 60 + value);
    }
    public static PlaybackIcon Classify(Bitmap bitmap, Rectangle region)
    {
        var rect = Rectangle.Intersect(region, new(0, 0, bitmap.Width, bitmap.Height));
        if (rect.Width < 4 || rect.Height < 4) return PlaybackIcon.Unknown;
        var white = new bool[rect.Width * rect.Height];
        for (var y = 0; y < rect.Height; y++)
            for (var x = 0; x < rect.Width; x++)
            {
                var c = bitmap.GetPixel(x + rect.X, y + rect.Y);
                white[y * rect.Width + x] = Math.Min(c.R, Math.Min(c.G, c.B)) >= 190 &&
                    Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B)) <= 40;
            }
        return ClassifyMask(white, rect.Width, rect.Height);
    }
    public static PlaybackIcon ClassifyMask(IReadOnlyList<bool> white, int width, int height)
    {
        if (width <= 0 || height <= 0 || white.Count != width * height) throw new ArgumentException("Invalid icon mask.");
        var rows = new List<(int Runs, int Width)>();
        for (var y = 0; y < height; y++)
        {
            int runs = 0, count = 0; bool last = false;
            for (var x = 0; x < width; x++)
            {
                var on = white[y * width + x];
                if (on) { count++; if (!last) runs++; }
                last = on;
            }
            if (count > 0) rows.Add((runs, count));
        }
        if (rows.Count < 4) return PlaybackIcon.Unknown;
        if (rows.All(r => r.Runs == 2) && rows.Select(r => r.Width).Distinct().Count() <= 2) return PlaybackIcon.Pause;
        if (rows.All(r => r.Runs == 1) && rows.Max(r => r.Width) - rows.Min(r => r.Width) >= 3) return PlaybackIcon.Play;
        return PlaybackIcon.Unknown;
    }
}

public static class Channels
{
    public static Selector Product(string id)
    {
        if (!Regex.IsMatch(id, @"^\d{6,}$")) throw new ArgumentException("An explicit numeric product ID is required.");
        return Selector.Text($@"ID[:：]?\s*{id}(?!\d)", MatchMode.Regex).Visible();
    }
    public static Selector ProductRow { get; } = Selector.XPath("ancestor::tr[1]");
    public static Selector CandidateRow { get; } = Selector.XPath("ancestor::*[.//input[@type='checkbox']][1]");
    public static Selector Checkbox { get; } = Selector.Css("input[type='checkbox'], [role='checkbox']");
    public static Selector Explaining { get; } = Selector.Text("讲解中").Visible();
    public static Func<Control, Task<bool?>> IsCommoditySelected { get; } = async row =>
        await row.Child(Checkbox).IsChecked();
    public static Func<Control, Task<bool?>> IsLoggedIn { get; } = async page =>
    {
        var url = await page.GetUrl();
        return url is null ? null : Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            uri.Host == "channels.weixin.qq.com" && uri.AbsolutePath.StartsWith("/platform", StringComparison.Ordinal);
    };
}

public static class WeChat
{
    public static Selector ContactResult(ApplicationCatalog catalog, string name) =>
        Selector.Ocr(name, region: catalog.Get(WeChatElement.ResultsRegion).Selector.Region);
    public static Selector ContactSelected(ApplicationCatalog catalog, string name) =>
        Selector.Ocr(name, region: catalog.Get(WeChatElement.SelectedRegion).Selector.Region);
}

public static class CompanionStatus
{
    public static IReadOnlyList<string> WarningTexts { get; } =
        ["直播真实性验证", "真实性验证", "请勿下播", "露脸并讲出", "验证失败", "直播异常", "直播已中断", "安全验证", "登录已过期", "我知道了", "温馨提示", "系统提示"];
    public static IReadOnlyList<string> WindowMarkers { get; } =
        ["直播伴侣", "直播工具", "未开播", "看过", "场景", "开播设置", "发起中", "结束", "重新开播", "添加评论", "在线", "热度", "网络良好"];
    public static Func<Control, Task<bool?>> IsLive { get; } = async control =>
    {
        var hits = await control.ReadOcr();
        if (hits is null) return null;
        var texts = hits.Select(h => h.Text).ToArray();
        if (texts.Any(t => t.Contains("发起中"))) return null;
        if (texts.Any(t => t == "未开播" || t == "重新开播" || t == "开始")) return false;
        return texts.Any(t => t == "结束" || t == "添加评论") ? true : null;
    };
    public static Func<Control, Task<bool?>> HasWarning { get; } = async control =>
    {
        var hits = await control.ReadOcr();
        return hits is null ? null : hits.Any(h => WarningTexts.Any(t => h.Text.Contains(t, StringComparison.Ordinal)));
    };
}
