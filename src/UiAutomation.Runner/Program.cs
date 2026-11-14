using System.Globalization;
using System.Text.Json;
using UiAutomation;
using UiAutomation.Catalog;
using UiAutomation.Flows;
using UiAutomation.Runner;

return await Runner.MainAsync(args);

public static class Runner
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
            var options = Arguments.Parse(args);
            if (options.Help) { Help(); return 0; }
            if (options.Configuration.TemporaryDirectory is { } temporary)
            {
                Directory.CreateDirectory(temporary);
                Environment.SetEnvironmentVariable("TEMP", Path.GetFullPath(temporary));
                Environment.SetEnvironmentVariable("TMP", Path.GetFullPath(temporary));
            }
            var catalog = new ApplicationCatalog();
            foreach (var (id, selector) in options.Configuration.Selectors) catalog.Override(id, selector);
            await using var runtime = new AutomationRuntime { Catalog = catalog, Options = options.Configuration.Retry };
            using var scope = runtime.UseAsCurrent();
            if (options.Configuration.LogLevel == "info")
                runtime.Diagnostic += d => Console.Error.WriteLine($"{d.OperationId} attempt={d.Attempt} elapsedMs={d.Elapsed.TotalMilliseconds:F0}");
            if (options.Command == "run")
            {
                if (options.Verb is not null) throw new ArgumentException("run takes no positional verb.");
                await UserFlow.Run(runtime, cancellation.Token);
                Console.WriteLine("User flow completed. The shipped UserFlow is empty and performs no UI actions.");
                return runtime.FailureCount == 0 ? 0 : 1;
            }
            if (options.Command == "examples") return await RunExample(options, runtime, catalog, cancellation.Token);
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
        UiAutomation.Runner [run|probe <verb>|examples] [options]
        No arguments: initialize an empty flow. Never executes legacy business logic.

        --config FILE --retry-times 3 --retry-interval-ms 3000 --timeout-ms 30000
        --browser auto|edge|chrome --cdp-endpoint URL --log-level warning|info|error
        --temp-dir DIRECTORY (optional writable process-local browser temporary directory)

        probe windows
        probe tree|find|screenshot|ocr|status
          --target AppId.Obs OR --process obs64 [--class CLASS] [--title TITLE]
          Browser: --cdp-endpoint URL (exactly one tab), or --url URL (new dedicated tab)
          Elements: --name NAME | --automation-id ID | --css CSS | --text TEXT
          --show (explicit foreground request) --depth 6 --limit 400
          --out FILE (required for screenshot) --property selected|checked|text|url
        Probe commands are read-only unless --show is explicitly specified.

        examples --flow environment|login|obs|play|pause|rehearsal|add|remove|explain|start|end|guard
          Preview only unless --execute is supplied.
          --contact TEXT --product-id ID --title TEXT --ending ISO8601 --url URL
          Uncalibrated permission windows require selector overrides in configuration.
        """);

    private static async Task<int> Probe(Arguments options, AutomationRuntime runtime, CancellationToken token)
    {
        var verb = options.Verb ?? throw new ArgumentException("probe requires a verb.");
        if (verb == "windows")
        {
            var windows = await runtime.ProbeWindows().WithCancellation(token);
            if (windows is null) return 1;
            await Output(windows, options.Value("out"), token);
            return 0;
        }
        if (verb is not ("tree" or "find" or "screenshot" or "ocr" or "status")) throw new ArgumentException("Unknown probe verb.");
        Control target;
        if (options.Value("url") is { } url || options.Configuration.CdpEndpoint is not null)
        {
            var browser = options.Configuration.CdpEndpoint is { } endpoint
                ? await BrowserApp.Connect(endpoint, runtime).WithCancellation(token)
                : await BrowserApp.Launch(options.Configuration.Browser, runtime).WithCancellation(token);
            if (browser is null) return 1;
            if (options.Value("url") is { } requestedUrl)
                target = await browser.Open(requestedUrl).WithCancellation(token) ?? throw new InvalidOperationException("Could not open page.");
            else
            {
                var tabs = await browser.Tabs().WithCancellation(token);
                if (tabs?.Count != 1) throw new ArgumentException("CDP probing requires exactly one tab or an explicit --url.");
                target = tabs[0];
            }
        }
        else if (options.Value("target") is { } id) target = runtime.Bind(id);
        else target = runtime.Bind(Selector.Window(options.Value("process"), options.Value("class"), options.Value("title")));
        if (options.Show && !await target.ShowIfNotShowing().WithCancellation(token)) return 1;
        var selectors = new List<Selector>();
        if (options.Value("name") is { } name) selectors.Add(Selector.ByName(name));
        if (options.Value("automation-id") is { } automationId) selectors.Add(Selector.ByAutomationId(automationId));
        if (options.Value("css") is { } css) selectors.Add(Selector.Css(css));
        if (options.Value("text") is { } text)
            selectors.Add(target is BrowserControl ? Selector.Text(text) : Selector.Ocr(text));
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
        var json = JsonSerializer.Serialize(result, Arguments.Json);
        if (path is null) Console.WriteLine(json);
        else
        {
            await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(json.AsMemory(), token);
        }
    }
    private static async Task<int> RunExample(Arguments options, AutomationRuntime runtime, ApplicationCatalog catalog, CancellationToken token)
    {
        var flow = options.Required("flow");
        var allowed = new[] { "environment", "login", "obs", "play", "pause", "rehearsal", "add", "remove", "explain", "start", "end", "guard" };
        if (!allowed.Contains(flow)) throw new ArgumentException("Unknown example flow.");
        if (!options.Execute) { Console.WriteLine($"Preview: {flow}. No UI action performed. Use --execute only after reviewing the procedure."); return 0; }
        bool success;
        switch (flow)
        {
            case "environment": success = await Procedures.EnvironmentCheck(runtime, token); break;
            case "obs": success = await Procedures.PrepareObs(runtime.Bind(AppId.Obs), token); break;
            case "play": case "pause": success = await Procedures.SetMediaPlaying(runtime.Bind(AppId.Obs), flow == "play", token); break;
            case "rehearsal": success = await Procedures.ConfigureRehearsal(runtime, options.Required("contact"), token); break;
            case "start": success = await Procedures.StartBroadcast(runtime, options.Required("title"), token); break;
            case "end": success = await Procedures.EndBroadcast(runtime, token); break;
            case "guard":
                if (!DateTimeOffset.TryParse(options.Required("ending"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var ending))
                    throw new ArgumentException("--ending requires an ISO8601 timestamp with offset.");
                await Procedures.Guard(runtime, ending, _ => { Console.WriteLine("Warning detected; no automatic broadcast action taken."); return Task.CompletedTask; }, token);
                success = true;
                break;
            default:
                var browser = options.Configuration.CdpEndpoint is { } endpoint
                    ? await BrowserApp.Connect(endpoint, runtime).WithCancellation(token)
                    : await BrowserApp.Launch(options.Configuration.Browser, runtime).WithCancellation(token);
                if (browser is null) return 1;
                if (flow == "login")
                {
                    Control? permission = options.Configuration.Selectors.ContainsKey(ApplicationCatalog.Key(PageId.BrowserPermission)) ? runtime.Bind(PageId.BrowserPermission) : null;
                    Control? login = options.Configuration.Selectors.ContainsKey(ApplicationCatalog.Key(PageId.WeChatLogin)) ? runtime.Bind(PageId.WeChatLogin) : null;
                    success = await Procedures.Login(browser, catalog, permission, login, token) is not null;
                }
                else
                {
                    var page = await browser.Open(options.Value("url") ?? catalog.PageUrl(PageId.ChannelsProducts)).WithCancellation(token);
                    if (page is null) return 1;
                    var id = options.Required("product-id");
                    success = flow switch
                    {
                        "add" => await Procedures.AddProduct(page, id, token),
                        "remove" => await Procedures.RemoveProduct(page, id, token),
                        _ => await Procedures.ExplainProduct(page, id, token)
                    };
                }
                break;
        }
        Console.WriteLine(success ? "Procedure postcondition satisfied." : "Procedure postcondition not satisfied.");
        return success ? 0 : 1;
    }
}
