using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

public sealed class FullConversationTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-tray-").FullName;
    private readonly Store _store;
    private readonly List<string> _said = [], _warned = [];
    private readonly List<(string Prompt, string? Session)> _runs = [];
    public FullConversationTests() => _store = new Store(Path.Combine(_dir, "data"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { /* a program still closing */ } }

    private Agent Make(string? folder = null, bool serves = false) => new(_store, folder ?? Agent.Create(_dir, new() { Name = "Helper", Service = serves ? new() { Enabled = true } : null }))
    {
        Reply = (m, text, _) => { lock (_said) _said.Add($"{m.Id} {text}"); return Task.FromResult(true); },
        Warn = (m, text) => { lock (_warned) _warned.Add($"{m.Id} {text}"); },
        Fake = (prompt, session) =>
        {
            lock (_runs) _runs.Add((prompt, session));
            return new("pwsh", ["-NoProfile", "-File", Path.Combine(AppContext.BaseDirectory, "fixtures", "fake-claude.ps1")], Cli.Line(prompt)) { Streams = true };
        },
    };

    private static QueuedMessage From(string id, string text, bool reply = true) => new() { Id = id, Text = text, From = reply ? "phone/team" : "", Reply = reply, At = DateTimeOffset.Now };
    private static async Task Until(Func<bool> done) { for (var i = 0; i < 1500 && !done(); i++) await Task.Delay(20, TestContext.Current.CancellationToken); Assert.True(done()); }

    [Fact]
    public async Task A_full_conversation_starts_another_and_does_the_request_again()
    {
        var a = Make();
        a.Ask(From("1", "hello"));
        await Until(() => _said.Count == 1 && !a.Working);
        a.Ask(From("2", "fills up"));
        await Until(() => _said.Count == 2 && !a.Working);
        Assert.Equal(["fake", null], _runs.Skip(1).Select(r => r.Session)); // the full one is left behind
        Assert.StartsWith(Agent.Again, _runs[2].Prompt);
        Assert.StartsWith("2 answer to ", _said[1]);
        Assert.Equal($"2 {Notices.Renewed}", Assert.Single(_warned));
        Assert.DoesNotContain(_said, s => s.Contains("thrashing"));
        a.Ask(From("3", "bye"));
        await Until(() => _said.Count == 3 && !a.Working);
        Assert.Equal(("bye", "fake"), _runs[3]); // and it goes on from there
    }

    [Fact]
    public async Task It_does_it_again_only_once_and_the_next_message_starts_clean()
    {
        var a = Make();
        a.Ask(From("1", "always fills"));
        await Until(() => _said.Count == 1 && !a.Working);
        Assert.Equal(2, _runs.Count);
        Assert.Single(_warned);
        Assert.Equal($"1 ⚠️ {Failures.Plain("Prompt is too long")}", _said[0]);
        Assert.Equal(0, a.Queued);
        a.Ask(From("2", "hello"));
        await Until(() => _said.Count == 2 && !a.Working);
        Assert.Equal(("hello", null), _runs[2]);
    }

    [Fact]
    public async Task What_was_already_done_again_is_not_done_a_third_time_after_a_restart()
    {
        var before = Make();
        var m = From("1", "always fills");
        (m.Begun, m.Renewed) = (true, true); // as it is on disk when the computer stops in the middle of the second time
        before.Ask(m);
        await Until(() => _said.Count == 1 && !before.Working);
        Assert.StartsWith(Agent.Again, Assert.Single(_runs).Prompt);
        Assert.Empty(_warned);
    }

    [Fact]
    public async Task What_arrived_meanwhile_waits_and_is_not_counted_as_done_again()
    {
        var a = Make();
        a.Ask(From("1", "always fills"));
        a.Ask(From("2", "hello"));
        await Until(() => a.Queued == 0 && _said.Any(s => s.StartsWith("2 answer") || s.Contains("⚠️")) && !a.Working);
        Assert.InRange(_runs.Count, 2, 4);
        Assert.DoesNotContain(_said, s => s.Contains("thrashing"));
    }

    [Fact]
    public async Task Another_error_is_said_in_plain_words_and_keeps_the_conversation()
    {
        var a = Make();
        a.Ask(From("1", "breaks"));
        await Until(() => _said.Count == 1 && !a.Working);
        Assert.Single(_runs);
        Assert.Empty(_warned);
        Assert.Equal($"1 ⚠️ {Failures.Plain("something odd")}", _said[0]);
        Assert.DoesNotContain("odd", _said[0]);
        a.Ask(From("2", "hello"));
        await Until(() => _said.Count == 2 && !a.Working);
        Assert.Equal("fake", _runs[1].Session);
    }

    [Fact]
    public async Task A_request_from_the_computer_is_done_again_without_telling_any_conversation()
    {
        var a = Make();
        a.Ask(From("1", "fills up", reply: false));
        await Until(() => _runs.Count == 2 && a.Queued == 0 && !a.Working);
        Assert.Empty(_warned);
        Assert.Empty(_said);
    }

    [Fact]
    public async Task Other_people_get_the_answer_and_hear_nothing_of_a_new_conversation()
    {
        var a = Make(serves: true);
        a.Ask(From("1", "fills up"));
        await Until(() => _said.Count == 1 && !a.Working);
        Assert.StartsWith("1 answer to ", _said[0]);
        Assert.Empty(_warned);
    }

    [Theory]
    [InlineData("Autocompact is thrashing: the context refilled to the limit within 3 turns", true)]
    [InlineData("Prompt is too long · automatic compaction failed: x", true)]
    [InlineData("Input is too long for requested model.", true)]
    [InlineData("Request too large (max 32MB). Accumulated images", true)]
    [InlineData("An image in the conversation exceeds the dimension limit for many-image requests (3000px).", true)]
    [InlineData("Codex ran out of room in the model's context window. Start a new thread", true)]
    [InlineData("{\"code\":\"context_length_exceeded\"}", true)]
    [InlineData("API Error: Usage credits required for 1M context", false)]
    [InlineData("You've hit your limit · resets 3pm", false)]
    [InlineData("Stopped after 60 minutes.", false)]
    [InlineData(null, false)]
    public void Only_a_full_conversation_is_left_behind(string? error, bool full) => Assert.Equal(full, Failures.Full(error));

    [Theory, InlineData("Prompt is too long"), InlineData("You've hit your limit · resets 3pm"), InlineData("Please run /login"), InlineData("API Error: 529 Overloaded"), InlineData("exit code 3")]
    public void The_words_of_the_program_never_reach_the_conversation(string error) => Assert.DoesNotContain(error, Failures.Plain(error));

    [Fact]
    public void The_time_that_ran_out_is_said() => Assert.Contains("60", Failures.Plain(Failures.Late(60)));
}
