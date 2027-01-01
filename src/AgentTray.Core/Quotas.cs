using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>One limit of an account: how much of it was used, and when it starts again.</summary>
public sealed class LimitView
{
    /// <summary>The time it covers, like 5h or 7d.</summary>
    public string Window { get; set; } = "";
    /// <summary>The models it is for, or null when it is for all of them.</summary>
    public string? Scope { get; set; }
    /// <summary>From 0 to 100.</summary>
    public double Used { get; set; }
    public DateTimeOffset? ResetsAt { get; set; }
}

/// <summary>What is left of one account of a CLI.</summary>
public sealed class QuotaView
{
    public const string Ok = "ok", Full = "full", Login = "login", Unavailable = "unavailable", Unsupported = "unsupported";

    public string Cli { get; set; } = "";
    /// <summary>The name used here, or null for a CLI with one account.</summary>
    public string? Account { get; set; }
    /// <summary>The one used by what does not choose an account.</summary>
    public bool Active { get; set; }
    public string? Plan { get; set; }
    /// <summary>ok, full, login (the person has to sign in again), unavailable (it did not say; see Detail) or unsupported (the CLI has no way to say it).</summary>
    public string Status { get; set; } = Ok;
    public string? Detail { get; set; }
    /// <summary>How much can still be used, from 0 to 100: what the tightest limit leaves.</summary>
    public double? Free { get; set; }
    /// <summary>When an account that is full can be used again.</summary>
    public DateTimeOffset? BackAt { get; set; }
    public DateTimeOffset? LoginEndsAt { get; set; }
    /// <summary>When the numbers were read by who keeps them.</summary>
    public DateTimeOffset? ReadAt { get; set; }
    public List<LimitView> Limits { get; set; } = [];
}

/// <summary>Asks each CLI how much of its plan was used. Only what the CLI itself, or claude-swap, offers: no login is read here, and no model is called.</summary>
public static partial class Quotas
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    public static async Task<List<QuotaView>> Read()
    {
        var all = await Task.WhenAll(Cli.All.Where(c => c.Find() is not null).Select(c => Safe(c.Id, null, () => Of(c))));
        return [.. all.SelectMany(Sorted)];
    }

    /// <summary>The account to use next comes first.</summary>
    internal static IEnumerable<QuotaView> Sorted(IEnumerable<QuotaView> of) => of.OrderBy(q => q.Status switch { QuotaView.Ok => 0, QuotaView.Full => 1, _ => 2 }).ThenByDescending(q => q.Free).ThenBy(q => q.BackAt);

    private static async Task<List<QuotaView>> Safe(string cli, string? account, Func<Task<List<QuotaView>>> read)
    {
        try { return await read(); }
        catch (Exception e) when (e is IOException or Win32Exception or JsonException or InvalidOperationException or TimeoutException or KeyNotFoundException or FormatException or UnauthorizedAccessException)
        {
            return [new() { Cli = cli, Account = account, Status = QuotaView.Unavailable, Detail = e is JsonException or KeyNotFoundException or FormatException ? "its answer was not understood" : e.Message }];
        }
    }

    private static async Task<List<QuotaView>> Of(Cli cli)
    {
        switch (cli.Id)
        {
            case "claude":
                if (Programs.Find("cswap") is not { } swap) return [new() { Cli = cli.Id, Status = QuotaView.Unsupported, Detail = "it needs claude-swap" }];
                return Claude(await Ask(swap, "list", "--json"));
            case "codex":
            {
                var active = CodexAccounts.Of(null);
                var names = CodexAccounts.Names().Select(n => (string?)n).ToList();
                if (active is null) names.Insert(0, null);
                return [.. (await Task.WhenAll(names.Select(n => Safe(cli.Id, n, async () => [await Codex(cli, n)])))).SelectMany(x => x).Select(q => { q.Active = q.Account == active; return q; })];
            }
            case "agy": return [Antigravity(await Ask(cli.Find()!, "usage", "--json"))];
            case "grok": return [Grok(await Ask(cli.Find()!, "usage", "--json"))];
            default: return [new() { Cli = cli.Id, Status = QuotaView.Unsupported }];
        }
    }

    /// <summary>Fills in what follows from the limits.</summary>
    private static QuotaView Weighed(QuotaView q)
    {
        if (q.Status != QuotaView.Ok) return q;
        if (q.Limits.Count == 0) { (q.Status, q.Detail) = (QuotaView.Unavailable, q.Detail ?? "it gave no limits"); return q; }
        // A limit of one model does not stop the others. Without one for everything, there is room while some model has it.
        var pools = q.Limits.Any(l => l.Scope is null) ? [q.Limits.Where(l => l.Scope is null)] : q.Limits.GroupBy(l => l.Scope).Select(g => (IEnumerable<LimitView>)g).ToList();
        q.Free = pools.Max(p => Math.Max(0, 100 - p.Max(l => l.Used)));
        if (q.Free > 0) return q;
        q.Status = QuotaView.Full;
        // All that are full in a pool have to start again; the first pool to do it is enough.
        q.BackAt = pools.Select(p => p.Where(l => l.Used >= 100).ToList()).Select(p => p.Any(l => l.ResetsAt is null) ? null : p.Max(l => l.ResetsAt)).Min();
        return q;
    }

    // ---------------------------------------------------------------- what each one says

    internal static List<QuotaView> Claude(string json)
    {
        using var j = JsonDocument.Parse(json);
        return [.. j.RootElement.GetProperty("accounts").EnumerateArray().Select(a =>
        {
            var said = Text(a, "usageStatus");
            var q = new QuotaView
            {
                Cli = "claude", Account = Text(a, "alias") ?? Text(a, "email"), Active = a.TryGetProperty("active", out var on) && on.ValueKind == JsonValueKind.True, Plan = Get(a, "plan") is { } plan ? Text(plan, "label") : null,
                LoginEndsAt = When(a, "loginExpiresAt"), ReadAt = When(a, "usageFetchedAt"), Status = said == "ok" ? QuotaView.Ok : said == "relogin_required" ? QuotaView.Login : QuotaView.Unavailable,
                Detail = said is "ok" or "relogin_required" ? null : said?.Replace('_', ' '),
            };
            if (Get(a, "usage") is not { } usage) return Weighed(q);
            void Add(JsonElement? of, string window, string? scope = null) { if (of is { } l && Number(l, "pct") is { } used) q.Limits.Add(new() { Window = window, Scope = scope, Used = used, ResetsAt = When(l, "resetsAt") }); }
            Add(Get(usage, "fiveHour"), "5h");
            Add(Get(usage, "sevenDay"), "7d");
            if (usage.TryGetProperty("scoped", out var scoped) && scoped.ValueKind == JsonValueKind.Array) foreach (var s in scoped.EnumerateArray()) Add(s, "7d", Text(s, "name") ?? "?");
            return Weighed(q);
        })];
    }

    internal static QuotaView Antigravity(string json)
    {
        using var j = JsonDocument.Parse(json);
        var q = new QuotaView { Cli = "agy", ReadAt = DateTimeOffset.Now };
        // The same in words: "Gemini Models<tab>Weekly Limit Remaining<tab>94%<tab>date". A fraction of zero may be left out of the other.
        var words = (Text(j.RootElement, "response") ?? "").Split('\n').Select(l => l.Split('\t')).Where(l => l.Length >= 3).ToList();
        foreach (var g in j.RootElement.GetProperty("command").GetProperty("data").GetProperty("groups").EnumerateArray())
            foreach (var b in g.GetProperty("buckets").EnumerateArray())
            {
                var (group, name) = (Text(g, "name"), Text(b, "name"));
                var left = Number(b, "remaining_fraction") * 100 ?? (words.FirstOrDefault(l => l[0] == group && l[1] == name) is { } l && double.TryParse(l[2].TrimEnd('%'), System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : throw new FormatException());
                q.Limits.Add(new() { Scope = group?.Replace(" Models", "", StringComparison.OrdinalIgnoreCase), Window = Text(b, "window") is "weekly" ? "7d" : Text(b, "window") ?? name ?? "", Used = Math.Round(100 - left, 2), ResetsAt = When(b, "reset_time") });
            }
        q.Limits = [.. q.Limits.OrderBy(l => q.Limits.FindIndex(x => x.Scope == l.Scope)).ThenBy(l => l.Window != "5h")];
        return Weighed(q);
    }

    internal static QuotaView Grok(string json)
    {
        using var j = JsonDocument.Parse(json);
        var q = new QuotaView { Cli = "grok", Plan = Text(j.RootElement, "plan"), ReadAt = DateTimeOffset.Now };
        if (Number(j.RootElement, "usedPercent") is { } used)
            q.Limits.Add(new() { Window = Text(j.RootElement, "period") switch { "weekly" => "7d", "monthly" => "30d", "daily" => "24h", var p => p ?? "" }, Used = used, ResetsAt = When(j.RootElement, "resetsAt") });
        else q.Detail = Text(j.RootElement, "status") is { } s && s != "ok" ? s.Replace('_', ' ') : null;
        return Weighed(q);
    }

    /// <param name="account">The answer to account/read.</param>
    /// <param name="limits">The answer to account/rateLimits/read.</param>
    internal static QuotaView Codex(string? name, JsonElement account, JsonElement limits)
    {
        var q = new QuotaView { Cli = "codex", Account = name, ReadAt = DateTimeOffset.Now };
        var who = Get(account, "result") is { } r ? Get(r, "account") : null;
        if (Get(account, "result") is not null && who is null) { q.Status = QuotaView.Login; return q; }
        q.Plan = who is { } w ? Text(w, "planType") : null;
        if (Get(limits, "error") is { } error)
        {
            q.Detail = Text(error, "message") is { } m ? Agent.Short(m, 200) : "it did not say";
            q.Status = who is { } x && Text(x, "type") == "chatgpt" && SignIn().IsMatch(q.Detail) ? QuotaView.Login : QuotaView.Unavailable;
            return q;
        }
        var all = limits.GetProperty("result");
        var each = Get(all, "rateLimitsByLimitId") is { } by ? by.EnumerateObject().Select(p => p.Value).Where(v => v.ValueKind == JsonValueKind.Object).ToList() : Get(all, "rateLimits") is { } one ? [one] : [];
        foreach (var l in each)
            foreach (var part in new[] { "primary", "secondary" })
                if (Get(l, part) is { } w2 && Number(w2, "usedPercent") is { } used)
                    q.Limits.Add(new()
                    {
                        Scope = Text(l, "limitId") is null or "codex" ? null : Text(l, "limitName") ?? Text(l, "limitId"), Used = used, Window = Number(w2, "windowDurationMins") is { } m ? Span(TimeSpan.FromMinutes(m)) : "",
                        ResetsAt = Number(w2, "resetsAt") is { } at ? DateTimeOffset.FromUnixTimeSeconds((long)at) : null,
                    });
        return Weighed(q);
    }

    /// <summary>It has no command for this, but the program that its own windows talk to says it.</summary>
    private static async Task<QuotaView> Codex(Cli cli, string? name)
    {
        var start = Agent.StartInfo(new(cli.Find()!, ["app-server"], null), Path.GetTempPath());
        foreach (var (k, v) in CodexAccounts.Variables(name)) start.Environment[k] = v;
        using var p = Process.Start(start)!;
        using var limit = new CancellationTokenSource(Patience);
        _ = p.StandardError.ReadToEndAsync();
        try
        {
            async Task Say(string line) { await p.StandardInput.WriteAsync(line + "\n"); await p.StandardInput.FlushAsync(); }
            await Say("""{"id":1,"method":"initialize","params":{"clientInfo":{"name":"agent-tray","title":"Agent Tray","version":"1"}}}""");
            JsonElement? account = null, limits = null;
            while (account is null || limits is null)
            {
                var line = await p.StandardOutput.ReadLineAsync(limit.Token) ?? throw new IOException("it ended without an answer");
                if (line.Length == 0 || line[0] != '{') continue;
                using var j = JsonDocument.Parse(line);
                // What it asks or tells by itself also has a method.
                if (j.RootElement.TryGetProperty("method", out _) || Number(j.RootElement, "id") is not { } id) continue;
                if (id == 1)
                {
                    await Say("""{"method":"initialized"}""");
                    await Say("""{"id":2,"method":"account/read","params":{}}""");
                    await Say("""{"id":3,"method":"account/rateLimits/read"}""");
                }
                else if (id == 2) account = j.RootElement.Clone();
                else if (id == 3) limits = j.RootElement.Clone();
            }
            return Codex(name, account.Value, limits.Value);
        }
        catch (OperationCanceledException) { throw new TimeoutException("it did not answer in time"); }
        finally { End(p); }
    }

    private static async Task<string> Ask(string exe, params string[] args)
    {
        using var p = Process.Start(Agent.StartInfo(new(exe, [.. args], null), Path.GetTempPath()))!;
        p.StandardInput.Close();
        using var limit = new CancellationTokenSource(Patience);
        try
        {
            var errors = p.StandardError.ReadToEndAsync(limit.Token);
            var output = await p.StandardOutput.ReadToEndAsync(limit.Token);
            if (output.IndexOf('{') is var at and >= 0) return output[at..];
            var said = (await errors).Trim() is { Length: > 0 } e ? e : output.Trim();
            throw new InvalidOperationException(said.Length > 0 ? Agent.Short(said.ReplaceLineEndings(" "), 200) : "it gave no answer");
        }
        catch (OperationCanceledException) { throw new TimeoutException("it did not answer in time"); }
        finally { End(p); }
    }

    private static void End(Process p) { try { if (!p.HasExited) p.Kill(true); } catch (Exception e) when (e is InvalidOperationException or Win32Exception) { /* it ended by itself */ } }

    // ---------------------------------------------------------------- words

    /// <summary>A length of time in its two largest parts: 4d 6h, 21h 38m, 5h, 7d.</summary>
    public static string Span(TimeSpan t)
    {
        var m = (long)Math.Max(1, Math.Ceiling(t.TotalMinutes));
        string Two(long a, string x, long b, string y) => b == 0 ? $"{a}{x}" : $"{a}{x} {b}{y}";
        return m < 60 ? $"{m}m" : m < 24 * 60 ? Two(m / 60, "h", m % 60, "m") : Two(m / 1440, "d", m % 1440 / 60, "h");
    }

    /// <summary>A whole number that only says 100 when it is over.</summary>
    public static int Percent(double used) => (int)Math.Floor(Math.Clamp(used, 0, 100));

    private static JsonElement? Get(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;
    private static string? Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
    private static double? Number(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
    private static DateTimeOffset? When(JsonElement e, string name) => Text(e, name) is { } s && DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out var t) ? t : null;

    [GeneratedRegex(@"\bauth|sign.?in|log.?in|unauthorized|\b401\b|token", RegexOptions.IgnoreCase)] private static partial Regex SignIn();
}
