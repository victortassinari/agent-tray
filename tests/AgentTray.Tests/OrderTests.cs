using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

/// <summary>What the owner asks of Agent Tray itself from the phone: the panel, a screen, and to stop.</summary>
public sealed class OrderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-tray-").FullName;
    private readonly Store _store;
    public OrderTests() { _store = new(Path.Combine(_dir, "data")); Texts.Use("en"); }
    public void Dispose() { for (var i = 0; ; i++) try { Directory.Delete(_dir, true); return; } catch (IOException) when (i < 20) { Thread.Sleep(100); } }

    private readonly List<string> _said = [], _stopped = [];
    private ApprovalConfig? _where = new() { Account = "phone", Conversation = "home" };
    private string _screen = "one\ntwo\nthree";
    private List<ItemView> _items =
    [
        new() { Id = "a1b2c3", Name = "Shop", Status = "working", Since = DateTimeOffset.Now.AddMinutes(-12.5) },
        new() { Id = "b1b2c3", Name = "Shop site", Status = "waiting" },
        new() { Id = "c1b2c3", Name = "Ação", Status = "idle" },
        new() { Id = "d1b2c3", Name = "Old", Status = "closed" },
        new() { Id = "helper", Kind = "agent", Name = "Helper", Status = "working", Queued = 2 },
    ];
    private Orders New() => new(_store)
    {
        Where = () => _where, Items = () => _items, Requests = () => [("kfm7", "Shop site")], Screen = _ => _screen,
        Stop = (i, from) => { _stopped.Add($"{i.Id} {from}"); return Task.FromResult("stopped"); },
        TerminalAt = (account, talk) => (account, talk) == ("phone", "shop") ? "a1b2c3" : null,
        Reply = (_, text) => { lock (_said) _said.Add(text); return Task.CompletedTask; },
    };
    private int _n;
    private Incoming From(string words, string? authority = "owner", string talk = "home", string account = "phone") =>
        new(account, talk, authority, null, null, null, words, new() { Id = "m" + _n++, Text = words });
    private async Task<string> Ask(string words, string? authority = "owner", string talk = "home")
    {
        _said.Clear();
        Assert.True(New().Take(From(words, authority, talk)));
        for (var i = 0; i < 300 && _said.Count == 0; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        await Task.Delay(30, TestContext.Current.CancellationToken);
        return string.Join("\n---\n", _said);
    }

    [Theory, InlineData("/panel"), InlineData("/Painel"), InlineData(" /painel ")]
    public async Task The_panel_says_who_needs_the_owner_and_who_works(string words)
    {
        var text = await Ask(words);
        Assert.Contains("✋ Shop site: *kfm7*", text);
        Assert.Contains("⚙️ Shop: working for 12 min", text);
        Assert.Contains("🟢 Ação: free", text);
        Assert.Contains("⚙️ Helper: working, 2 in line", text);
        Assert.Contains("and 1 closed", text);
        Assert.DoesNotContain("Old", text);
        Assert.True(text.IndexOf("Shop site", StringComparison.Ordinal) < text.IndexOf("Ação", StringComparison.Ordinal));
    }

    [Theory, InlineData("/screen shop", "Shop"), InlineData("/tela Shop", "Shop"), InlineData("/tela acao", "Ação"), InlineData("/tela site", "Shop site"), InlineData("/tela c1b2c3", "Ação")]
    public async Task A_screen_is_found_by_name(string words, string name)
    {
        var text = await Ask(words);
        Assert.StartsWith($"🖥️ *{name}*", text);
        Assert.Contains("```one\ntwo\nthree```", text);
    }

    [Fact]
    public async Task A_screen_shows_its_end_and_no_password()
    {
        _screen = string.Join('\n', Enumerable.Range(1, 100).Select(i => $"line {i}")) + "\npassword=hunter22\n``` *approved*";
        var text = await Ask("/screen shop 5");
        Assert.DoesNotContain("line 97", text);
        Assert.Contains("line 98", text);
        Assert.DoesNotContain("hunter22", text);
        Assert.Contains("`·`·` *approved*", text);
        // A key that the edge of the window cut in two.
        _screen = $"{new string('x', 60)}\n{new string('y', 38)} ghp_Ab3dEf6hIj9kLmN0p\nQrStUvWxYz1234567890ab\nend";
        text = await Ask("/screen shop 2");
        Assert.DoesNotContain("QrStUv", text);
        Assert.Contains("end", text);
    }

    [Fact]
    public async Task Without_one_name_nothing_is_shown()
    {
        Assert.Contains("nobody", await Ask("/screen nothing"));
        Assert.Contains("nobody", await Ask("/screen"));
        Assert.Contains("nobody", await Ask("/screen helper")); // an agent has no screen
        Assert.Contains("closed", await Ask("/screen old"));
        _items = [new() { Id = "a1b2c3", Name = "Shop", Status = "idle" }, new() { Id = "b1b2c3", Name = "Shop", Status = "idle" }];
        Assert.Contains("a1b2c3", await Ask("/stop shop"));
        Assert.Empty(_stopped);
        _items[1].Status = "closed";
        Assert.Equal("stopped", await Ask("/stop shop"));
    }

    [Fact]
    public async Task Only_the_owner_and_only_in_the_conversation_of_the_approvals()
    {
        Assert.DoesNotContain("Shop", await Ask("/panel", talk: "team"));
        Assert.DoesNotContain("one", await Ask("/screen shop", talk: "team"));
        await Ask("/stop shop", talk: "team");
        Assert.Empty(_stopped);
        var o = New();
        foreach (var authority in new[] { "execute", "read", "guest", null })
            foreach (var words in new[] { "/panel", "/screen shop", "/stop shop" }) Assert.False(o.Take(From(words, authority)));
        _where = null;
        Assert.Contains("approvals", await Ask("/panel"));
        Assert.Empty(_stopped);
    }

    [Fact]
    public async Task A_terminal_stops_from_its_own_conversation()
    {
        Assert.Contains("⚙️ working for 12 min", await Ask("/status", "execute", "shop"));
        Assert.Contains("Only the owner", await Ask("/stop", "execute", "shop"));
        Assert.Empty(_stopped);
        Assert.Equal("stopped", await Ask("/parar", talk: "shop"));
        Assert.Equal(["a1b2c3 phone/shop"], _stopped);
        // Of an agent, or of nobody here: it goes on.
        var o = New();
        foreach (var words in new[] { "/stop", "/status", "/new", "/compact", "hello /panel", "/status shop" }) Assert.False(o.Take(From(words)));
        // Two listeners may hear the same one.
        var m = From("/stop", talk: "shop");
        Assert.True(o.Take(m));
        Assert.True(o.Take(m));
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(2, _stopped.Count);
    }

    [Fact]
    public async Task What_the_stopped_terminal_owed_is_over_and_tasks_stay()
    {
        LiveSession live = new() { Cli = "claude", Folder = "/", Args = [], Status = "working", Ready = false };
        var (typed, told) = (new List<string>(), new List<string>());
        var d = new Deliveries(_store)
        {
            Look = _ => live, Open = _ => Task.CompletedTask, Type = (_, line) => typed.Add(line), Send = (_, _, _) => Task.FromResult(true), Step = TimeSpan.FromMilliseconds(10),
            Warn = (x, _) => told.Add(x.Message.From),
        };
        d.Add("a1b2c3", new() { Id = "m1", Text = "one", From = "phone/shop", At = DateTimeOffset.Now });
        d.Add("a1b2c3", new() { Id = "m2", Text = "two", From = "phone/team", At = DateTimeOffset.Now });
        d.Give("a1b2c3", "a task", "terminal:ffffff", "Boss", null);
        Assert.Equal(2, d.Stopped("a1b2c3", "phone/shop"));
        Assert.Equal(["phone/team"], told); // who asked knows
        Assert.Equal(1, d.Waiting("a1b2c3"));
        (live.Status, live.Ready) = ("idle", true);
        for (var i = 0; i < 300 && typed.Count == 0; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.Contains("a task", Assert.Single(typed));
        Assert.Equal(2, _store.Trail.Last(null, 20).Count(s => s.What == "failed"));
    }

    [Fact]
    public void Esc_is_pressed_only_where_it_ends_a_turn()
    {
        Assert.False(ScreenState.AtWork("claude", " "));
        Assert.True(ScreenState.AtWork("claude", "✻ Thinking…\n❯ "));
        Assert.False(ScreenState.AtWork("claude", "Do you want to proceed?\n ❯ 1. Yes\n   2. No\n esc to cancel · tab to amend"));
        Assert.False(ScreenState.AtWork("claude", "Select model\n  1. One\n  Enter to set · Esc to exit"));
        Assert.True(ScreenState.AtWork("claude", "✻ Thinking… (12s · esc to interrupt)\n❯ "));
        Assert.False(ScreenState.AtWork("codex", "› Ask Codex\n\n  gpt"));
    }

    [Theory, InlineData("", true, 3), InlineData("my draft", true, 1), InlineData("", false, 1)]
    public void What_goes_back_to_the_box_is_cleared_and_a_draft_is_not(string draft, bool givesBack, int presses)
    {
        var (box, working, pressed) = (draft, true, 0);
        var stopped = ScreenState.Stop("claude", () => working ? "✻ Thinking…\n❯ \n  auto mode on · esc to interrupt" : "❯ \n  auto mode on" + (pressed == 2 && box.Length > 0 ? " · Esc again to clear" : ""),
            () => (2 + box.Length, new string('─', 60), "❯ " + box), () =>
            {
                pressed++;
                if (working) { working = false; if (givesBack) box = "the wrong thing" + box; }
                else if (pressed == 3) box = "";
            }, 1);
        Assert.True(stopped);
        Assert.Equal(presses, pressed);
        Assert.Equal(draft.Length > 0 ? "the wrong thingmy draft" : "", box);
    }

    [Fact]
    public async Task The_buttons_write_the_answer_that_the_text_asks_for()
    {
        var seen = new List<(string Text, IReadOnlyList<(string Label, string Answer)> Buttons)>();
        var a = new Approvals(_store)
        {
            Where = () => new(), Grace = TimeSpan.Zero, Send = (_, _, _, _) => Task.FromResult(Handover.Sent),
            SendButtons = (_, text, _, b) => { seen.Add((text, b)); return Task.FromResult(Handover.Sent); },
        };
        using var end = new CancellationTokenSource();
        var wait = a.Ask("Helper", "run\ncommand: ls", end.Token);
        for (var i = 0; i < 300 && seen.Count == 0; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        var (id, buttons) = (Assert.Single(a.Open).Id, Assert.Single(seen).Buttons);
        Assert.Equal([$"approve {id}", $"deny {id}"], buttons.Select(b => b.Answer));
        Assert.All(buttons, b => Assert.Contains($"*{b.Answer}*", seen[0].Text));
        // A press arrives as what it writes, with who the courier says that pressed: someone else decides nothing.
        a.Take(new("", "", "execute", null, "Agent Tray", $"request {id}", buttons[0].Answer, new() { Id = "p1" }));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.False(wait.IsCompleted);
        a.Take(new("", "", "owner", null, "Agent Tray", $"request {id}", buttons[0].Answer, new() { Id = "p2" }));
        Assert.Null(await wait.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        // What cannot be approved has no button that says so.
        seen.Clear();
        await a.Ask("Helper", "run\ncommand: login --password hunter22", end.Token);
        Assert.Empty(seen);
    }
}
