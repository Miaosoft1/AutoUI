using System.Diagnostics;
using System.Drawing;
using Miaosoft.AutoUI.Providers;
using AutoUIControl = Miaosoft.AutoUI.AutoUIControl;

namespace Miaosoft.AutoUI.Tests;

[TestClass]
public sealed class DesktopTests
{
    [TestMethod]
    public async Task UiaFixtureSupportsValueToggleAndDynamicWindowClosureWithoutActivation()
    {
        using var fixture = new DesktopFixture();
        await using var runtime = new AutoUIRuntime { Options = new(0, 0, 5000) };
        var root = runtime.Bind(AutoUISelector.Window(Process.GetCurrentProcess().ProcessName, title: fixture.Title));
        Assert.IsTrue(await root.Exist());
        var input = await root.Find(AutoUISelector.ByAutomationId("FixtureInput"));
        Assert.IsNotNull(input);
        await input.Input("isolated fixture");
        Assert.AreEqual("isolated fixture", await input.GetText());
        var check = await root.Find(AutoUISelector.ByAutomationId("FixtureCheck"));
        Assert.IsNotNull(check);
        await check.Check();
        Assert.IsTrue(await check.IsChecked());
        await check.Uncheck();
        Assert.IsFalse(await check.IsChecked());
        var tree = await root.Probe();
        Assert.IsNotNull(tree);
        Assert.IsTrue(tree.Nodes.Any(n => n.AutomationId == "FixtureInput"));
        fixture.Close();
        Assert.IsFalse(await root.Exist());
    }
    [TestMethod]
    public async Task OcrFixtureReadsSyntheticTextWithoutCapturingDesktop()
    {
        await using var runtime = new AutoUIRuntime { Options = new(0, 0, 10000) };
        using var image = new Bitmap(700, 130);
        using (var g = Graphics.FromImage(image))
        {
            g.Clear(Color.White);
            using var font = new Font("Arial", 48, GraphicsUnit.Pixel);
            g.DrawString("AUTOMATION 12345", font, Brushes.Black, 15, 20);
        }
        var hits = await runtime.Bind(AutoUISelector.Window("unused")).Recognize(image);
        Assert.IsNotNull(hits);
        Assert.IsTrue(hits.Any(h => h.Text.Contains("12345", StringComparison.Ordinal)), string.Join(" | ", hits.Select(h => h.Text)));
    }
}

internal sealed class DesktopFixture : IDisposable
{
    private readonly TaskCompletionSource<Form> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread _thread;
    private Form _form;
    internal string Title { get; } = "AutomationFixture-" + Guid.NewGuid().ToString("N");
    public DesktopFixture()
    {
        _thread = new Thread(() =>
        {
            var form = new NoActivateForm { Text = Title, Width = 400, Height = 220, ShowInTaskbar = false };
            form.Controls.Add(new TextBox { Name = "FixtureInput", AccessibleName = "Fixture input", Top = 20, Left = 20, Width = 300 });
            form.Controls.Add(new CheckBox { Name = "FixtureCheck", AccessibleName = "Fixture check", Text = "Check", Top = 60, Left = 20 });
            form.Shown += (_, _) => _ready.TrySetResult(form);
            Application.Run(form);
        }) { IsBackground = true };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _form = _ready.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
    }
    internal void Close()
    {
        if (!_form.IsDisposed) _form.Invoke(_form.Close);
        _thread.Join(TimeSpan.FromSeconds(5));
    }
    public void Dispose() => Close();
    private sealed class NoActivateForm : Form
    {
        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams
        {
            get { var result = base.CreateParams; result.ExStyle |= 0x08000000; return result; }
        }
    }
}
