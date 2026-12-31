using System.Text.Json;
using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

public sealed class RoomTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-tray-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { /* a program still closing */ } }

    private static (long, long)? Take(Room r, string json) { using var j = JsonDocument.Parse(json); return r.Take(j.RootElement); }
    private static string Asked(long tokens, string parent = "null") => """{"type":"assistant","parent_tool_use_id":<0>,"message":{"model":"m-5","usage":{"input_tokens":2,"cache_read_input_tokens":<1>,"cache_creation_input_tokens":1000,"output_tokens":9}}}""".Replace("<0>", $"{parent}").Replace("<1>", $"{tokens - 1002}");
    private static string Ended(long window) => """{"type":"result","result":"ok","modelUsage":{"small-1":{"contextWindow":1000},"m-5":{"contextWindow":<0>}}}""".Replace("<0>", $"{window}");
    private static string Summarized(long before, string trigger = "auto") => """{"type":"system","subtype":"compact_boundary","compact_metadata":{"trigger":"<0>","pre_tokens":<1>}}""".Replace("<0>", $"{trigger}").Replace("<1>", $"{before}");

    [Theory]
    [InlineData("--autocompact 100000 --verbose", "--verbose", 100000L)]
    [InlineData("--verbose --autocompact=150k", "--verbose", 150000L)]
    [InlineData("--autocompact 120000 --verbose --autocompact=100000", "--verbose", 100000L)]
    [InlineData("--autocompact 200000", "--autocompact 200000", null)]
    [InlineData("--autocompact 0.5m", "--autocompact 0.5m", null)]
    [InlineData("--autocompact=auto", "--autocompact=auto", null)]
    [InlineData("--add-dir 100000 --autocompact", "--add-dir 100000 --autocompact", null)]
    public void A_window_that_is_too_small_is_left_for_Claude_Code_to_choose(string given, string used, long? small)
    {
        Assert.Equal(used.Split(' '), Room.Enough(given.Split(' '), out var was));
        Assert.Equal(small, was);
    }

    [Fact]
    public void The_command_goes_without_the_small_window_and_the_activity_says_it_once()
    {
        if (Programs.Find("claude") is null) Assert.Skip("Claude Code is not installed.");
        var a = new Agent(new Store(Path.Combine(_dir, "data")), Agent.Create(_dir, new() { Name = "Helper", ExtraArgs = ["--autocompact", "100000"] }));
        Assert.DoesNotContain("--autocompact", a.Command("x", null, null).Args);
        Assert.DoesNotContain("100000", a.Command("x", null, null).Args);
        Assert.Single(a.Activity, e => e.Text == Room.Raised(100000));
        Assert.Equal("100000", a.Config.ExtraArgs[1]); // the file is of the owner
    }

    [Fact]
    public void The_start_of_a_new_conversation_is_measured_against_the_window_less_the_reserve()
    {
        (long, long)? Of(long tokens, long window, bool fresh = true, params string[] args)
        {
            var r = new Room(fresh, args, 0);
            Assert.Null(Take(r, Asked(90_000, "\"tool\""))); // of a helper
            Assert.Null(Take(r, Asked(tokens)));
            Assert.Null(Take(r, Asked(900_000))); // the work itself is not what comes with every request
            var said = Take(r, Ended(window));
            Assert.Null(Take(r, Ended(window)));
            return said;
        }
        Assert.Equal((45_000, 67_000), Of(45_000, 1_000_000, true, "--autocompact", "100000")); // what happened
        Assert.Null(Of(45_000, 1_000_000, true, "--autocompact=200000"));
        Assert.Equal((110_000, 167_000), Of(110_000, 200_000));
        Assert.Null(Of(110_000, 1_000_000));
        Assert.Equal((230_000, 367_000), Of(230_000, 1_000_000)); // the usual is less than the model has
        Assert.Null(Of(230_000, 1_000_000, true, "--autocompact", "900k"));
        Assert.Null(Of(110_000, 200_000, false));
    }

    [Fact]
    public void A_summary_that_leaves_no_room_is_seen_even_when_nobody_said_the_window()
    {
        var r = new Room(false, [], 0);
        Assert.Null(Take(r, Asked(67_000)));
        Assert.Null(Take(r, Summarized(67_000)));
        Assert.Equal((60_000, 67_000), Take(r, Asked(60_000)));
        Assert.Null(Take(r, Asked(61_000))); // only the first after it
        Take(r, Summarized(167_000));
        Assert.Null(Take(r, Asked(67_000)));
        Take(r, Summarized(60_000, "manual")); // asked for, it says nothing of the limit
        Assert.Null(Take(r, Asked(59_000)));
        Assert.Null(Take(r, """{"type":"system","subtype":"compact_boundary"}"""));
    }

    [Fact]
    public async Task The_owner_hears_it_once()
    {
        List<string> told = [], said = [];
        var folder = Agent.Create(_dir, new() { Name = "Helper" });
        var store = new Store(Path.Combine(_dir, "data"));
        Agent Make() => new(store, folder)
        {
            Tell = t => { lock (told) told.Add(t); }, Reply = (_, t, _) => { lock (said) said.Add(t); return Task.FromResult(true); },
            Fake = (prompt, _) => new("pwsh", ["-NoProfile", "-File", Path.Combine(AppContext.BaseDirectory, "fixtures", "fake-claude.ps1")], Cli.Line(prompt)) { Streams = true },
        };
        for (var i = 1; i <= 2; i++) // the second one is after a restart, in another conversation
        {
            var a = Make();
            a.Ask(new() { Id = $"{i}", Text = "heavy", From = $"phone/{i}", Reply = true, At = DateTimeOffset.Now });
            for (var n = 0; n < 1500 && (said.Count < i || a.Working); n++) await Task.Delay(20, TestContext.Current.CancellationToken);
            Assert.Equal(i, said.Count);
        }
        Assert.Equal(Room.Tight("Helper", 120_001, 167_000), Assert.Single(told));
        Assert.DoesNotContain(said, s => s.Contains("🧠"));
    }
}
