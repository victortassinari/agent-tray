using System.Text.Json;
using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

/// <summary>Nothing stays open for no reason, and nothing of the person is closed.</summary>
public sealed class LeftoverTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-tray-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static readonly DateTime Now = new(2027, 1, 2, 12, 0, 0, DateTimeKind.Utc);

    private static List<int> Orphans(params (int Pid, int Parent, string Exe, int MinutesAgo, string[] Args)[] all) =>
        [.. Leftovers.Orphans(all.ToDictionary(p => p.Pid, p => new ProcInfo(p.Pid, p.Parent, p.Exe)), pid => all.Where(p => p.Pid == pid).Select(p => new ProcDetails([.. p.Args], "", null, Now.AddMinutes(-p.MinutesAgo))).FirstOrDefault(), Now).Select(x => x.Pid)];

    private const string Temporary = @"--user-data-dir=C:\Temp\playwright_chromiumdev_profile-a1B2c3";

    [Fact]
    public void A_browser_whose_tool_ended_is_left_behind()
    {
        Assert.Equal([20], Orphans((20, 10, "chrome.exe", 30, [Temporary])));
        Assert.Equal([20], Orphans((20, 10, "headless_shell", 30, ["--user-data-dir=/tmp/puppeteer_dev_chrome_profile-x"])));
        Assert.Equal([20], Orphans((20, 10, "msedge.exe", 30, [@"--user-data-dir=C:\x\ms-playwright-mcp\mcp-chrome-1"])));
        Assert.Equal([20], Orphans((20, 10, "chrome.exe", 30, [Temporary]), (10, 1, "other.exe", 5, []))); // the number of its parent was given to another
        Assert.Equal([20], Orphans((20, 10, "chrome.exe", 30, [Temporary]), (21, 20, "chrome.exe", 30, ["--type=renderer", Temporary]))); // it ends its own helpers
    }

    [Fact]
    public void Whatever_is_in_use_or_of_the_person_is_not()
    {
        Assert.Empty(Orphans((20, 10, "chrome.exe", 30, [Temporary]), (10, 1, "node.exe", 31, [])));
        Assert.Empty(Orphans((20, 10, "chrome.exe", 2, [Temporary])));
        Assert.Empty(Orphans((20, 10, "chrome.exe", 300, [])));
        Assert.Empty(Orphans((20, 10, "chrome.exe", 300, ["--profile-directory=Default"])));
        Assert.Empty(Orphans((20, 10, "chrome.exe", 300, [@"--user-data-dir=C:\Users\me\AppData\Local\Google\Chrome\User Data"])));
        Assert.Empty(Orphans((20, 10, "chrome.exe", 300, [@"--user-data-dir=C:\Users\me\.real-browser\profiles\meta"])));
        Assert.Empty(Orphans((20, 10, "notes.exe", 300, [Temporary])));
    }

    [Fact]
    public void One_that_can_be_driven_says_by_which_port()
    {
        var profile = Path.Combine(_dir, "playwright_chromiumdev_profile-x");
        Directory.CreateDirectory(profile);
        List<int> Ports(string port) => [.. Leftovers.Orphans(new() { [5] = new(5, 4, "chrome.exe") }, _ => new([$"--user-data-dir={profile}", port], "", null, Now.AddHours(-1)), Now).Select(o => o.Port)];
        Assert.Equal([0], Ports("--remote-debugging-pipe"));
        Assert.Equal([9222], Ports("--remote-debugging-port=9222"));
        Assert.Empty(Ports("--remote-debugging-port=0")); // in doubt it stays
        File.WriteAllText(Path.Combine(profile, "DevToolsActivePort"), "51234\n/devtools/browser/x");
        Assert.Equal([51234], Ports("--remote-debugging-port=0"));
    }

    [Fact]
    public void Only_a_chrome_of_real_browser_counts_as_one()
    {
        var folder = Path.Combine(_dir, ".real-browser", "profiles");
        List<(string Profile, int Port, int Pid, DateTime Started)> Found(params string[] args) => Leftovers.Driven(new() { [5] = new(5, 1, "chrome.exe") }, _ => new([.. args], "", null, Now), folder);
        var mine = Path.Combine(folder, "meta");
        Assert.Equal(9333, Found($"--user-data-dir={mine}", "--remote-debugging-port=9333").Single().Port);
        Assert.Empty(Found($"--user-data-dir={mine}"));
        Assert.Empty(Found($"--user-data-dir={Path.Combine(_dir, "other")}", "--remote-debugging-port=9333"));
        Assert.Empty(Found("--remote-debugging-port=9333"));
        Assert.Empty(Found("--user-data-dir=meta", "--remote-debugging-port=9333"));
    }

    // ---------------------------------------------------------------- old questions

    private string Record(string name, params object[] lines)
    {
        var f = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllLines(f, lines.Select(l => l as string ?? JsonSerializer.Serialize(l)));
        return f;
    }

    private static object Said(string why, bool helper = false) => new { type = "assistant", isSidechain = helper, message = new { stop_reason = why, content = Array.Empty<object>() } };
    private static object User(string text, string? kind = null) => new { type = "user", origin = new { kind }, message = new { content = text } };
    private static readonly object Result = new { type = "user", message = new { content = new[] { new { type = "tool_result", content = "ok" } } } };
    private const string Task = "[Agent Tray] Task a1b2c3 from home: do it";

    [Fact]
    public void A_turn_is_over_only_with_its_last_answer()
    {
        Assert.True(Answers.TurnOver(Record("a", User(Task), Said("end_turn"), new { type = "system", subtype = "turn_duration" })));
        Assert.True(Answers.TurnOver(Record("b", User(Task), Said("tool_use"), User("[Request interrupted by user]"))));
        Assert.False(Answers.TurnOver(Record("c", User(Task), Said("tool_use"))));
        Assert.False(Answers.TurnOver(Record("d", User(Task), Said("tool_use"), Result)));
        Assert.False(Answers.TurnOver(Record("e", User(Task), Said("end_turn"), User(Task))));
        Assert.False(Answers.TurnOver(Record("f", User(Task), Said("end_turn"), "{\"type\":\"assi")));
        Assert.False(Answers.TurnOver(Record("g")));
        Assert.False(Answers.TurnOver(Record("i", User(Task), Said("tool_use"), new { type = "user", message = new { content = new[] { new { type = "tool_result", content = "[Request interrupted by user]" } } } })));
        Assert.False(Answers.TurnOver(Record("h", User(Task), Said("end_turn"), new { type = "attachment", attachment = new { type = "queued_command", prompt = Task } })));
    }

    [Fact]
    public void A_question_expires_only_when_nobody_waits_for_its_answer()
    {
        var start = DateTime.UtcNow.AddMinutes(-5);
        Assert.True(Answers.Settled(Record("a.jsonl", User(Task), Said("end_turn")), start));
        var middle = Record("b.jsonl", User(Task), Said("tool_use"));
        Assert.False(Answers.Settled(middle, start));
        Assert.False(Answers.Settled(Record("c.jsonl", User(Task), Said("end_turn"), User("<task-notification>"), Said("tool_use")), start)); // its task is over, and it went on by itself
    }

    [Fact]
    public void The_question_of_a_helper_does_not_expire()
    {
        var start = DateTime.UtcNow.AddMinutes(-5);
        var f = Record("s.jsonl", User(Task), Said("end_turn"));
        var helper = Record(Path.Combine("s", "subagents", "agent-1.jsonl"), Said("tool_use", true));
        Assert.False(Answers.Settled(f, start));
        File.SetLastWriteTimeUtc(helper, start.AddHours(-1)); // of another run of the program: it ended with it
        Assert.True(Answers.Settled(f, start));
        Record(Path.Combine("s", "subagents", "agent-1.jsonl"), Said("end_turn", true));
        Assert.True(Answers.Settled(f, start));
    }
}
