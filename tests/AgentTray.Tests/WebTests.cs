using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using AgentTray.Core;
using AgentTray.Web;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentTray.Tests;

/// <summary>The web panel: who comes in, from where, and what it may ask for.</summary>
public sealed class WebTests : IAsyncLifetime
{
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-tray-web-").FullName;
    private readonly List<Request> _asked = [];
    private readonly HttpClient _http = new();
    private Microsoft.AspNetCore.Builder.WebApplication _app = null!;
    private WebAccess _access = null!;
    private DateTimeOffset _now = DateTimeOffset.UtcNow;
    private int _port;
    private string Here => $"http://127.0.0.1:{_port}";

    public async ValueTask InitializeAsync()
    {
        _access = new(new Store(_dir)) { Now = () => _now };
        using (var l = new TcpListener(IPAddress.Loopback, 0)) { l.Start(); _port = ((IPEndPoint)l.LocalEndpoint).Port; }
        _app = Site.Build(_port, r =>
        {
            lock (_asked) _asked.Add(r);
            return Task.FromResult(r.Command switch
            {
                "web-login" => _access.Login(r.Text ?? "", r.Id ?? "") is { } key ? new Response { Text = key } : new() { Ok = false, Error = "no" },
                "web-check" => new() { Ok = _access.Check(r.Text ?? ""), Web = new() { Hosts = ["box.example.ts.net"] } },
                "web-revoke" => new() { Text = _access.Revoke(r.Id ?? "").ToString() },
                "state" => new() { State = new() },
                _ => new Response(),
            });
        });
        await _app.StartAsync();
    }

    public async ValueTask DisposeAsync() { await _app.StopAsync(); await _app.DisposeAsync(); _http.Dispose(); Directory.Delete(_dir, true); }

    private async Task<(HttpStatusCode Code, Response? Said)> Post(string path, Request r, string? key = null, string? origin = "", string? host = null, string type = "application/json")
    {
        using var q = new HttpRequestMessage(HttpMethod.Post, Here + path) { Content = new StringContent(JsonSerializer.Serialize(r, WireJson.Default.Request), Encoding.UTF8, type) };
        if (origin is not null) q.Headers.Add("Origin", origin.Length == 0 ? Here : origin);
        if (key is not null) q.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        if (host is not null) q.Headers.Host = host;
        using var a = await _http.SendAsync(q, TestContext.Current.CancellationToken);
        var body = await a.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (a.StatusCode, body.Length > 0 ? JsonSerializer.Deserialize(body, WireJson.Default.Response) : null);
    }

    private async Task<string> Key() => (await Post("/api/login", new() { Text = _access.NewCode(), Id = "test" })).Said!.Text!;

    [Fact]
    public async Task A_code_is_good_once_and_for_a_few_minutes()
    {
        var code = _access.NewCode();
        Assert.Equal(HttpStatusCode.OK, (await Post("/api/login", new() { Text = code.ToLowerInvariant() })).Code);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post("/api/login", new() { Text = code })).Code);
        code = _access.NewCode();
        _now += TimeSpan.FromMinutes(11);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post("/api/login", new() { Text = code })).Code);
    }

    [Fact]
    public async Task Only_a_digest_of_the_key_is_written_and_it_can_be_taken_away()
    {
        var key = await Key();
        Assert.DoesNotContain(key, File.ReadAllText(Path.Combine(_dir, "web.json")));
        Assert.Equal("", Assert.Single(_access.Devices()).Hash);
        Assert.Equal(HttpStatusCode.OK, (await Post("/api/do", new() { Command = "state" }, key)).Code);
        Assert.Equal(HttpStatusCode.OK, (await Post("/api/do", new() { Command = "web-revoke", Id = _access.Devices()[0].Id }, key)).Code);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post("/api/do", new() { Command = "state" }, key)).Code);
    }

    [Fact]
    public async Task A_browser_that_is_not_used_for_long_signs_in_again()
    {
        var key = await Key();
        _now += TimeSpan.FromDays(20);
        Assert.True(_access.Check(key));
        _now += TimeSpan.FromDays(20);
        Assert.True(_access.Check(key));
        _now += TimeSpan.FromDays(31);
        Assert.False(_access.Check(key));
    }

    [Fact]
    public void A_browser_that_came_by_a_way_that_ends_is_forgotten_soon()
    {
        var key = _access.Login(_access.NewCode(passing: true), "window")!;
        _now += TimeSpan.FromMinutes(40);
        Assert.True(_access.Check(key));
        _now += TimeSpan.FromMinutes(50);
        Assert.Empty(_access.Devices());
        Assert.False(_access.Check(key));
    }

    [Fact]
    public void A_browser_that_is_taken_away_does_not_come_back_with_a_code_that_it_asked_for_before()
    {
        _access.Login(_access.NewCode(), "one");
        var kept = _access.NewCode();
        Assert.Equal(1, _access.Revoke(_access.Devices()[0].Id));
        Assert.Null(_access.Login(kept, "again"));
    }

    [Fact]
    public async Task What_does_not_look_like_a_code_or_a_key_does_not_get_to_the_resident()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post("/api/login", new() { Text = "1234" })).Code);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post("/api/do", new() { Command = "state" }, new string('!', 43))).Code);
        lock (_asked) Assert.Empty(_asked);
    }

    [Theory, InlineData("view", true), InlineData("web-code", true), InlineData("courier-terminal", true), InlineData("state", false), InlineData("ask", false)]
    public void What_opens_the_computer_needs_to_know_who_asks(string command, bool needs) => Assert.Equal(needs, Hub.Opens(command));

    [Theory]
    [InlineData(null, 401), InlineData("", 401), InlineData("a-key-that-was-never-given-to-anybody", 401)]
    public async Task Nothing_is_done_without_a_key(string? key, int code)
    {
        Assert.Equal(code, (int)(await Post("/api/do", new() { Command = "open" }, key)).Code);
        lock (_asked) Assert.DoesNotContain(_asked, r => r.Command == "open");
    }

    [Theory]
    [InlineData("http://evil.example", null, 403)] // another page
    [InlineData("http://127.0.0.1:1", null, 403)] // another program of this computer
    [InlineData("null", null, 403)] // a page without an origin, as a file
    [InlineData(null, null, 403)] // not a browser
    [InlineData("http://evil.example", "evil.example", 421)] // a name that points to this computer
    [InlineData("http://evil.example", "127.0.0.1.evil.example", 421)]
    [InlineData("https://box.example.ts.net", "box.example.ts.net", 200)] // the proxy of the person
    public async Task Only_its_own_page_asks(string? origin, string? host, int code) => Assert.Equal(code, (int)(await Post("/api/do", new() { Command = "state" }, await Key(), origin, host)).Code);

    [Fact]
    public async Task What_is_not_json_is_refused() => Assert.Equal(HttpStatusCode.Forbidden, (await Post("/api/do", new() { Command = "state" }, await Key(), type: "text/plain")).Code);

    [Theory, InlineData("quit"), InlineData("web-login"), InlineData("web-check"), InlineData("web-start"), InlineData("question"), InlineData("reply"), InlineData("nothing")]
    public async Task Some_commands_are_not_of_the_panel(string command)
    {
        var key = await Key();
        lock (_asked) _asked.Clear();
        Assert.Equal(HttpStatusCode.BadRequest, (await Post("/api/do", new() { Command = command }, key)).Code);
        lock (_asked) Assert.DoesNotContain(_asked, r => r.Command == command && r.Text is null);
    }

    [Fact]
    public async Task It_does_not_say_to_be_an_agent()
    {
        await Post("/api/do", new() { Command = "close", Id = "x", FromAgent = "a", FromTerminal = "t" }, await Key());
        lock (_asked) { var r = _asked.Single(x => x.Command == "close"); Assert.Null(r.FromAgent); Assert.Null(r.FromTerminal); }
    }

    [Fact]
    public async Task The_pages_are_guarded()
    {
        using var a = await _http.GetAsync(Here + "/", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, a.StatusCode);
        var policy = string.Join(' ', a.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("default-src 'none'", policy);
        Assert.DoesNotContain("unsafe-inline", policy.Split(';').Single(p => p.Contains("script-src")));
        Assert.Equal("DENY", a.Headers.GetValues("X-Frame-Options").Single());
        foreach (var f in new[] { "/app.js", "/app.css", "/vendor/xterm.mjs", "/vendor/roboto.woff2", "/icon.png" }) Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync(Here + f, TestContext.Current.CancellationToken)).StatusCode);
        foreach (var f in new[] { "/../web.json", "/%2e%2e/web.json", "/appsettings.json", "/api/do" }) Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync(Here + f, TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public void It_listens_only_on_this_computer() => Assert.All(_app.Urls, u => Assert.StartsWith("http://127.0.0.1:", u));

    private async Task<ClientWebSocket> Socket(string path, string? origin)
    {
        var s = new ClientWebSocket();
        if (origin is not null) s.Options.SetRequestHeader("Origin", origin);
        await s.ConnectAsync(new($"ws://127.0.0.1:{_port}{path}"), TestContext.Current.CancellationToken);
        return s;
    }

    [Theory, InlineData("/ws"), InlineData("/ws/terminal")]
    public async Task A_socket_of_another_page_does_not_open(string path)
    {
        await Assert.ThrowsAsync<WebSocketException>(() => Socket(path, "http://evil.example"));
        await Assert.ThrowsAsync<WebSocketException>(() => Socket(path, null));
    }

    [Theory, InlineData("/ws", "{\"key\":\"wrong-wrong-wrong-wrong-wrong\"}"), InlineData("/ws/terminal", "{\"id\":\"x\"}"), InlineData("/ws/terminal", "[]")]
    public async Task A_socket_says_nothing_before_the_key(string path, string hello)
    {
        using var s = await Socket(path, Here);
        await s.SendAsync(Encoding.UTF8.GetBytes(hello), WebSocketMessageType.Text, true, TestContext.Current.CancellationToken);
        var r = await s.ReceiveAsync(new byte[1000], TestContext.Current.CancellationToken);
        Assert.Equal((WebSocketMessageType.Close, 4401), (r.MessageType, (int)s.CloseStatus!));
        lock (_asked) Assert.DoesNotContain(_asked, x => x.Command is "view" or "state");
    }

    [Fact]
    public async Task Who_does_not_say_who_it_is_does_not_keep_the_others_out()
    {
        var key = await Key();
        // More than the places for who waits, and none of them answers when it is closed.
        for (var round = 0; round < 2; round++)
        {
            var bad = await Task.WhenAll(Enumerable.Range(0, 40).Select(_ => Socket("/ws", Here)));
            await Task.WhenAll(bad.Select(s => s.SendAsync("{}"u8.ToArray(), WebSocketMessageType.Text, true, TestContext.Current.CancellationToken)));
            await Task.Delay(3000, TestContext.Current.CancellationToken);
            foreach (var s in bad) s.Dispose();
        }
        using var good = await Socket("/ws", Here);
        await good.SendAsync(Encoding.UTF8.GetBytes($$"""{"key":"{{key}}"}"""), WebSocketMessageType.Text, true, TestContext.Current.CancellationToken);
        Assert.Equal(WebSocketMessageType.Text, (await good.ReceiveAsync(new byte[64 * 1024], TestContext.Current.CancellationToken)).MessageType);
    }

    [Fact]
    public async Task A_page_sees_what_is_now()
    {
        using var s = await Socket("/ws", Here);
        await s.SendAsync(Encoding.UTF8.GetBytes($$"""{"key":"{{await Key()}}"}"""), WebSocketMessageType.Text, true, TestContext.Current.CancellationToken);
        var b = new byte[64 * 1024];
        var r = await s.ReceiveAsync(b, TestContext.Current.CancellationToken);
        using var j = JsonDocument.Parse(b.AsMemory(0, r.Count));
        Assert.True(j.RootElement.GetProperty("state").GetProperty("state").TryGetProperty("items", out _));
        Assert.True(j.RootElement.GetProperty("machine").GetProperty("cores").GetInt32() > 0);
    }

    // ---------------------------------------------------------------- what the courier keeps

    [Fact]
    public void The_files_of_the_courier_keep_what_is_not_changed_here()
    {
        var contacts = Path.Combine(_dir, "contacts.json");
        File.WriteAllText(contacts, """{"send_from":"1","conversations":{"shop":{"type":"group","number":"9","project":"shop","participants":[{"alias":"ana","number":"5","permission":"read"},{"alias":"me","role":"owner","number":"7"}]}}}""");
        File.WriteAllText(Path.Combine(_dir, "config.json"), """{"dailyLimit":5,"transcription":{"key":"secret"}}""");
        CourierFiles.Person(_dir, "shop", """{"person":"ana","permission":"execute"}""");
        CourierFiles.Person(_dir, "shop", """{"project":"store"}""");
        using var j = JsonDocument.Parse(File.ReadAllText(contacts));
        var shop = j.RootElement.GetProperty("conversations").GetProperty("shop");
        Assert.Equal(("execute", "5", "store", "1"), (shop.GetProperty("participants")[0].GetProperty("permission").GetString(), shop.GetProperty("participants")[0].GetProperty("number").GetString(), shop.GetProperty("project").GetString(), j.RootElement.GetProperty("send_from").GetString()));
        CourierFiles.Change(_dir, """{"dailyLimit":9}""");
        Assert.Contains("secret", File.ReadAllText(Path.Combine(_dir, "config.json")));
        Assert.DoesNotContain("secret", CourierFiles.Settings(_dir).ToJsonString());
        Assert.Throws<ArgumentException>(() => CourierFiles.Change(_dir, """{"transcription":1}"""));
        Assert.Throws<ArgumentException>(() => CourierFiles.Person(_dir, "shop", """{"person":"me","permission":"read"}"""));
        Assert.Throws<ArgumentException>(() => CourierFiles.Person(_dir, "shop", """{"person":"ana","permission":"owner"}"""));
        File.WriteAllText(contacts, "{ broken");
        Assert.Throws<InvalidOperationException>(() => CourierFiles.Person(_dir, "shop", """{"project":"x"}"""));
        Assert.Equal("{ broken", File.ReadAllText(contacts));
    }

    // ---------------------------------------------------------------- keys for a console of Windows

    [Theory]
    [InlineData("a", 'a', 65, 0), InlineData("A", 'A', 65, 16), InlineData("\r", '\r', 13, 0), InlineData("\x7f", '\b', 8, 0), InlineData("\x03", '\x03', 67, 8), InlineData("\e", '\e', 27, 0), InlineData("\e[A", '\0', 38, 0)]
    [InlineData("\eOB", '\0', 40, 0), InlineData("\e[1;5C", '\0', 39, 8), InlineData("\e[Z", '\t', 9, 16), InlineData("\e[3~", '\0', 46, 0), InlineData("\eb", 'b', 66, 2), InlineData("ç", 'ç', 0, 0)]
    public void A_key_of_a_terminal_is_a_key_of_the_console(string sent, char c, int key, int state) => Assert.Equal(new TerminalKey(c, (ushort)key, (uint)state), Assert.Single(new TerminalKeys().Read(Encoding.UTF8.GetBytes(sent))));

    [Fact]
    public void A_key_may_come_in_two_parts_and_what_is_not_known_is_not_typed()
    {
        var k = new TerminalKeys();
        Assert.Empty(k.Read("\e["u8));
        Assert.Equal(38, Assert.Single(k.Read("A"u8)).Key);
        Assert.Empty(k.Read([0xC3]));
        Assert.Equal('ç', Assert.Single(k.Read([0xA7])).Char);
        Assert.Empty(k.Read("\e[<64;10;5M\e[200~"u8));
    }

    [Theory, InlineData("box.example.ts.net", true), InlineData("a b", false), InlineData("", false), InlineData("-x", false), InlineData("a/b", false), InlineData("a:80", false)]
    public void The_name_of_a_proxy_is_only_a_name(string name, bool good) => Assert.Equal(good, Hub.IsHostName(name));
}
