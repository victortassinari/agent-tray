using System.Text.Json;
using System.Text.Json.Nodes;
using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

/// <summary>A question goes where the owner last spoke: a box at the screen, or in writing to the conversation.</summary>
public sealed class LastSpokeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-tray-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private const string Phone = "[Agent Tray] The owner of this computer connected the conversation \"home\" to this terminal and wants you to answer what arrives there. The message: {} [end]";
    private const string Task = "[Agent Tray] Task a1b2c3 from Victor, who works for the owner of this computer: \"do it\" [end]";
    private const string Restart = "[Agent Tray] The computer restarted while you had work going on (restart x). Go on from where you stopped. [end]";

    private static string Said(string text, string? origin = "human", string? flag = null)
    {
        var e = new JsonObject { ["type"] = "user", ["isSidechain"] = false, ["message"] = new JsonObject { ["role"] = "user", ["content"] = text } };
        if (origin is not null) e["origin"] = new JsonObject { ["kind"] = origin };
        if (flag is not null) e[flag] = true;
        return e.ToJsonString();
    }
    private static string Queued(string text, string mode = "prompt") =>
        new JsonObject { ["type"] = "attachment", ["attachment"] = new JsonObject { ["type"] = "queued_command", ["prompt"] = text, ["commandMode"] = mode } }.ToJsonString();
    private const string Tool = """{"type":"user","message":{"role":"user","content":[{"type":"tool_result","content":"[Agent Tray] Task a1b2c3 from x"}]}}""";
    private const string Answer = """{"type":"assistant","message":{"role":"assistant","content":[{"type":"text","text":"ok \"user\""}]}}""";

    private string Record(params string[] lines) { var f = Path.Combine(_dir, "c.jsonl"); File.WriteAllText(f, string.Join('\n', lines) + "\n"); return f; }

    [Fact]
    public void The_last_one_who_spoke_decides()
    {
        Assert.False(LastSpoke.In(Record(Said(Phone), Answer, Said("now here"), Answer, Tool)));
        Assert.True(LastSpoke.In(Record(Said("here"), Answer, Said(Phone), Answer, Tool)));
        Assert.True(LastSpoke.In(Record(Said("here"), Said(Task))));
        Assert.True(LastSpoke.In(Record(Said("here"), Answer, Queued(Phone), Answer))); // it arrived in the middle of the turn
        Assert.False(LastSpoke.In(Record(Said(Phone), Answer, Queued("typed here meanwhile"), Answer)));
        Assert.False(LastSpoke.In(Record(Said(Phone, null), Said("an older Claude Code", null))));
        Assert.False(LastSpoke.In(Record(Said(Phone), """{"type":"user","origin":{"kind":"human"},"message":{"content":[{"type":"image"}]}}""")));
    }

    [Fact]
    public void What_nobody_said_does_not_count()
    {
        foreach (var last in new[] { Said(Restart), Said("[Agent Tray: something of its own] x"), Said("a helper ended", "task-notification"), Said("<task-notification> x", null), Queued("<task-notification>", "task-notification"),
            Said("a skill", flag: "isMeta"), Said("a summary", flag: "isCompactSummary"), Said("of a helper", flag: "isSidechain"), Said("[Request interrupted by user]", null), Tool, "{ half" })
        {
            Assert.True(LastSpoke.In(Record(Said(Phone), last)), last);
            Assert.False(LastSpoke.In(Record(Said("here"), last)), last);
            Assert.Null(LastSpoke.In(Record(last)));
        }
        Assert.Null(LastSpoke.In(Record("")));
    }

    [Fact]
    public void It_is_read_from_the_end_whatever_the_size_of_the_lines()
    {
        var file = Record(Said("here"), Said(Phone + new string('é', 5000)), Answer, Tool);
        for (var block = 1; block < 40; block++) Assert.True(LastSpoke.In(file, block));
        Assert.True(LastSpoke.In(file, 4096));
    }

    [Fact]
    public void What_agent_tray_types_today_is_recognized()
    {
        var message = new QueuedMessage { Id = "a1b2c3", Text = "hi", From = "phone/home" };
        Assert.True(LastSpoke.Line(Said(Deliveries.Line(new Delivery { Id = "a1b2c3", Terminal = "t", Message = message }, "atray"))));
        Assert.True(LastSpoke.Line(Said(Deliveries.Line([new Delivery { Id = "a1b2c3", Terminal = "t", Message = message }, new Delivery { Id = "b1b2c3", Terminal = "t", Message = message }], "atray"))));
        Assert.True(LastSpoke.Line(Said(Deliveries.Line(new Delivery { Id = "a1b2c3", Terminal = "t", Message = message, By = "agent:x" }, "atray"))));
        Assert.False(LastSpoke.Line(Said(Deliveries.Line(new Delivery { Id = "a1b2c3", Terminal = "t", Message = message, By = "" }, "atray")))); // the owner, in the window
        Assert.Null(LastSpoke.Line(Said(Deliveries.Line(new Delivery { Id = "a1b2c3", Terminal = "t", Message = message, Note = true }, "atray"))));
    }

    [Fact]
    public void Claude_code_hears_no_only_when_it_is_certain()
    {
        string Ask(string file) => LastSpoke.Hook(new JsonObject { ["transcript_path"] = file, ["tool_name"] = "AskUserQuestion" }.ToJsonString());
        using (var no = JsonDocument.Parse(Ask(Record(Said(Phone)))))
        {
            var o = no.RootElement.GetProperty("hookSpecificOutput");
            Assert.Equal(("PreToolUse", "deny", LastSpoke.Reason), (o.GetProperty("hookEventName").GetString(), o.GetProperty("permissionDecision").GetString(), o.GetProperty("permissionDecisionReason").GetString()));
        }
        Assert.Equal("", Ask(Record(Said("here"))));
        Assert.Equal("", Ask(Path.Combine(_dir, "none.jsonl")));
        foreach (var x in new[] { "", "{", "[]", "{}" }) Assert.Equal("", LastSpoke.Hook(x));
    }
}
