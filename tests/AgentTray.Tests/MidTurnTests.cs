using Xunit;
using AgentTray.Core;

namespace AgentTray.Tests;

public sealed class MidTurnTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-tray-").FullName;
    private readonly Store _store;
    public MidTurnTests() => _store = new(_dir);
    public void Dispose() { for (var i = 0; ; i++) try { Directory.Delete(_dir, true); return; } catch (IOException) when (i < 20) { Thread.Sleep(100); } }

    private const string Rule = "───────────────────────────────────────────────────────────────";
    private const string Question = " Bash command\n   rm -r build\n Do you want to proceed?\n ❯ 1. Yes\n   2. No\n\n Esc to cancel · Tab to amend";

    /// <summary>The end of the screen of each CLI at work, as captured from the real ones, with {0} where the person types.</summary>
    private static readonly Dictionary<string, (string Screen, int Column)> Works = new()
    {
        ["claude"] = ("✽ Hullaballooing… (44s · ↓ 634 tokens)\n" + Rule + "\n❯ {0}\n" + Rule + "\n  ⏵⏵ bypass permissions on · 1 shell · esc to interrupt · ↓ …", 2),
        ["codex"] = ("• Working (12s • esc to interrupt)\n\n› {0}\n\n  GPT-6.2 Sol low · ~\\shop · Execute os pings", 2),
        ["opencode"] = ("     ⠦ Running command…\n  ┃\n  ┃  {0}\n  ┃\n  ┃  Build · deepseek\n  ╹▀▀▀▀▀▀▀▀▀▀▀▀▀▀\n   ⬝⬝⬝⬝⬝⬝⬝⬝ esc interrupt      ↓ 1 shell · 33.8K (3%)", 5),
        ["grok"] = ("   ⠹ Primeiro ping: 25 pacotes para l…   34s ⇣42.0k [↓][stop]\n  ╭──────────────────────────╮\n  │ ❯ {0}                    │\n  ╰──── Composer 2.5 ────────╯\n  Shift+Tab:mode", 6),
        ["qwen"] = ("  ⠹ (10s · esc to cancel)\n  ───────────────────────────\n  *   {0}\n  ───────── Modo YOLO ───────\n  ➜ shop · auto\n  Enter to steer · Ctrl+Q to queue", 4),
        ["agy"] = ("⣟ Running command... 6s\n────────────────────────────\n> {0}\n────────────────────────────\nesc to cancel                auto · Gemini Neon", 2),
    };

    private sealed class Terminal(string cli)
    {
        public string Box = "", Above = "";
        public string? Asks;
        public readonly List<string> Sent = [], Typed = [];
        public int Enters, Deaf;
        public Action<Terminal> OnType = _ => { };
        public string Screen() => Asks ?? (Sent.Count > 0 && cli == "grok" && Enters == 1 ? "   ▾ Queued 1\n     #1 [Agent Tray] hello [end]\n" : "") + (Above.Length == 0 ? Works[cli].Screen : Works[cli].Screen.Replace(Works[cli].Screen.Split('\n').First(x => x.Contains("{0}")), (cli == "opencode" ? "  ┃  " : "> ") + "start\n" + Above + (cli == "opencode" ? "  ┃  {0}" : "  {0}"))).Replace("{0}", Box) + (Sent.Count > 0 && cli == "grok" && Enters == 1 ? "\n  Enter:send now" : "");
        public (int, string, string)? Caret()
        {
            var lines = Screen().Split('\n');
            var y = Asks is not null ? Array.FindIndex(lines, l => l.Contains('❯')) : Array.FindIndex(lines, l => Above.Length > 0 ? l.Contains(Box) : l.Contains(Works[cli].Screen.Split('\n').First(x => x.Contains("{0}")).Replace("{0}", Box)));
            return (Asks is not null ? 3 : Works[cli].Column + Box.Length, lines[y - 1], lines[y]);
        }
        public Slipped Say(string line) => MidTurn.Say(cli, line, Screen, Caret, t =>
        {
            Typed.Add(t);
            OnType(this);
            if (Asks is null) Box += t.Replace("\u001b[200~", "").Replace("\u001b[201~", "");
        }, () => { Enters++; if (Deaf-- > 0) return; if (Box.Length > 0) Sent.Add(Box); Box = Above = ""; }, _ => { });
    }

    [Theory, InlineData("claude"), InlineData("codex"), InlineData("opencode"), InlineData("grok"), InlineData("qwen"), InlineData("agy")]
    public void Each_cli_gets_a_message_in_the_middle_of_a_turn(string cli)
    {
        var t = new Terminal(cli);
        Assert.Equal(Slipped.Sent, t.Say("[Agent Tray] hello [end]"));
        Assert.Equal(["[Agent Tray] hello [end]"], t.Sent);
        Assert.Equal(cli == "grok" ? 2 : 1, t.Enters); // grok keeps it for later unless told to send now
        Assert.Equal(cli != "grok", t.Typed[0].StartsWith("\u001b[200~"));

        // A long one makes the box taller than the part of the screen that says what the CLI does.
        var tall = new Terminal(cli);
        tall.OnType = x => x.Above = string.Concat(Enumerable.Repeat((cli == "opencode" ? "  ┃  " : "  ") + "more of the message\n", 20));
        Assert.Equal(Slipped.Sent, tall.Say("[Agent Tray] hello [end]"));

        var draft = new Terminal(cli) { Box = "what I was writing" };
        Assert.Equal(Slipped.NotNow, draft.Say("[Agent Tray] hello [end]"));
        Assert.Empty(draft.Typed);
        Assert.Equal(0, draft.Enters);
    }

    [Fact]
    public void Nothing_is_typed_in_a_question_and_no_enter_goes_to_one_that_opens_meanwhile()
    {
        foreach (var question in new[] { Question, Rule + "\n" + Question, Rule + "\n❯ 1. Opus\n  2. Sonnet\n Enter to confirm · Esc to cancel" })
        {
            var asks = new Terminal("claude") { Asks = "● Bash(rm)\n" + question };
            Assert.Equal(Slipped.NotNow, asks.Say("x [end]"));
            Assert.Empty(asks.Typed);
            var opens = new Terminal("claude") { OnType = t => t.Asks = "● Bash(rm)\n" + question };
            Assert.Equal(Slipped.Left, opens.Say("x [end]"));
            Assert.Equal(0, opens.Enters);
        }
        Assert.False(MidTurn.Free("claude", "", null));
    }

    [Fact]
    public void An_enter_that_was_ignored_goes_again_only_while_the_text_is_in_the_box()
    {
        var t = new Terminal("qwen") { Deaf = 1 };
        Assert.Equal(Slipped.Sent, t.Say("[Agent Tray] hello [end]"));
        Assert.Equal((2, 1), (t.Enters, t.Sent.Count));
        var never = new Terminal("qwen") { Deaf = 99 };
        Assert.Equal(Slipped.Left, never.Say("[Agent Tray] hello [end]"));
        Assert.InRange(never.Enters, 2, 4);

        // What the person left in line in Grok is not sent before its time.
        Assert.True(MidTurn.CanPush("   ▾ Queued 2\n     #1 [Agent Tray] The owner\n     #2 mine\n  Enter:send now  │"));
        Assert.False(MidTurn.CanPush("   ▾ Queued 2\n     #1 mine\n     #2 [Agent Tray] The owner\n  Enter:send now  │"));
        Assert.Equal("working", ScreenState.Read("agy", $"▸ [Agent Tray] The owner ... (alt+m to send immediately)\n{Rule}\n>\n{Rule}\n  Press up to edit queued messages  auto · Gemini Neon"));
        Assert.False(MidTurn.CanPush("   ▾ Queued 1\n     #1 [Agent Tray] The owner\n  Ctrl+;:queue"));
    }

    private LiveSession? _live = Now("working");
    private Slipped _how = Slipped.Sent;
    private readonly List<string> _slipped = [], _typed = [], _told = [];
    private static LiveSession Now(string status, bool ready = true) => new() { Cli = "claude", Folder = "/", Args = [], Status = status, Ready = ready };
    private Deliveries New(int step = 10) => new(_store)
    {
        Look = _ => _live, Open = _ => Task.CompletedTask, Type = (_, line) => { _typed.Add(line); _live = Now("working"); }, Slip = (_, line) => { _slipped.Add(line); return _how; },
        Send = (_, text, _) => { _told.Add(text); return Task.FromResult(true); }, Took = (_, _) => true, ReceivedAfter = () => TimeSpan.FromMinutes(1),
        Step = TimeSpan.FromMilliseconds(step), Silence = TimeSpan.FromMilliseconds(80),
    };
    private static QueuedMessage From(string id, string who = "phone/team") => new() { Id = id, Text = $"<{id}>", From = who, At = DateTimeOffset.Now };
    private static async Task Until(Func<bool> done) { for (var i = 0; i < 500 && !done(); i++) await Task.Delay(10); Assert.True(done()); }
    private static Task Some() => Task.Delay(120);

    [Fact]
    public async Task Who_writes_is_heard_while_the_terminal_works_and_a_task_still_waits()
    {
        var d = New(250); // the notice comes after ten steps: a slow computer takes a while to get to the answer, and the notice that it arrived would come first
        _live = Now("idle");
        d.Give("a1b2c3", "first task", "terminal:ffffff", "Boss", null);
        await Until(() => _typed.Count == 1); // and now it works on it
        d.Give("a1b2c3", "second task", "terminal:ffffff", "Boss", null);
        d.Add("a1b2c3", From("m1"));
        await Until(() => _slipped.Count == 1);
        Assert.Contains("<m1>", _slipped[0]);
        Assert.Contains("in the middle of something", _slipped[0]);
        Assert.EndsWith("[end]", _slipped[0]);
        Assert.DoesNotContain("task", _slipped[0]);
        await Until(() => _store.Trail.Last("team", 20).Any(x => x.What == "read"));
        await d.Reply(_slipped[0].Split(" reply ")[1][..6], "still at it");
        await Some();
        Assert.Equal(["still at it"], _told); // no notice before it
        Assert.Single(_typed);
        Assert.Single(_slipped);
        Assert.Equal("queued delivered read answered", string.Join(" ", _store.Trail.Last("team", 20).Where(s => s.Id == "m1").Select(s => s.What)));
    }

    [Fact]
    public async Task What_could_not_go_in_the_middle_goes_when_it_is_free()
    {
        var d = New();
        _how = Slipped.NotNow; // a draft in the box: it tries again
        d.Add("a1b2c3", From("m1"));
        await Until(() => _slipped.Count > 2);
        await Until(() => _told.Count == 1);
        Assert.Equal(Received.Busy, _told[0]);
        _how = Slipped.Left; // typed and not seen: not twice in the middle
        // Each try waits longer than the one before, so the next one is seen in the log and not by the clock.
        await Until(() => { try { return Store.ReadShared(_store.PathOf("agent-tray.log")).Contains("not seen in its box"); } catch (IOException) { return false; } });
        var n = _slipped.Count;
        await Some();
        Assert.Equal(n, _slipped.Count);
        Assert.Empty(_typed);
        _live = Now("idle");
        await Until(() => _typed.Count == 1);
        Assert.Contains("<m1>", _typed[0]);
        Assert.DoesNotContain("in the middle of something", _typed[0]);
    }

    [Fact]
    public async Task Nothing_goes_to_one_that_asks_or_is_held()
    {
        var d = New();
        _live = Now("waiting");
        d.Add("a1b2c3", From("m1"));
        await Some();
        _live = Now("working", false);
        await Some();
        Assert.Empty(_slipped);
        Assert.Empty(_typed);
    }

    [Fact]
    public void What_claude_read_in_the_middle_of_a_turn_counts_as_read_and_not_as_the_start_of_another_answer()
    {
        const string id = "3792b864-13d7-4ee0-a384-0d49539f3b7a";
        var folder = Directory.CreateDirectory(Path.Combine(_dir, ".claude", "projects", "shop")).FullName;
        var file = Path.Combine(folder, id + ".jsonl");
        var l = new LiveSession { Cli = "claude", Folder = "/", Args = [], SessionId = id };
        File.WriteAllText(file, """{"type":"queue-operation","operation":"enqueue","content":"use atray reply a1b2c3 now"}""" + "\n");
        Assert.False(new Answers(_dir).Took(l, " reply a1b2c3 ")); // in its line, and the model did not get it yet
        File.AppendAllText(file, """{"type":"attachment","isSidechain":false,"attachment":{"type":"queued_command","prompt":"use atray reply a1b2c3 now","commandMode":"prompt"}}""" + "\n");
        Assert.True(new Answers(_dir).Took(l, " reply a1b2c3 "));
    }
}
