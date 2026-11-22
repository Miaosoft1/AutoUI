using System.Text.Json;

namespace Miaosoft.AutoUI.Runner;

public static class AutoUIRunner
{
    public static async Task<int> MainAsync(string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; cancellation.Cancel(); };
        Console.CancelKeyPress += cancel;
        var oldTemp = Environment.GetEnvironmentVariable("TEMP");
        var oldTmp = Environment.GetEnvironmentVariable("TMP");
        try
        {
            var options = AutoUIArguments.Parse(args);
            if (options.Help) { Help(); return 0; }
            if (options.Configuration.TemporaryDirectory is { } temporary)
            {
                Directory.CreateDirectory(temporary);
                Environment.SetEnvironmentVariable("TEMP", Path.GetFullPath(temporary));
                Environment.SetEnvironmentVariable("TMP", Path.GetFullPath(temporary));
            }
            await using var runtime = new AutoUIRuntime { Options = options.Configuration.Retry };
            using var scope = runtime.UseAsCurrent();
            if (options.Configuration.LogLevel == "info")
                runtime.Diagnostic += d =>
                    Console.Error.WriteLine($"{d.OperationId} attempt={d.Attempt} elapsedMs={d.Elapsed.TotalMilliseconds:F0}");
            if (options.Command == "run")
            {
                if (options.Verb is not null) throw new ArgumentException("run takes no positional verb.");
                Console.WriteLine("Miaosoft.AutoUI Runner initialized. No UI actions were requested.");
                return 0;
            }
            return await Probe(options, runtime, cancellation.Token);
        }
        catch (OperationCanceledException) { Console.Error.WriteLine("Canceled."); return 130; }
        catch (Exception error) when (error is ArgumentException or JsonException or IOException or InvalidOperationException)
        { Console.Error.WriteLine($"Configuration/runtime error: {error.Message}"); return 2; }
        finally
        {
            Console.CancelKeyPress -= cancel;
            Environment.SetEnvironmentVariable("TEMP", oldTemp);
            Environment.SetEnvironmentVariable("TMP", oldTmp);
        }
    }

    private static void Help() => Console.WriteLine("""
        Miaosoft.AutoUI.Runner [run|probe <verb>|--help] [options]
        No arguments or "run": initialize infrastructure only. No UI action is performed.

        --config FILE --retry-times 3 --retry-interval-ms 3000 --timeout-ms 30000
        --browser auto|edge|chrome --cdp-endpoint URL --log-level warning|info|error
        --temp-dir DIRECTORY (optional writable process-local browser temporary directory)

        probe windows
        probe tree|find|screenshot|ocr|status
          Desktop: --process NAME [--class CLASS] [--title TITLE]
          Browser: --cdp-endpoint URL (exactly one tab), or --url URL (new dedicated tab)
          Elements: --name NAME | --automation-id ID | --css CSS | --text TEXT
          --show (explicit foreground request) --depth 6 --limit 400
          --out FILE (required for screenshot) --property selected|checked|text|url
        Probe commands are read-only unless --show is explicitly specified.
        """);

    private static async Task<int> Probe(AutoUIArguments options, AutoUIRuntime runtime, CancellationToken token)
    {
        var verb = options.Verb ?? throw new ArgumentException("probe requires a verb.");
        if (verb == "windows")
        {
            var windows = await runtime.ProbeWindows().WithCancellation(token);
            if (windows is null) return 1;
            await Output(windows, options.Value("out"), token);
            return 0;
        }
        if (verb is not ("tree" or "find" or "screenshot" or "ocr" or "status"))
            throw new ArgumentException("Unknown probe verb.");
        AutoUIControl target;
        if (options.Value("url") is { } || options.Configuration.CdpEndpoint is not null)
        {
            var browser = options.Configuration.CdpEndpoint is { } endpoint
                ? await AutoUIBrowser.Connect(endpoint, runtime).WithCancellation(token)
                : await AutoUIBrowser.Launch(options.Configuration.Browser, runtime).WithCancellation(token);
            if (browser is null) return 1;
            if (options.Value("url") is { } requestedUrl)
                target = await browser.Open(requestedUrl).WithCancellation(token)
                    ?? throw new InvalidOperationException("Could not open page.");
            else
            {
                var tabs = await browser.Tabs().WithCancellation(token);
                if (tabs?.Count != 1)
                    throw new ArgumentException("CDP probing requires exactly one tab or an explicit --url.");
                target = tabs[0];
            }
        }
        else
            target = runtime.Bind(AutoUISelector.Window(options.Value("process"), options.Value("class"), options.Value("title")));
        if (options.Show && !await target.ShowIfNotShowing().WithCancellation(token)) return 1;
        var selectors = new List<AutoUISelector>();
        if (options.Value("name") is { } name) selectors.Add(AutoUISelector.ByName(name));
        if (options.Value("automation-id") is { } automationId) selectors.Add(AutoUISelector.ByAutomationId(automationId));
        if (options.Value("css") is { } css) selectors.Add(AutoUISelector.Css(css));
        if (options.Value("text") is { } text)
            selectors.Add(target is AutoUIBrowserControl ? AutoUISelector.Text(text) : AutoUISelector.Ocr(text));
        if (selectors.Count > 1) throw new ArgumentException("Choose only one element selector.");
        if (selectors.Count == 1) target = target.Child(selectors[0]);
        object? result = null;
        switch (verb)
        {
            case "find": result = await target.Exist().WithCancellation(token); break;
            case "tree":
                result = await target.Probe(Number("depth", 6), Number("limit", 400)).WithCancellation(token); break;
            case "ocr": result = await target.ReadOcr().WithCancellation(token); break;
            case "status":
                result = options.Value("property") switch
                {
                    "selected" => await target.IsSelected().WithCancellation(token),
                    "checked" => await target.IsChecked().WithCancellation(token),
                    "url" => await target.GetUrl().WithCancellation(token),
                    "text" or null => await target.GetText().WithCancellation(token),
                    _ => throw new ArgumentException("Unknown status property.")
                };
                break;
            case "screenshot":
                var output = options.Required("out");
                if (File.Exists(output)) throw new ArgumentException("Refusing to overwrite an existing screenshot.");
                using (var image = await target.Screenshot().WithCancellation(token))
                {
                    if (image is null) return 1;
                    image.Save(output, System.Drawing.Imaging.ImageFormat.Png);
                }
                return 0;
        }
        if (result is null) return 1;
        await Output(result, options.Value("out"), token);
        return runtime.FailureCount == 0 ? 0 : 1;

        int Number(string key, int fallback) => options.Value(key) is not { } text ? fallback
            : int.TryParse(text, out var number) ? number : throw new ArgumentException($"--{key} requires an integer.");
    }

    private static async Task Output(object result, string? path, CancellationToken token)
    {
        var json = JsonSerializer.Serialize(result, AutoUIArguments.Json);
        if (path is null) Console.WriteLine(json);
        else
        {
            await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(json.AsMemory(), token);
        }
    }
}
