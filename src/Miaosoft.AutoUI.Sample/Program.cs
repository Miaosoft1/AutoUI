using System.Diagnostics;
using Miaosoft.AutoUI;

var schedule = AutoUISchedule.Parse(args);
if (schedule is not null)
    await schedule.WaitAsync();

await using var runtime = new AutoUIRuntime();
await using var browser = await AutoUIBrowser.Launch(BrowserKind.Auto, runtime)
    ?? throw new InvalidOperationException("No supported browser is available.");
var html = Uri.EscapeDataString("""
    <button onclick="document.querySelector('#result').textContent='Clicked'">Run sample</button>
    <p id="result">Ready</p>
    """);
var page = await browser.Open($"data:text/html,{html}")
    ?? throw new InvalidOperationException("The sample browser page could not be opened.");
var button = await page.Attach(
        "sample-button",
        AutoUISelector.Role("button", "Run sample"),
        AutoUISelector.Text("Run sample"))
    ?? throw new InvalidOperationException("The sample button was not found.");
await button.Click();
var result = await page.Find(AutoUISelector.Text("Clicked"))
    ?? throw new InvalidOperationException("The browser postcondition was not satisfied.");
Console.WriteLine($"Browser: {await result.GetText()}");

using var notepad = Process.Start(new ProcessStartInfo("notepad.exe") { UseShellExecute = true })
    ?? throw new InvalidOperationException("Notepad could not be started.");
try
{
    var window = await runtime.Attach(
            "sample-notepad",
            AutoUISelector.Window(process: "notepad", processId: notepad.Id))
        .Retry(10).Interval(250)
        ?? throw new InvalidOperationException("The Notepad window was not found.");
    if (!await window.ShowIfNotShowing())
        throw new InvalidOperationException("The Notepad window could not be foregrounded.");
    var editor = await window.Attach(
            "sample-editor",
            AutoUISelector.ByAutomationId("ContentRichEditBox"),
            AutoUISelector.ByControlType("Edit"))
        .Retry(5).Interval(250)
        ?? throw new InvalidOperationException("The Notepad editor was not found.");
    await editor.Input("Miaosoft.AutoUI sample");
    if (await editor.GetText() != "Miaosoft.AutoUI sample")
        throw new InvalidOperationException("The Notepad postcondition was not satisfied.");
    await editor.Input("");
}
finally
{
    if (!notepad.HasExited && !notepad.CloseMainWindow())
        notepad.Kill(entireProcessTree: true);
}
