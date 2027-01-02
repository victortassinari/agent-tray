using System.Net;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentTray.Core;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace AgentTray.Web;

/// <summary>
/// The pages, and the door to the resident. The key of a browser goes in a header, or in the first message of a socket, and never in a cookie nor in an address: so no other page,
/// even of this same computer, can make a browser use it.
/// </summary>
internal static class Site
{
    private const int MostBody = 1 << 20;
    private static readonly Dictionary<string, (byte[] Bytes, string Type, string Tag)> Files = Load();

    /// <param name="ask">How the resident is asked.</param>
    internal static WebApplication Build(int port, Func<Request, Task<Response>> ask)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(2));
        builder.WebHost.ConfigureKestrel(o =>
        {
            o.AddServerHeader = false;
            o.Limits.MaxRequestBodySize = MostBody;
            o.Limits.MaxConcurrentUpgradedConnections = 500;
            o.Listen(IPAddress.Loopback, port);
        });
        var app = builder.Build();
        var door = new Door(ask);
        var live = new Live(ask, app.Lifetime.ApplicationStopping);
        app.UseWebSockets(new() { KeepAliveInterval = TimeSpan.FromSeconds(20), KeepAliveTimeout = TimeSpan.FromSeconds(20) });
        app.Run(c => Answer(c, door, live, ask, app.Lifetime.ApplicationStopping));
        return app;
    }

    private static async Task Answer(HttpContext c, Door door, Live live, Func<Request, Task<Response>> ask, CancellationToken end)
    {
        Guard(c.Response.Headers);
        if (!await door.Knows(c.Request.Host.Host)) { await Say(c, 421, "This name is not of this panel. See: atray web allow"); return; }
        var path = c.Request.Path.Value ?? "/";
        if (c.WebSockets.IsWebSocketRequest)
        {
            if (!Same(c.Request)) { c.Response.StatusCode = 403; return; }
            if (path is not ("/ws" or "/ws/terminal")) { c.Response.StatusCode = 404; return; }
            if (!door.Waits()) { c.Response.StatusCode = 503; return; }
            WebSocket accepted;
            try { accepted = await c.WebSockets.AcceptWebSocketAsync(); } catch { door.Said(); throw; }
            using var socket = accepted;
            using var over = CancellationTokenSource.CreateLinkedTokenSource(end, c.RequestAborted);
            try { if (path == "/ws") await live.Serve(socket, door, over.Token); else await TerminalSocket.Serve(socket, door, ask, over.Token); }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException or JsonException or ObjectDisposedException) { /* the browser went away */ }
            return;
        }
        if (HttpMethods.IsGet(c.Request.Method) || HttpMethods.IsHead(c.Request.Method)) { await File(c, path); return; }
        if (!HttpMethods.IsPost(c.Request.Method)) { c.Response.StatusCode = 405; return; }
        if (!Same(c.Request) || c.Request.ContentType?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) != true) { await Say(c, 403, "This did not come from the panel."); return; }
        try
        {
            var r = await JsonSerializer.DeserializeAsync(c.Request.Body, WireJson.Default.Request, c.RequestAborted) ?? throw new JsonException();
            switch (path)
            {
                case "/api/login":
                    // What does not even look like a code does not get to the resident.
                    if (r.Text is not { Length: >= 20 and <= 40 }) { await Say(c, 401, Texts.T("This code is not valid.", "Este código não vale.")); return; }
                    // The name is only to tell one browser from another in the list.
                    var given = await ask(new() { Command = "web-login", Text = r.Text, Id = r.Id });
                    await Say(c, given.Ok ? 200 : 401, given);
                    return;
                case "/api/logout":
                    if (Key(c.Request) is { } gone && await door.Opens(gone)) { await ask(new() { Command = "web-revoke", Id = gone }); door.Forget(); }
                    await Say(c, 200, new Response());
                    return;
                case "/api/do":
                    if (Key(c.Request) is not { } key || !await door.Opens(key, now: r.Command is "web-code")) { await Say(c, 401, "Sign in first."); return; }
                    if (!Hub.FromWeb(r.Command)) { await Say(c, 400, $"Unknown command: {r.Command}"); return; }
                    (r.FromAgent, r.FromTerminal, r.Device) = (null, null, key);
                    var answer = await ask(r);
                    if (r.Command == "web-revoke") door.Forget();
                    live.Hurry();
                    await Say(c, 200, answer);
                    return;
                default: c.Response.StatusCode = 404; return;
            }
        }
        catch (JsonException) { await Say(c, 400, "This is not understood."); }
        catch (Microsoft.AspNetCore.Http.BadHttpRequestException e) { await Say(c, e.StatusCode, "This is too long."); }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) { await Say(c, 503, "Agent Tray is not running."); }
    }

    private static string? Key(HttpRequest r) => r.Headers.Authorization.ToString() is { } a && a.StartsWith("Bearer ", StringComparison.Ordinal) ? a[7..].Trim() : null;

    /// <summary>A browser always says which page asks. A page of another place has another name, or another port.</summary>
    internal static bool Same(HttpRequest r) => r.Headers.Origin is [{ } origin] && Uri.TryCreate(origin, UriKind.Absolute, out var u) && u.Scheme is "http" or "https"
        && r.Host.HasValue && string.Equals(u.Authority, new Uri($"{u.Scheme}://{r.Host.Value}").Authority, StringComparison.OrdinalIgnoreCase);

    private static void Guard(IHeaderDictionary h)
    {
        // The terminal writes its own styles, and nothing else is let in from outside.
        h.ContentSecurityPolicy = "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self'; connect-src 'self'; manifest-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        h.XContentTypeOptions = "nosniff";
        h.XFrameOptions = "DENY";
        h["Referrer-Policy"] = "no-referrer";
        h["Cross-Origin-Opener-Policy"] = "same-origin";
        h["Cross-Origin-Resource-Policy"] = "same-origin";
        h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=(), usb=()";
        h.CacheControl = "no-store";
    }

    private static Task Say(HttpContext c, int code, string error) => Say(c, code, new Response { Ok = false, Error = error });
    private static async Task Say(HttpContext c, int code, Response r)
    {
        c.Response.StatusCode = code;
        c.Response.ContentType = "application/json; charset=utf-8";
        await c.Response.Body.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(r, WireJson.Default.Response));
    }

    private static Dictionary<string, (byte[], string, string)> Load()
    {
        var all = new Dictionary<string, (byte[], string, string)>();
        var mine = Assembly.GetExecutingAssembly();
        foreach (var name in mine.GetManifestResourceNames().Where(n => n.StartsWith('/')))
        {
            using var s = mine.GetManifestResourceStream(name)!;
            var bytes = new byte[s.Length];
            s.ReadExactly(bytes);
            all[name] = (bytes, Path.GetExtension(name) switch
            {
                ".html" => "text/html; charset=utf-8", ".js" or ".mjs" => "text/javascript; charset=utf-8", ".css" => "text/css; charset=utf-8", ".png" => "image/png", ".svg" => "image/svg+xml",
                ".woff2" => "font/woff2", ".webmanifest" => "application/manifest+json", _ => "application/octet-stream",
            }, $"\"{Convert.ToHexStringLower(SHA256.HashData(bytes))[..20]}\"");
        }
        return all;
    }

    private static async Task File(HttpContext c, string path)
    {
        if (!Files.TryGetValue(path == "/" ? "/index.html" : path, out var f)) { c.Response.StatusCode = 404; return; }
        // Kept by the browser, which asks each time whether it is still the same: an update shows at once.
        (c.Response.Headers.CacheControl, c.Response.Headers.ETag) = ("no-cache", f.Tag);
        if (c.Request.Headers.IfNoneMatch == f.Tag) { c.Response.StatusCode = 304; return; }
        (c.Response.ContentType, c.Response.ContentLength) = (f.Type, f.Bytes.Length);
        if (HttpMethods.IsGet(c.Request.Method)) await c.Response.Body.WriteAsync(f.Bytes);
    }
}

/// <summary>Who comes in: by which name, and with which key. What the resident said serves for a few seconds.</summary>
internal sealed class Door(Func<Request, Task<Response>> ask)
{
    private static readonly TimeSpan Lasts = TimeSpan.FromSeconds(5);
    private readonly Lock _lock = new();
    private readonly Dictionary<string, DateTime> _good = [];
    private (List<string> Names, DateTime At) _hosts = ([], default);

    /// <summary>A page of the internet can give its own name the address of this computer, and then the browser takes this for it. Only names that are known are answered.</summary>
    internal async Task<bool> Knows(string host)
    {
        if (host is "127.0.0.1" or "localhost") return true;
        if (!Hub.IsHostName(host)) return false;
        bool old;
        lock (_lock) old = DateTime.UtcNow - _hosts.At > Lasts;
        if (old)
        {
            List<string> names = [];
            try { names = (await ask(new() { Command = "web-check", Text = "" })).Web?.Hosts ?? []; } catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) { }
            lock (_lock) _hosts = (names, DateTime.UtcNow);
        }
        lock (_lock) return _hosts.Names.Contains(host, StringComparer.OrdinalIgnoreCase);
    }

    internal async Task<bool> Opens(string key, bool now = false)
    {
        if (key.Length != 43 || !key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return false;
        var print = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        if (!now) lock (_lock) if (_good.TryGetValue(print, out var at) && DateTime.UtcNow - at < Lasts) return true;
        var good = (await ask(new() { Command = "web-check", Text = key })).Ok;
        lock (_lock)
        {
            if (_good.Count > 100) _good.Clear();
            if (good) _good[print] = DateTime.UtcNow; else _good.Remove(print);
        }
        return good;
    }

    private int _waiting;
    /// <summary>Sockets that did not say yet who they are have a place of their own, so that they do not take the one of who did.</summary>
    internal bool Waits() { if (Interlocked.Increment(ref _waiting) <= 64) return true; Interlocked.Decrement(ref _waiting); return false; }
    internal void Said() => Interlocked.Decrement(ref _waiting);

    internal void Forget() { lock (_lock) _good.Clear(); }
}

/// <summary>Messages of a socket.</summary>
internal static class Sockets
{
    /// <summary>The next one, whole. Null when it closed, or when it is longer than it may be.</summary>
    internal static async Task<(WebSocketMessageType Type, ReadOnlyMemory<byte> Bytes)?> Next(WebSocket s, byte[] buffer, CancellationToken end)
    {
        for (var n = 0; ;)
        {
            if (n == buffer.Length) return null;
            var r = await s.ReceiveAsync(buffer.AsMemory(n), end);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            n += r.Count;
            if (r.EndOfMessage) return (r.MessageType, buffer.AsMemory(0, n));
        }
    }

    /// <summary>The first message says who it is. Nothing is said, nor opened, before that.</summary>
    internal static async Task<(string Key, JsonElement Hello)?> Hello(WebSocket s, Door door, CancellationToken end)
    {
        try
        {
            if (await First(s, door, end) is { } first) return first;
            // It is not waited for: who does not answer would keep its place.
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await s.CloseOutputAsync((WebSocketCloseStatus)4401, "sign in", limit.Token);
            try { await s.ReceiveAsync(new byte[1], limit.Token); } catch (Exception e) when (e is OperationCanceledException or WebSocketException) { }
            return null;
        }
        finally { door.Said(); }
    }

    private static async Task<(string Key, JsonElement Hello)?> First(WebSocket s, Door door, CancellationToken end)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(end);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        if (await Next(s, new byte[4096], limit.Token) is { Type: WebSocketMessageType.Text } m)
        {
            using var j = JsonDocument.Parse(m.Bytes);
            if (j.RootElement.ValueKind == JsonValueKind.Object && j.RootElement.TryGetProperty("key", out var k) && k.ValueKind == JsonValueKind.String && k.GetString() is { } key && await door.Opens(key)) return (key, j.RootElement.Clone());
        }
        return null;
    }

    /// <summary>Ends what is open when the key is taken away.</summary>
    internal static async Task Watch(string key, Door door, CancellationTokenSource over)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(10), over.Token);
                try { if (!await door.Opens(key)) break; } catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) { /* it is starting again */ }
            }
            await over.CancelAsync();
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { }
    }
}
