using System.Text.Json;
using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

/// <summary>What each CLI says about its quota. The answers have the shape of real ones, with invented data.</summary>
public sealed class QuotaTests
{
    private static JsonElement Json(string s) { using var j = JsonDocument.Parse(s); return j.RootElement.Clone(); }

    [Fact]
    public void Every_account_of_claude_swap_says_what_is_left_and_the_one_with_more_room_comes_first()
    {
        var all = Quotas.Sorted(Quotas.Claude("""
            {"accounts":[
              {"email":"a@example.com","alias":"old","active":false,"usageStatus":"relogin_required","usage":null,"lastGoodUsage":{"sevenDay":{"pct":5}}},
              {"email":"b@example.com","alias":"full","active":true,"usageStatus":"ok","plan":{"label":"Team"},"usage":{"sevenDay":{"pct":100.0,"resetsAt":"2027-01-02T14:00:00+00:00"},"scoped":[{"name":"Fable","pct":15.0,"resetsAt":"2027-01-02T14:00:00+00:00"}]}},
              {"email":"c@example.com","usageStatus":"ok","usage":{"fiveHour":{"pct":40.5,"resetsAt":"2027-01-01T20:00:00+00:00"},"sevenDay":{"pct":8.0,"resetsAt":"2027-01-02T09:00:00+00:00"}}},
              {"email":"d@example.com","alias":"fable","usageStatus":"ok","usage":{"fiveHour":{"pct":0.0},"sevenDay":{"pct":1.0},"scoped":[{"name":"Fable","pct":100.0}]}},
              {"email":"e@example.com","alias":"odd","usageStatus":"rate_limited","usage":null}]}
            """)).ToList();
        Assert.Equal(["fable", "c@example.com", "full"], all.Take(3).Select(q => q.Account));
        Assert.Equal([99, 59.5, 0], all.Take(3).Select(q => q.Free!.Value)); // a model without room does not stop the others
        Assert.Equal((QuotaView.Full, true, "Team"), (all[2].Status, all[2].Active, all[2].Plan));
        Assert.Equal(new DateTimeOffset(2027, 1, 2, 14, 0, 0, default), all[2].BackAt);
        Assert.Equal(QuotaView.Login, all.Single(q => q.Account == "old").Status);
        Assert.Empty(all.Single(q => q.Account == "old").Limits); // numbers of another time say nothing about now
        Assert.Equal((QuotaView.Unavailable, "rate limited"), (all.Single(q => q.Account == "odd").Status, all.Single(q => q.Account == "odd").Detail));
    }

    [Fact]
    public void Codex_says_it_by_its_app_server()
    {
        var account = Json("""{"id":2,"result":{"account":{"type":"chatgpt","email":"a@example.com","planType":"plus"}}}""");
        var q = Quotas.Codex("work", account, Json("""
            {"id":3,"result":{"rateLimits":{"limitId":"codex"},"rateLimitsByLimitId":{
              "codex":{"limitId":"codex","limitName":null,"primary":{"usedPercent":30,"windowDurationMins":300,"resetsAt":1798838511},"secondary":{"usedPercent":70,"windowDurationMins":10080,"resetsAt":1799376664}},
              "other":{"limitId":"other","limitName":"Small model","primary":{"usedPercent":100,"windowDurationMins":10080,"resetsAt":1799376664},"secondary":null}}}}
            """));
        Assert.Equal((QuotaView.Ok, 30d, "plus"), (q.Status, q.Free!.Value, q.Plan));
        Assert.Equal(["5h", "7d", "Small model 7d"], q.Limits.Select(l => $"{l.Scope} {l.Window}".Trim()));
        Assert.Equal(1798838511, q.Limits[0].ResetsAt!.Value.ToUnixTimeSeconds());

        Assert.Equal(QuotaView.Login, Quotas.Codex("x", Json("""{"id":2,"result":{"account":null,"requiresOpenaiAuth":true}}"""), Json("""{"id":3,"error":{"message":"codex account authentication required"}}""")).Status);
        Assert.Equal(QuotaView.Login, Quotas.Codex("x", account, Json("""{"id":3,"error":{"message":"Your access token could not be refreshed. Please log out and sign in again."}}""")).Status);
        // Paid by the use, it has no quota, and signing in again would not help.
        Assert.Equal(QuotaView.Unavailable, Quotas.Codex("x", Json("""{"id":2,"result":{"account":{"type":"apiKey"}}}"""), Json("""{"id":3,"error":{"message":"chatgpt authentication required to read rate limits"}}""")).Status);
    }

    [Fact]
    public void Antigravity_is_full_only_when_no_model_has_room()
    {
        string Said(string gemini, string others) => $$$$"""
            {"response":"Gemini Models\tWeekly Limit Remaining\t0%\t2027-01-04T22:35:09Z\n","command":{"data":{"groups":[
              {"name":"Gemini Models","buckets":[{"name":"Weekly Limit Remaining","window":"weekly"{{{{gemini}}}},"reset_time":"2027-01-04T22:35:09Z"},{"name":"Five Hour Limit Remaining","window":"5h","remaining_fraction":0.5}]},
              {"name":"Claude and GPT models","buckets":[{"name":"Weekly Limit Remaining","window":"weekly","remaining_fraction":{{{{others}}}},"reset_time":"2027-01-06T00:00:00Z"}]}]}}}
            """;
        var q = Quotas.Antigravity(Said(",\"remaining_fraction\":0.94", "1"));
        Assert.Equal(["Gemini 5h 50", "Gemini 7d 6", "Claude and GPT 7d 0"], q.Limits.Select(l => $"{l.Scope} {l.Window} {l.Used}"));
        Assert.Equal((QuotaView.Ok, 100d), (q.Status, q.Free!.Value));
        // Nothing left may come without the number: then it is in the words.
        q = Quotas.Antigravity(Said("", "0"));
        Assert.Equal((QuotaView.Full, new DateTimeOffset(2027, 1, 4, 22, 35, 9, default)), (q.Status, q.BackAt!.Value)); // the first one to come back
        Assert.Throws<FormatException>(() => Quotas.Antigravity(Said("", "0").Replace("\\t0%", ""))); // it is not guessed
    }

    [Fact]
    public void Grok_gives_one_limit()
    {
        var q = Quotas.Grok("""{"status":"ok","plan":"Plus","period":"weekly","usedPercent":3.55,"resetsAt":"2027-01-05T02:54:51Z","partialFailure":null}""");
        Assert.Equal(("7d", 3.55, "Plus"), (q.Limits.Single().Window, q.Limits[0].Used, q.Plan));
        Assert.Equal((QuotaView.Unavailable, "not signed in"), (Quotas.Grok("""{"status":"not_signed_in"}""").Status, Quotas.Grok("""{"status":"not_signed_in"}""").Detail));
    }

    [Theory, InlineData(5 * 60, "5h"), InlineData(7 * 24 * 60, "7d"), InlineData(4 * 1440 + 6 * 60 + 9, "4d 6h"), InlineData(21 * 60 + 38, "21h 38m"), InlineData(0, "1m")]
    public void Time_is_said_in_its_two_largest_parts(int minutes, string said) => Assert.Equal(said, Quotas.Span(TimeSpan.FromMinutes(minutes)));

    [Fact]
    public void Almost_all_is_not_all() => Assert.Equal((99, 100), (Quotas.Percent(99.9), Quotas.Percent(100)));
}
