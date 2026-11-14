using System.Drawing;
using System.Drawing.Imaging;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace UiAutomation.Providers;

public sealed record OcrHit(string Text, Rectangle Bounds);
internal sealed record VisualTarget(WindowIdentity Window, Rectangle WindowBounds, Rectangle Bounds, string Text);

internal sealed class VisualProvider : IUiProvider
{
    private static readonly SemaphoreSlim OcrGate = new(1, 1);
    public static async Task<IReadOnlyList<OcrHit>> Recognize(Bitmap bitmap, OperationContext context, bool invert = false)
    {
        await OcrGate.WaitAsync(context.Cancellation);
        try
        {
            context.ThrowIfCancellationRequested();
            var engine = OcrEngine.TryCreateFromLanguage(new Language("zh-Hans"))
                ?? OcrEngine.TryCreateFromUserProfileLanguages()
                ?? throw new UiFailure(FailureKind.Unsupported, "Install a Windows OCR language pack.");
            var scale = Math.Min(1d, OcrEngine.MaxImageDimension / (double)Math.Max(bitmap.Width, bitmap.Height));
            using var copy = new Bitmap(bitmap, new Size(Math.Max(1, (int)(bitmap.Width * scale)), Math.Max(1, (int)(bitmap.Height * scale))));
            if (invert)
                for (var y = 0; y < copy.Height; y++)
                    for (var x = 0; x < copy.Width; x++)
                    {
                        var c = copy.GetPixel(x, y);
                        copy.SetPixel(x, y, Color.FromArgb(255 - c.R, 255 - c.G, 255 - c.B));
                    }
            using var stream = new MemoryStream();
            copy.Save(stream, ImageFormat.Png);
            stream.Position = 0;
            using var random = stream.AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(random);
            using var software = await decoder.GetSoftwareBitmapAsync();
            var recognized = await engine.RecognizeAsync(software);
            context.ThrowIfCancellationRequested();
            return recognized.Lines.Where(l => l.Words.Count > 0).Select(line =>
            {
                var left = line.Words.Min(w => w.BoundingRect.Left);
                var top = line.Words.Min(w => w.BoundingRect.Top);
                var right = line.Words.Max(w => w.BoundingRect.Right);
                var bottom = line.Words.Max(w => w.BoundingRect.Bottom);
                return new OcrHit(line.Text, Rectangle.FromLTRB((int)(left / scale), (int)(top / scale),
                    (int)Math.Ceiling(right / scale), (int)Math.Ceiling(bottom / scale)));
            }).ToArray();
        }
        finally { OcrGate.Release(); }
    }

    internal static WindowIdentity Window(UiNode node) => node.Handle switch
    {
        DesktopTarget desktop => desktop.Window,
        VisualTarget visual => visual.Window,
        _ => throw new UiFailure(FailureKind.Unsupported, "Visual access requires a desktop window scope.")
    };
    internal static Task<Bitmap> Capture(UiNode node, OperationContext context)
    {
        var window = Window(node);
        context.ThrowIfCancellationRequested();
        NativeWindow.RequireForeground(window);
        var bounds = NativeWindow.Bounds(window.Handle);
        var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        try
        {
            NativeWindow.RequireVisibleRegion(window, bounds);
            using var graphics = Graphics.FromImage(bitmap);
            graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
            context.ThrowIfCancellationRequested();
            NativeWindow.RequireVisibleRegion(window, bounds);
            if (NativeWindow.Bounds(window.Handle) != bounds) throw new UiFailure(FailureKind.Unavailable, "Window moved during capture.");
            return Task.FromResult(bitmap);
        }
        catch { bitmap.Dispose(); throw; }
    }
    public async Task<IReadOnlyList<UiNode>> Find(Selector selector, UiNode? parent, OperationContext context)
    {
        if (parent is null) throw new ArgumentException("Visual selectors require a window scope.");
        var window = Window(parent);
        var bounds = NativeWindow.Bounds(window.Handle);
        var region = selector.Region;
        if (selector.Provider == ProviderKind.Point)
        {
            if (selector.Method == "anchor")
            {
                using var snapshot = await Capture(parent, context);
                var anchors = await Recognize(snapshot, context);
                return anchors.Where(h => h.Text.Contains(selector.Value, StringComparison.Ordinal)).Select(h =>
                {
                    var position = new Rectangle(bounds.X + h.Bounds.Right + (int)(bounds.Width * region.X),
                        bounds.Y + h.Bounds.Top + h.Bounds.Height / 2, 1, 1);
                    return new UiNode(ProviderKind.Point, new VisualTarget(window, bounds, position, h.Text), h.Text,
                        Bounds: position, Capabilities: ["Click"]);
                }).ToArray();
            }
            var point = new Rectangle(bounds.X + (int)(bounds.Width * region.X), bounds.Y + (int)(bounds.Height * region.Y), 1, 1);
            return [new(ProviderKind.Point, new VisualTarget(window, bounds, point, ""), Bounds: point, Capabilities: ["Click"])];
        }
        using var screenshot = await Capture(parent, context);
        var crop = new Rectangle((int)(region.X * bounds.Width), (int)(region.Y * bounds.Height),
            (int)(region.Width * bounds.Width), (int)(region.Height * bounds.Height));
        if (crop.Width <= 0 || crop.Height <= 0) throw new ArgumentException("OCR region must have positive dimensions.");
        using var bitmap = screenshot.Clone(crop, PixelFormat.Format32bppArgb);
        var hits = await Recognize(bitmap, context, selector.Invert);
        return hits.Where(h => selector.Matches(h.Text.Trim(), selector.Value)).Select(h =>
        {
            var rect = h.Bounds;
            rect.Offset(bounds.X + crop.X, bounds.Y + crop.Y);
            return new UiNode(ProviderKind.Ocr, new VisualTarget(window, bounds, rect, h.Text),
                h.Text, Bounds: rect, Capabilities: ["Click", "Input", "Text"]);
        }).ToArray();
    }
    public async Task Act(UiNode node, UiAction action, string? value, OperationContext context)
    {
        var target = (VisualTarget)node.Handle;
        await context.Runtime.InputGate.WaitAsync(context.Cancellation);
        try
        {
            context.ThrowIfCancellationRequested();
            if (action == UiAction.Show) { NativeWindow.Show(target.Window); return; }
            var point = new Point(target.Bounds.X + target.Bounds.Width / 2, target.Bounds.Y + target.Bounds.Height / 2);
            if (action is UiAction.Click or UiAction.Hover)
                NativeWindow.Move(target.Window, target.WindowBounds, point, action == UiAction.Click, context);
            else if (action is UiAction.Input or UiAction.TypeText)
            {
                NativeWindow.Move(target.Window, target.WindowBounds, point, true, context);
                NativeWindow.Type(target.Window, value!, action == UiAction.Input, context);
            }
            else if (action == UiAction.PressKey) NativeWindow.Key(target.Window, value!, context);
            else throw new UiFailure(FailureKind.Unsupported, "OCR cannot prove checked/selected state. Configure a status delegate.");
        }
        finally { context.Runtime.InputGate.Release(); }
    }
    public Task<object?> Read(UiNode node, UiProperty property, OperationContext context)
    {
        context.ThrowIfCancellationRequested();
        var target = (VisualTarget)node.Handle;
        target.Window.Verify();
        return property == UiProperty.Text ? Task.FromResult<object?>(target.Text)
            : throw new UiFailure(FailureKind.Unsupported, $"Visual target does not expose {property}.");
    }
    public Task<IReadOnlyList<ProbeNode>> Tree(UiNode node, int depth, int limit, OperationContext context) =>
        Task.FromResult<IReadOnlyList<ProbeNode>>([new(node.Provider.ToString(), node.Name, "", "Text", node.Bounds, node.Capabilities ?? [])]);
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
