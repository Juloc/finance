#:project ../src/Base.Accounts
#:property PublishAot=false
// The fixed walkthrough of an app (TEST-04): opens the door and every place of the menu at 375, 820 and 1440 px (phone and wide also dark),
// saves a picture of each and reports what can be measured: a page wider than its window, a table that scrolls the page, layout that jumps
// while loading, errors in the console, failed requests and the load time. Run by walkthrough.sh against a throwaway instance; never against
// an installation with real data.
//
//   dotnet run walkthrough.cs -- <address> <output folder> [setup code]
//
// No package (CODE-02): the Chromium of the machine is driven over its DevTools protocol, a WebSocket of .NET. WALK_CHROME names the binary,
// WALK_PAGES a file with more paths (one per line, "#/items/1"), WALK_AFTER_SETUP a command that runs once the test account exists (seed data).
// WALK_PICTURES (0.5.1, DOC-04) turns it into the maker of the README pictures: "name=path name=path" are the pages, each taken at 375 px
// (sharp, twice the pixels) and 1440 px, light and dark, as the window shows it, in English, named <name>-<phone|wide>-<light|dark>.png;
// the door is not taken. The checks still run and are reported.
// The test account is made here with a random password that is never printed or stored, and only on this machine (localhost).
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Base.Accounts;

if (args.Length < 2) { Console.Error.WriteLine("usage: walkthrough.cs <address> <output folder> [setup code]"); return 2; }
var address = args[0].TrimEnd('/');
var output = args[1];
var setupCode = args.Length > 2 ? args[2] : null;
var chrome = Environment.GetEnvironmentVariable("WALK_CHROME") is { Length: > 0 } c ? c : "chromium";
// more than this much of the window moving while a page loads is a fault (the layout shift score of the browser; 0 is a page that never jumps)
const double ShiftLimit = 0.05;
Directory.CreateDirectory(output);

var pictures = (Environment.GetEnvironmentVariable("WALK_PICTURES") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
    .Select(x => x.Split('=', 2)).Where(x => x.Length == 2 && x[0].Length > 0 && x[1].Length > 0).Select(x => (Name: x[0], Path: x[1])).ToList();
var views = pictures.Count > 0
    ? new (string Name, int Width, int Height, bool Dark, int Scale)[] { ("phone-light", 375, 812, false, 2), ("phone-dark", 375, 812, true, 2), ("wide-light", 1440, 900, false, 1), ("wide-dark", 1440, 900, true, 1) }
    : [("phone", 375, 812, false, 1), ("phone-dark", 375, 812, true, 1), ("tablet", 820, 1180, false, 1), ("wide", 1440, 900, false, 1), ("wide-dark", 1440, 900, true, 1)];
var results = new List<View>();
View? current = null;
var inflight = new ConcurrentDictionary<string, bool>();
long lastActivity = Stopwatch.GetTimestamp();
TaskCompletionSource loaded = new();

var profile = Path.Combine(Path.GetTempPath(), "base-walk-" + Guid.NewGuid().ToString("N"));
Process? browser = null;
try
{
    string? endpoint = null;
    foreach (var sandbox in new[] { true, false })
    {
        Directory.CreateDirectory(profile);
        var start = new ProcessStartInfo(chrome) { RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in new[] { "--headless=new", "--remote-debugging-port=0", "--user-data-dir=" + profile, "--no-first-run", "--no-default-browser-check", "--disable-gpu", "--disable-dev-shm-usage", "--hide-scrollbars", "about:blank" })
            start.ArgumentList.Add(a);
        // inside a container Chromium cannot build its sandbox; the walkthrough only opens the own app on this machine
        if (!sandbox) { start.ArgumentList.Add("--no-sandbox"); Console.WriteLine("note: Chromium started without its sandbox (it did not start with it)"); }
        browser = Process.Start(start) ?? throw new InvalidOperationException("Chromium did not start: " + chrome);
        browser.ErrorDataReceived += (_, _) => { }; browser.OutputDataReceived += (_, _) => { };
        browser.BeginErrorReadLine(); browser.BeginOutputReadLine();
        var port = Path.Combine(profile, "DevToolsActivePort");
        for (var i = 0; i < 150 && !File.Exists(port) && !browser.HasExited; i++) await Task.Delay(100);
        if (File.Exists(port))
        {
            await Task.Delay(100);
            var lines = File.ReadAllLines(port);
            endpoint = $"ws://127.0.0.1:{lines[0]}{lines[1]}";
            break;
        }
        try { browser.Kill(true); } catch (InvalidOperationException) { }
        try { Directory.Delete(profile, true); } catch (IOException) { }
    }
    if (endpoint is null) { Console.Error.WriteLine("Chromium did not open its DevTools port: " + chrome); return 2; }

    using var cdp = new Cdp();
    await cdp.ConnectAsync(endpoint);
    var target = (string)(await cdp.Send("Target.createTarget", new JsonObject { ["url"] = "about:blank" }))!["targetId"]!;
    cdp.Session = (string)(await cdp.Send("Target.attachToTarget", new JsonObject { ["targetId"] = target, ["flatten"] = true }))!["sessionId"]!;

    cdp.Event += (method, p) =>
    {
        switch (method)
        {
            case "Page.loadEventFired": loaded.TrySetResult(); Touch(); break;
            case "Network.requestWillBeSent":
                // a live feed stays open for ever: it is not part of loading
                if ((string?)p["type"] is not ("EventSource" or "WebSocket")) inflight[(string)p["requestId"]!] = true;
                Touch(); break;
            case "Network.loadingFinished": inflight.TryRemove((string)p["requestId"]!, out _); Touch(); break;
            case "Network.loadingFailed":
                inflight.TryRemove((string)p["requestId"]!, out _); Touch();
                if ((bool?)p["canceled"] != true && (string?)p["errorText"] is { } why && !why.Contains("ERR_ABORTED", StringComparison.Ordinal)) current?.Requests.Add(Short(why));
                break;
            case "Network.responseReceived":
                if ((int?)p["response"]?["status"] is >= 400 and var status) current?.Requests.Add(Short($"{status} {Rel((string?)p["response"]?["url"] ?? "")}"));
                break;
            case "Runtime.consoleAPICalled":
                if ((string?)p["type"] == "error")
                    current?.Console.Add(Short(string.Join(' ', p["args"]!.AsArray().Select(a => (string?)a?["description"] ?? a?["value"]?.ToString() ?? ""))));
                break;
            case "Runtime.exceptionThrown":
                current?.Console.Add(Short("page error: " + ((string?)p["exceptionDetails"]?["exception"]?["description"] ?? (string?)p["exceptionDetails"]?["text"])));
                break;
            case "Log.entryAdded":
                // a failed request is already counted as a request
                if ((string?)p["entry"]?["level"] == "error" && (string?)p["entry"]?["source"] != "network") current?.Console.Add(Short((string?)p["entry"]?["text"] ?? ""));
                break;
        }
    };
    foreach (var domain in new[] { "Page", "Runtime", "Network", "Log" }) await cdp.Send(domain + ".enable");
    // counts how much of the window moved by itself while the page loaded (moves right after a tap or a key do not count)
    await cdp.Send("Page.addScriptToEvaluateOnNewDocument", new JsonObject
    {
        ["source"] = "window.__shift = 0; try { new PerformanceObserver((l) => { for (const e of l.getEntries()) if (!e.hadRecentInput) window.__shift += e.value; }).observe({ type: 'layout-shift', buffered: true }); } catch (e) {}",
    });

    // ---- the door, before anybody is signed in ----
    if (pictures.Count == 0) foreach (var view in views) await Visit("door", "/", view);
    else await Open(address + "/");                 // the README pictures leave the door out; the browser still has to stand on the app

    // ---- the test account (a fresh instance has none, AUTH-09) ----
    var me = await Me();
    var signedIn = (string?)me["user"] is not null;
    if (!signedIn && (bool?)me["setupNeeded"] == true && setupCode is not null)
    {
        if (new Uri(address).Host is not ("localhost" or "127.0.0.1" or "[::1]")) { Console.Error.WriteLine("The test account is only made on this machine (localhost)."); return 2; }
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        var begin = JsonNode.Parse(await Post("/api/setup/begin", new JsonObject { ["code"] = setupCode, ["user"] = "walker", ["password"] = password }))!;
        if ((string?)begin["secret"] is not { } secret) { Console.Error.WriteLine("The setup was refused: " + Short(begin.ToJsonString())); return 2; }
        var totp = Totp.Hotp(Base32.Decode(secret), TimeProvider.System.GetUtcNow().ToUnixTimeSeconds() / Totp.StepSeconds);
        await Post("/api/setup/finish", new JsonObject { ["code"] = setupCode, ["user"] = "walker", ["totp"] = totp });
        me = await Me();
        signedIn = (string?)me["user"] is not null;
        if (!signedIn) { Console.Error.WriteLine("The test account could not sign in."); return 2; }
        if (Environment.GetEnvironmentVariable("WALK_AFTER_SETUP") is { Length: > 0 } after)
        {
            using var seed = Process.Start(new ProcessStartInfo("bash") { ArgumentList = { "-c", after } })!;
            await seed.WaitForExitAsync();
            if (seed.ExitCode != 0) { Console.Error.WriteLine("The step after the setup failed (WALK_AFTER_SETUP)."); return 2; }
        }
    }

    // ---- every place of the menu, and what the app lists in its pages file ----
    var note = "";
    if (signedIn && pictures.Count > 0)
    {
        // the README is in English (DOC-01); the setting follows the account, so every page is drawn in English
        await Eval("fetch('/api/settings/lang', { method: 'PUT', headers: { 'Content-Type': 'application/json', 'X-Base': '1' }, body: JSON.stringify({ value: 'en' }) }).then((r) => r.status)");
        foreach (var (name, path) in pictures)
            foreach (var view in views) await Visit(name, path.StartsWith('#') ? "/" + path : path, view);
    }
    else if (signedIn)
    {
        await cdp.Send("Emulation.setDeviceMetricsOverride", new JsonObject { ["width"] = 1440, ["height"] = 900, ["deviceScaleFactor"] = 1, ["mobile"] = false });
        await Open(address + "/");
        var found = JsonNode.Parse(await Eval("JSON.stringify([...new Set([...document.querySelectorAll('.shell-side nav a[href], .shell-tabs a[href]')].map((a) => a.getAttribute('href')))])"))!.AsArray().Select(n => (string)n!).ToList();
        if (Environment.GetEnvironmentVariable("WALK_PAGES") is { Length: > 0 } file && File.Exists(file))
            found.AddRange(File.ReadLines(file).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("# ", StringComparison.Ordinal)));
        var pages = found.Where(p => p.StartsWith('#') || p.StartsWith('/')).Distinct().ToList();
        if (pages.Count == 0) pages.Add("#/");
        foreach (var path in pages)
            foreach (var view in views) await Visit(PageName(path), path.StartsWith('#') ? "/" + path : path, view);
    }
    else note = "Nobody is signed in and the instance is already set up: only the door was walked.";

    // ---- the summary: one line per view, then the faults ----
    var text = new StringBuilder();
    text.AppendLine("| page | view | load ms | wider than the window | table scrolls the page | layout shift | console errors | failed requests | note |");
    text.AppendLine("|---|---|---|---|---|---|---|---|---|");
    foreach (var r in results)
        text.AppendLine($"| {r.Page} | {r.Name} {r.Width} | {r.LoadMs?.ToString() ?? "-"} | {(r.Wide ? $"yes ({r.ScrollWidth} px)" : "no")} | {(r.Tables > 0 ? "yes" : "no")} | {r.Shift:0.000} | {r.Console.Count} | {r.Requests.Count} | {r.Note} |");
    var faults = new List<string>();
    foreach (var r in results)
    {
        var at = $"{r.Page} @{r.Name}";
        if (r.Failed) faults.Add($"{at}: did not open ({r.Note})");
        if (r.Wide) faults.Add($"{at}: the page is {r.ScrollWidth} px wide in a window of {r.Width} px (MOBILE-02)");
        if (r.Tables > 0) faults.Add($"{at}: a table is wider than the window and no wrapper of its own holds it (MOBILE-02)");
        if (r.Shift > ShiftLimit) faults.Add($"{at}: the layout jumped while loading (shift {r.Shift:0.000}, limit {ShiftLimit:0.00}; SHELL-02)");
        faults.AddRange(r.Console.Distinct().Select(x => $"{at}: console: {x}"));
        faults.AddRange(r.Requests.Distinct().Select(x => $"{at}: request: {x}"));
    }
    text.AppendLine();
    text.AppendLine($"{results.Count} views, {faults.Count} fault(s), slowest load {results.Max(r => r.LoadMs ?? 0)} ms.");
    foreach (var f in faults.Distinct()) text.AppendLine("- " + f);
    if (note.Length > 0) text.AppendLine(note);
    text.AppendLine();
    text.AppendLine("Pictures: " + output + " (look at them: the numbers do not show a page that is merely ugly, TEST-02)");
    if (pictures.Count == 0) File.WriteAllText(Path.Combine(output, "summary.md"), text.ToString());     // the README's folder gets only its pictures
    Console.Write(text);
    return faults.Count == 0 ? 0 : 1;

    // ---- helpers ----
    void Touch() => Interlocked.Exchange(ref lastActivity, Stopwatch.GetTimestamp());

    async Task<string> Eval(string expression)
    {
        var r = await cdp.Send("Runtime.evaluate", new JsonObject { ["expression"] = expression, ["awaitPromise"] = true, ["returnByValue"] = true });
        if (r?["exceptionDetails"] is { } bad) throw new InvalidOperationException((string?)bad["exception"]?["description"] ?? bad.ToJsonString());
        return r?["result"]?["value"]?.ToString() ?? "";
    }

    // who the browser is for the app; an address that is no app of the base answers with something else, and then only its first page is walked
    async Task<JsonNode> Me()
    {
        try { return JsonNode.Parse(await Eval("fetch('/api/auth/me').then((r) => r.text())")) as JsonObject ?? new JsonObject(); }
        catch (JsonException) { return new JsonObject(); }
    }

    // a request as a page of the app sends it (SEC-04: the own header, the own origin)
    Task<string> Post(string path, JsonObject body) =>
        Eval($"fetch({JsonSerializer.Serialize(path)}, {{ method: 'POST', headers: {{ 'Content-Type': 'application/json', 'X-Base': '1' }}, body: JSON.stringify({body.ToJsonString()}) }}).then((r) => r.text())");

    // opens an address from an empty page (a place behind # would otherwise not load anew) and waits until the page has come to rest
    async Task<int> Open(string url)
    {
        await cdp.Send("Page.navigate", new JsonObject { ["url"] = "about:blank" });
        await Task.Delay(100);
        inflight.Clear();
        loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var began = Stopwatch.GetTimestamp();
        Touch();
        await cdp.Send("Page.navigate", new JsonObject { ["url"] = url });
        await loaded.Task.WaitAsync(TimeSpan.FromSeconds(30));
        // at rest: nothing is being fetched and nothing was for half a second (10 seconds at most)
        while (Stopwatch.GetElapsedTime(began) < TimeSpan.FromSeconds(10) && !(inflight.IsEmpty && Stopwatch.GetElapsedTime(Interlocked.Read(ref lastActivity)) > TimeSpan.FromMilliseconds(500)))
            await Task.Delay(50);
        var ms = (int)Stopwatch.GetElapsedTime(began, Interlocked.Read(ref lastActivity)).TotalMilliseconds;
        await Task.Delay(250);        // the last answer is drawn
        return ms;
    }

    async Task Visit(string page, string path, (string Name, int Width, int Height, bool Dark, int Scale) view)
    {
        var r = new View(page, view.Name, view.Width);
        results.Add(r);
        var picture = Path.Combine(output, pictures.Count > 0 ? $"{page}-{view.Name}.png" : $"{page}-{view.Name}-{view.Width}.png");
        try
        {
            // a narrow window, not the browser's phone mode: in that mode Chromium reports no layout shift at all (tried with a page that jumps on purpose)
            await cdp.Send("Emulation.setDeviceMetricsOverride", new JsonObject { ["width"] = view.Width, ["height"] = view.Height, ["deviceScaleFactor"] = view.Scale, ["mobile"] = false });
            await cdp.Send("Emulation.setEmulatedMedia", new JsonObject { ["features"] = new JsonArray(new JsonObject { ["name"] = "prefers-color-scheme", ["value"] = view.Dark ? "dark" : "light" }) });
            current = r;
            r.LoadMs = await Open(address + path);
            var m = JsonNode.Parse(await Eval("""
                (() => {
                  const w = window.innerWidth, d = document.documentElement;
                  let loose = 0;
                  for (const t of document.querySelectorAll('table')) {
                    const r = t.getBoundingClientRect();
                    if (r.width === 0 || (r.right <= w + 1 && r.left >= -1)) continue;
                    let held = false;
                    for (let p = t.parentElement; p && p !== document.body; p = p.parentElement) {
                      if (getComputedStyle(p).overflowX === 'visible') continue;
                      const b = p.getBoundingClientRect();
                      held = b.right <= w + 1 && b.left >= -1;
                      break;
                    }
                    if (!held) loose++;
                  }
                  return JSON.stringify({ width: Math.max(d.scrollWidth, document.body ? document.body.scrollWidth : 0), view: w, shift: window.__shift || 0, tables: loose, height: Math.max(d.scrollHeight, window.innerHeight) });
                })()
                """))!;
            current = null;
            r.ScrollWidth = (int)m["width"]!;
            r.Wide = r.ScrollWidth > (int)m["view"]! + 1;
            r.Tables = (int)m["tables"]!;
            r.Shift = (double)m["shift"]!;
            // the picture shows the whole page: the window grows to its height first, so what is fixed to the window (the bar, the pill) stands at the end;
            // a README picture shows the window as a person sees it
            if (pictures.Count == 0)
            {
                await cdp.Send("Emulation.setDeviceMetricsOverride", new JsonObject { ["width"] = view.Width, ["height"] = Math.Clamp((int)m["height"]!, view.Height, 6000), ["deviceScaleFactor"] = 1, ["mobile"] = false });
                await Task.Delay(150);
            }
            var shot = await cdp.Send("Page.captureScreenshot", new JsonObject { ["format"] = "png" });
            File.WriteAllBytes(picture, Convert.FromBase64String((string)shot!["data"]!));
        }
        catch (Exception e) when (e is TimeoutException or InvalidOperationException or JsonException or WebSocketException)
        {
            current = null;
            r.Failed = true;
            r.Note = Short(e.Message.Split('\n')[0]);
        }
    }

    string Rel(string url) => url.StartsWith(address, StringComparison.Ordinal) ? url[address.Length..] : url;
}
finally
{
    if (browser is { HasExited: false }) { try { browser.Kill(true); await browser.WaitForExitAsync(); } catch (InvalidOperationException) { } }
    for (var i = 0; i < 20 && Directory.Exists(profile); i++) { try { Directory.Delete(profile, true); } catch (IOException) { await Task.Delay(100); } catch (UnauthorizedAccessException) { await Task.Delay(100); } }
}

static string Short(string s) => (s.Length > 200 ? s[..200] + "..." : s).Replace('\n', ' ').Replace("|", "\\|");

// "#/" is home, "#/days" days, "#/items/1" items-1
static string PageName(string path)
{
    var name = new string([.. path.Trim('#', '/').Select(ch => char.IsAsciiLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : '-')]).Trim('-');
    return name.Length == 0 ? "home" : name;
}

sealed class View(string page, string name, int width)
{
    public string Page { get; } = page;
    public string Name { get; } = name;
    public int Width { get; } = width;
    public int? LoadMs { get; set; }
    public int ScrollWidth { get; set; }
    public bool Wide { get; set; }
    public int Tables { get; set; }
    public double Shift { get; set; }
    public bool Failed { get; set; }
    public string? Note { get; set; }
    public List<string> Console { get; } = [];
    public List<string> Requests { get; } = [];
}

/// <summary>The DevTools protocol over one WebSocket: a call gets its answer by its id, everything else is an event.</summary>
sealed class Cdp : IDisposable
{
    private readonly ClientWebSocket _ws = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonNode?>> _waiting = new();
    private readonly SemaphoreSlim _write = new(1, 1);
    private int _next;
    public string? Session { get; set; }
    public event Action<string, JsonNode>? Event;

    public async Task ConnectAsync(string endpoint)
    {
        await _ws.ConnectAsync(new Uri(endpoint), CancellationToken.None);
        _ = Task.Run(ReadAsync);
    }

    public async Task<JsonNode?> Send(string method, JsonObject? parameters = null)
    {
        var id = Interlocked.Increment(ref _next);
        var answer = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[id] = answer;
        var message = new JsonObject { ["id"] = id, ["method"] = method, ["params"] = parameters ?? new JsonObject() };
        if (Session is not null) message["sessionId"] = Session;
        await _write.WaitAsync();
        try { await _ws.SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text, true, CancellationToken.None); }
        finally { _write.Release(); }
        return await answer.Task.WaitAsync(TimeSpan.FromSeconds(60));
    }

    private async Task ReadAsync()
    {
        var buffer = new byte[1 << 16];
        using var message = new MemoryStream();
        try
        {
            while (_ws.State == WebSocketState.Open)
            {
                var part = await _ws.ReceiveAsync(buffer, CancellationToken.None);
                if (part.MessageType == WebSocketMessageType.Close) break;
                message.Write(buffer, 0, part.Count);
                if (!part.EndOfMessage) continue;
                var node = JsonNode.Parse(message.GetBuffer().AsSpan(0, (int)message.Length))!;
                message.SetLength(0);
                if ((int?)node["id"] is { } id && _waiting.TryRemove(id, out var answer))
                {
                    if (node["error"] is { } error) answer.TrySetException(new InvalidOperationException((string?)error["message"] ?? "protocol error"));
                    else answer.TrySetResult(node["result"]);
                }
                else if ((string?)node["method"] is { } method) Event?.Invoke(method, node["params"] ?? new JsonObject());
            }
        }
        catch (WebSocketException) { }
        catch (ObjectDisposedException) { }
        foreach (var w in _waiting.Values) w.TrySetException(new InvalidOperationException("the browser closed the connection"));
    }

    public void Dispose() { _ws.Dispose(); _write.Dispose(); }
}
