using System.Drawing;
using System.Drawing.Imaging;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Miaosoft.AutoUI.Providers;

public sealed record AutoUIOcrHit(string Text, Rectangle Bounds);
internal sealed record AutoUIVisualTarget(AutoUIWindowIdentity Window, Rectangle WindowBounds, Rectangle Bounds, string Text);

internal sealed class AutoUIVisualProvider : IAutoUIProvider
{
    private static readonly SemaphoreSlim OcrGate = new(1, 1);
    public static async Task<IReadOnlyList<AutoUIOcrHit>> Recognize(Bitmap bitmap, AutoUIOperationContext context, bool invert = false)
    {
        await OcrGate.WaitAsync(context.Cancellation);
        try
        {
            context.ThrowIfCancellationRequested();
            var engine = OcrEngine.TryCreateFromLanguage(new Language("zh-Hans"))
                ?? OcrEngine.TryCreateFromUserProfileLanguages()
                ?? throw new AutoUIFailure(FailureKind.Unsupported, "Install a Windows OCR language pack.");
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
                return new AutoUIOcrHit(line.Text, Rectangle.FromLTRB((int)(left / scale), (int)(top / scale),
                    (int)Math.Ceiling(right / scale), (int)Math.Ceiling(bottom / scale)));
            }).ToArray();
        }
        finally { OcrGate.Release(); }
    }

    internal static AutoUIWindowIdentity Window(AutoUINode node) => node.Handle switch
    {
        AutoUIDesktopTarget desktop => desktop.Window,
        AutoUIVisualTarget visual => visual.Window,
        _ => throw new AutoUIFailure(FailureKind.Unsupported, "Visual access requires a desktop window scope.")
    };
    internal static Task<Bitmap> Capture(AutoUINode node, AutoUIOperationContext context)
    {
        var window = Window(node);
        context.ThrowIfCancellationRequested();
        AutoUINativeWindow.RequireForeground(window);
        var bounds = AutoUINativeWindow.Bounds(window.Handle);
        var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        try
        {
            AutoUINativeWindow.RequireVisibleRegion(window, bounds);
            using var graphics = Graphics.FromImage(bitmap);
            graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
            context.ThrowIfCancellationRequested();
            AutoUINativeWindow.RequireVisibleRegion(window, bounds);
            if (AutoUINativeWindow.Bounds(window.Handle) != bounds) throw new AutoUIFailure(FailureKind.Unavailable, "Window moved during capture.");
            return Task.FromResult(bitmap);
        }
        catch { bitmap.Dispose(); throw; }
    }
    public async Task<IReadOnlyList<AutoUINode>> Find(AutoUISelector selector, AutoUINode? parent, AutoUIOperationContext context)
    {
        if (parent is null) throw new ArgumentException("Visual selectors require a window scope.");
        var window = Window(parent);
        var bounds = AutoUINativeWindow.Bounds(window.Handle);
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
                    return new AutoUINode(ProviderKind.Point, new AutoUIVisualTarget(window, bounds, position, h.Text), h.Text,
                        Bounds: position, Capabilities: ["Click"]);
                }).ToArray();
            }
            var point = new Rectangle(bounds.X + (int)(bounds.Width * region.X), bounds.Y + (int)(bounds.Height * region.Y), 1, 1);
            return [new(ProviderKind.Point, new AutoUIVisualTarget(window, bounds, point, ""), Bounds: point, Capabilities: ["Click"])];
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
            return new AutoUINode(ProviderKind.Ocr, new AutoUIVisualTarget(window, bounds, rect, h.Text),
                h.Text, Bounds: rect, Capabilities: ["Click", "Input", "Text"]);
        }).ToArray();
    }
    public string Identify(AutoUINode node)
    {
        var target = (AutoUIVisualTarget)node.Handle;
        return $"hwnd=0x{target.Window.Handle:X};pid={target.Window.ProcessId};started={target.Window.Started}";
    }
    public async Task Act(AutoUINode node, UiAction action, string? value, AutoUIOperationContext context)
    {
        var target = (AutoUIVisualTarget)node.Handle;
        await context.Runtime.InputGate.WaitAsync(context.Cancellation);
        try
        {
            context.ThrowIfCancellationRequested();
            if (action == UiAction.Show)
            {
                context.BeginActionDispatch();
                AutoUINativeWindow.Show(target.Window);
                context.MarkActionDispatched();
                return;
            }
            var point = new Point(target.Bounds.X + target.Bounds.Width / 2, target.Bounds.Y + target.Bounds.Height / 2);
            if (action is UiAction.Click or UiAction.Hover)
            {
                context.BeginActionDispatch();
                AutoUINativeWindow.Move(target.Window, target.WindowBounds, point, action == UiAction.Click, context);
                context.MarkActionDispatched();
            }
            else if (action is UiAction.Input or UiAction.TypeText)
            {
                context.BeginActionDispatch();
                AutoUINativeWindow.Move(target.Window, target.WindowBounds, point, true, context);
                context.MarkActionDispatched();
                context.BeginActionDispatch();
                AutoUINativeWindow.Type(target.Window, value!, action == UiAction.Input, context);
                context.MarkActionDispatched();
            }
            else if (action == UiAction.PressKey)
            {
                context.BeginActionDispatch();
                AutoUINativeWindow.Key(target.Window, value!, context);
                context.MarkActionDispatched();
            }
            else throw new AutoUIFailure(FailureKind.Unsupported, "OCR cannot prove checked/selected state. Configure a status delegate.");
        }
        finally { context.Runtime.InputGate.Release(); }
    }
    public Task<object?> Read(AutoUINode node, UiProperty property, AutoUIOperationContext context)
    {
        context.ThrowIfCancellationRequested();
        var target = (AutoUIVisualTarget)node.Handle;
        target.Window.Verify();
        return property == UiProperty.Text ? Task.FromResult<object?>(target.Text)
            : throw new AutoUIFailure(FailureKind.Unsupported, $"Visual target does not expose {property}.");
    }
    public Task<IReadOnlyList<AutoUIProbeNode>> Tree(AutoUINode node, int depth, int limit, AutoUIOperationContext context) =>
        Task.FromResult<IReadOnlyList<AutoUIProbeNode>>([new(node.Provider.ToString(), node.Name, "", "Text", node.Bounds, node.Capabilities ?? [])]);
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
