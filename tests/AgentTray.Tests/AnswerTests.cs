using System.Diagnostics;
using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

/// <summary>What goes back to a conversation: once, in order, and without one that cannot go holding the others.</summary>
public sealed class AnswerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-tray-").FullName;
    private readonly Store _store;
    public AnswerTests() => _store = new(Path.Combine(_dir, "data"));
    public void Dispose()
    {
        // The state may still be on its way to the disk.
        for (var i = 0; ; i++) try { Directory.Delete(_dir, true); return; } catch (Exception e) when (e is IOException or UnauthorizedAccessException && i < 20) { Thread.Sleep(100); }
    }

    private static async Task Until(Func<bool> done) { for (var i = 0; i < 500 && !done(); i++) await Task.Delay(20, TestContext.Current.CancellationToken); Assert.True(done()); }
    private string Steps(string id) => string.Join(" ", _store.Trail.Last(id, 1).Select(s => s.What));

    // ---------------------------------------------------------------- what the courier will never take

    [Theory]
    [InlineData(4, "whatever a later courier says", true)]
    [InlineData(2, "REFUSED: the text seems to contain a secret or personal data (CPF).", true)]
    [InlineData(2, "REFUSED: a message without a signature only goes to the owner. Nothing was sent.", true)]
    [InlineData(2, "REFUSED: file x.png is busy. Nothing was sent.", false)] // a later courier: worth trying again
    [InlineData(2, "Unknown target. Existing ones: owner, team. Nothing was sent.", false)] // it may have just started
    [InlineData(2, "Text with 1700 characters; the maximum is 1500. Summarize it. Nothing was sent.", true)]
    [InlineData(2, "Empty text. Nothing was sent.", true)]
    [InlineData(2, "The message to answer is no longer kept, so its conversation is not known: say it in `to`. Nothing was sent.", true)]
    [InlineData(2, "The courier was stopped; I tried to start it and it did not answer in time. Nothing was sent or saved.", false)]
    [InlineData(2, "Exchange folder failure (OSError). Not sure whether the request entered the queue: Unknown target.", false)]
    [InlineData(2, "usage: courier.py [-h]\ncourier.py: error: unrecognized arguments: --now", false)]
    [InlineData(1, "NOT sent (failed): REFUSED", false)]
    [InlineData(-1, "The courier did not answer.", false)]
    public void Only_what_never_changes_by_itself_is_not_tried_again(int code, string error, bool never) => Assert.Equal(never, Courier.Hopeless(code, error));

    [Fact]
    public async Task Everything_that_is_asked_of_the_courier_knows_when_there_is_no_use_in_trying_again()
    {
        Assert.SkipUnless(HasPython(), "Python is not here.");
        var folder = Path.Combine(_dir, "courier");
        Directory.CreateDirectory(Path.Combine(folder, "client"));
        File.WriteAllText(Path.Combine(folder, "client", "courier.py"), """
            import os, sys
            with open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "plan.txt"), encoding="utf-8") as f:
                code, said = f.read().split("|", 1)
            sys.stderr.write(said)
            sys.exit(int(code))
            """);
        var c = new Courier(folder, _store);
        foreach (var plan in new[] { "4|Unknown target. Existing ones: team.", "2|The message to answer is no longer kept." })
        {
            File.WriteAllText(Path.Combine(folder, "client", "plan.txt"), plan);
            Assert.Contains(plan[2..], (await Assert.ThrowsAsync<CourierRefused>(() => c.Say("Helper", "helper", null, "m1", "hi", false))).Message);
            Assert.False(await c.Warn("m1", "hi"));
            await Assert.ThrowsAsync<CourierRefused>(() => c.Mark("read", ["m1"]));
            await Assert.ThrowsAsync<CourierRefused>(() => c.Notify("x", "team", null, "hi", false)); // it is not the text: another one has the same end
        }
        File.WriteAllText(Path.Combine(folder, "client", "plan.txt"), "4|REFUSED: it looks like a password");
        Assert.False(await c.Notify("x", "team", null, "hi", false));
        File.WriteAllText(Path.Combine(folder, "client", "plan.txt"), "2|Unknown target. Existing ones: team.");
        await Assert.ThrowsAsync<CourierUnknown>(() => c.Say("Helper", "helper", null, "m1", "hi", false));
        await Assert.ThrowsAsync<CourierUnknown>(() => c.Warn("m1", "hi"));
        await Assert.ThrowsAsync<CourierUnknown>(() => c.Notify("x", "team", null, "hi", false));
        File.WriteAllText(Path.Combine(folder, "client", "plan.txt"), "2|the courier is off");
        Assert.IsNotType<CourierRefused>(await Assert.ThrowsAnyAsync<InvalidOperationException>(() => c.Warn("m1", "hi")));
        Assert.IsNotType<CourierRefused>(await Assert.ThrowsAnyAsync<InvalidOperationException>(() => c.Notify("x", "team", null, "hi", false)));
    }

    [Theory, InlineData("2|unrecognized arguments: --button Yes=yes"), InlineData("4|Button 1 is not valid: write `Label=reply`. Nothing was sent.")]
    public async Task A_courier_that_does_not_take_the_buttons_gets_the_same_text_without_them(string plan)
    {
        Assert.SkipUnless(HasPython(), "Python is not here.");
        var folder = Path.Combine(_dir, "courier");
        Directory.CreateDirectory(Path.Combine(folder, "client"));
        File.WriteAllText(Path.Combine(folder, "client", "plan.txt"), plan);
        File.WriteAllText(Path.Combine(folder, "client", "courier.py"), """
            import os, sys
            here = os.path.dirname(os.path.abspath(__file__))
            with open(os.path.join(here, "calls.txt"), "a", encoding="utf-8") as f:
                f.write(" ".join(sys.argv[1:]) + "\n")
            if "--button" in sys.argv:
                with open(os.path.join(here, "plan.txt"), encoding="utf-8") as f:
                    code, said = f.read().split("|", 1)
                sys.stderr.write(said)
                sys.exit(int(code))
            """);
        Assert.Equal(Handover.Sent, await new Courier(folder, _store).Hand("request kfm7", "home", null, "May it?", false, [("Yes", "approve kfm7"), ("No", "deny kfm7")]));
        var calls = File.ReadAllLines(Path.Combine(folder, "client", "calls.txt"));
        Assert.Equal(2, calls.Length);
        Assert.Contains("--button Yes=approve kfm7 --button No=deny kfm7 -- May it?", calls[0]);
        Assert.EndsWith("notify --to home -- May it?", calls[1]);
    }

    [Fact]
    public async Task A_conversation_that_no_longer_exists_is_tried_once_and_stays_in_the_record()
    {
        var (answers, notices, said) = (0, 0, new List<string>());
        var n = new Notices(_store) { Retry = TimeSpan.FromMilliseconds(10), Send = (_, _) => { notices++; return Task.FromResult(false); } };
        var a = new Agent(_store, Agent.Create(_dir, new() { Name = "Helper", Enabled = false }))
        {
            RetryAfter = TimeSpan.FromMilliseconds(10), Warn = (m, text) => n.Add(m.Id, m.From, text, anyway: true),
            Reply = (m, text, _) => { if (m.From == "phone/gone") { answers++; throw new CourierRefused("Unknown target."); } lock (said) said.Add(text); return Task.FromResult(true); },
        };
        a.Say(new() { Id = "m1", From = "phone/gone", Reply = true }, "nobody hears this");
        a.Say(new() { Id = "m2", From = "phone/team", Reply = true }, "hi");
        await Until(() => said.Count == 1 && Steps("m1") == "failed untold");
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal((1, 1), (answers, notices));
        Assert.Contains(a.Activity, x => x.Kind == "error" && x.Text.Contains("Unknown target"));
    }

    [Fact]
    public async Task A_mark_and_a_report_that_will_never_go_are_not_insisted_on()
    {
        var marks = 0;
        var m = new Marks((_, _) => { marks++; throw new CourierRefused("no such message"); }, _store);
        m.Put(Marks.Read, ["1781103691000-0123456789abcdef"]);
        await Until(() => File.Exists(_store.PathOf("agent-tray.log")) && Store.ReadShared(_store.PathOf("agent-tray.log")).Contains("no such message")); // at once, and not after its three times
        Assert.Equal(1, marks);

        var tried = new List<string>();
        Assert.False(await Hub.Inform(t => { tried.Add(t); throw new CourierRefused("Unknown target."); }, "long", "brief", _store, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5), TestContext.Current.CancellationToken));
        Assert.Equal(["long", "brief"], tried);
    }

    // ---------------------------------------------------------------- the answers of an agent

    private static QueuedMessage To(string id, string who) => new() { Id = id, From = who, Reply = true };

    [Fact]
    public async Task A_conversation_that_cannot_be_reached_now_does_not_hold_the_others_and_keeps_its_order()
    {
        var (said, off) = (new List<string>(), true);
        var a = new Agent(_store, Agent.Create(_dir, new() { Name = "Helper", Enabled = false }))
        {
            RetryAfter = TimeSpan.FromMilliseconds(20),
            Reply = (m, text, _) => { if (off && m.From == "phone/ana") throw new InvalidOperationException("off"); lock (said) said.Add($"{m.From} {text}"); return Task.FromResult(true); },
        };
        a.Say(To("m1", "phone/ana"), "one");
        a.Say(To("m2", "phone/ana"), "two");
        a.Say(To("m3", "phone/team"), "three");
        a.Say(To("m4", "phone/team"), "four");
        await Until(() => said.Count == 2);
        Assert.Equal(["phone/team three", "phone/team four"], said);
        off = false;
        await Until(() => said.Count == 4);
        Assert.Equal(["phone/ana one", "phone/ana two"], said[2..]);
        await Until(() => Steps("m2") == "answered");
        Assert.Empty(Store.Read(_store.PathOf("agents", "helper", "state.json"), FileJson.Default.AgentState).Answers);
        a.Say(To("m5", "phone/ana"), "five"); // its line ended, and begins again
        await Until(() => said.Count == 5);
    }

    [Fact]
    public async Task Only_a_few_answers_leave_at_the_same_time()
    {
        var (now, most, ended, gate, count) = (0, 0, 0, new TaskCompletionSource(), new Lock());
        var a = new Agent(_store, Agent.Create(_dir, new() { Name = "Helper", Enabled = false }))
        {
            Reply = async (_, _, _) =>
            {
                lock (count) most = Math.Max(most, ++now);
                await gate.Task;
                lock (count) { now--; ended++; }
                return true;
            },
        };
        for (var i = 0; i < 10; i++) a.Say(To($"m{i}", $"phone/p{i}"), "hi");
        await Until(() => now == Agent.Senders);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(Agent.Senders, most);
        gate.SetResult();
        await Until(() => ended == 10);
        Assert.Equal(Agent.Senders, most);
    }

    [Fact]
    public async Task What_is_asked_at_the_computer_does_not_enter_a_run_that_answers_the_conversation()
    {
        var (said, asked) = (new List<string>(), new List<string>());
        var a = new Agent(_store, Agent.Create(_dir, new() { Name = "Helper" }))
        {
            Reply = (_, text, _) => { lock (said) said.Add(text); return Task.FromResult(true); },
            Fake = (prompt, _) => new("pwsh", ["-NoProfile", "-File", Path.Combine(AppContext.BaseDirectory, "fixtures", "fake-claude.ps1")], Cli.Line(prompt)) { Streams = true },
        };
        a.Ask(new() { Id = "1", Text = "a long step", Reply = true, At = DateTimeOffset.Now }); // it only goes on when something else is handed to it
        for (var i = 0; i < 1500 && a.Doing != "Bash"; i++) await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.Equal("Bash", a.Doing);
        a.Ask(new() { Id = "2", Text = "private", At = DateTimeOffset.Now });
        Assert.DoesNotContain(a.Activity, x => x.Kind == "in" && x.Text == "private"); // what is handed is written there before this returns
        Assert.Equal(2, a.Queued);
        a.Quit();
        await Until(() => !a.Working);
        Assert.Empty(said);

        var after = new Agent(_store, a.Folder) { Reply = (_, text, _) => { lock (said) said.Add(text); return Task.FromResult(true); }, Pretend = p => { lock (asked) asked.Add(p); return Task.FromResult($"answer {asked.Count}"); } };
        after.Wake();
        await Until(() => after.Queued == 0 && said.Count == 1);
        Assert.Equal(2, asked.Count);
        Assert.EndsWith("private", asked[1]);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(["answer 1"], said); // the other one stays at the computer
    }

    // ---------------------------------------------------------------- the answers of a terminal

    private static LiveSession Now(string status) => new() { Cli = "claude", Folder = "/", Args = [], Status = status, Ready = true };
    private LiveSession? _live = Now("idle");
    private readonly List<string> _typed = [], _sent = [], _warned = [];
    private Deliveries Terminal(Func<Delivery, string, Task<bool>>? send = null, Func<TimeSpan>? after = null) => new(_store)
    {
        Look = _ => _live, Open = _ => Task.CompletedTask, Type = (_, line) => { lock (_typed) _typed.Add(line); _live = Now("working"); }, Took = (_, _) => true, Warn = (d, text) => { lock (_warned) _warned.Add($"{d.Message.Id} {text}"); },
        Send = async (d, text, _) => { if (send is not null && !await send(d, text)) return false; lock (_sent) _sent.Add(text); return true; },
        ReceivedAfter = after ?? (() => TimeSpan.Zero), Step = TimeSpan.FromMilliseconds(10), Silence = TimeSpan.FromMilliseconds(80), Patience = TimeSpan.FromMilliseconds(150),
    };
    private static QueuedMessage From(string id, string who = "phone/team") => new() { Id = id, Text = $"<{id}>", From = who, At = DateTimeOffset.Now };
    private static string IdIn(string line) => line.Split(" reply ")[1][..6];
    private List<Delivery> OnDisk => Store.Read(_store.PathOf("deliveries.json"), FileJson.Default.DeliveryState).Items;

    [Fact]
    public async Task While_an_answer_leaves_it_is_still_owed_on_disk_and_the_terminal_is_left_in_peace()
    {
        var gate = new TaskCompletionSource<bool>();
        var d = Terminal((_, _) => gate.Task);
        d.Add("a1b2c3", From("m1"));
        await Until(() => Steps("m1").EndsWith("read"));
        var reply = d.Reply(IdIn(_typed[0]), "the answer");
        _live = Now("idle"); // it ended its turn, and the courier takes long
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Single(_typed); // no reminder
        Assert.Empty(_warned);
        Assert.True(Assert.Single(OnDisk).Owed); // a fall now does not forget it

        // The same disk after that fall: it is reminded.
        var (typed, fell) = (new List<string>(), new Store(Path.Combine(_dir, "fell")));
        File.Copy(_store.PathOf("deliveries.json"), fell.PathOf("deliveries.json"));
        var free = (LiveSession?)Now("idle");
        var after = new Deliveries(fell)
        {
            Look = _ => free, Open = _ => Task.CompletedTask, Type = (_, line) => { typed.Add(line); free = Now("working"); }, Took = (_, _) => true, Send = (_, _, _) => Task.FromResult(true),
            Step = TimeSpan.FromMilliseconds(10), Silence = TimeSpan.FromMilliseconds(80),
        };
        after.Wake();
        await Until(() => typed.Count == 1);
        Assert.Contains("still has no answer", typed[0]);
        await after.Reply(IdIn(typed[0]), "the answer");

        gate.SetResult(true);
        await reply;
        Assert.False(Assert.Single(OnDisk).Owed);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Single(_typed);
        Assert.Equal("queued delivered read answered", Steps("m1"));
    }

    [Fact]
    public async Task The_same_long_answer_again_sends_only_the_parts_that_did_not_go()
    {
        var off = true;
        Task<bool> Send(Delivery _, string text) => off && text[0] == 'b' ? throw new InvalidOperationException("the courier is off") : Task.FromResult(true);
        var d = Terminal(Send);
        d.Add("a1b2c3", From("m1"));
        await Until(() => Steps("m1").EndsWith("read")); // and nothing else is written until the answer
        var (id, a, b, c) = (IdIn(_typed[0]), new string('a', 1200), new string('b', 1200), new string('c', 1200));
        await Assert.ThrowsAsync<InvalidOperationException>(() => d.Reply(id, $"{a}\n\n{b}\n\n{c}"));
        Assert.Equal([a], _sent);
        Assert.True(Assert.Single(OnDisk).Owed);
        await Assert.ThrowsAsync<InvalidOperationException>(() => d.Reply(id, $"{a}\n\n{b}\n\n{c}")); // still off
        Assert.Equal([a], _sent);
        off = false;
        // Also by another start of the program.
        var after = Terminal(Send);
        await after.Reply(id, $"{a}\n\n{b}\n\n{c}\n");
        Assert.Equal([a, b, c], _sent);
        await after.Reply(id, $"{a}\n\n{b}\n\n{c}"); // all of it had gone: asked again, it goes again
        Assert.Equal([a, b, c, a, b, c], _sent);
    }

    [Fact]
    public async Task Another_answer_after_a_part_starts_over()
    {
        var off = true;
        var d = Terminal((_, text) => off && text[0] == 'b' ? throw new InvalidOperationException("the courier is off") : Task.FromResult(true));
        d.Add("a1b2c3", From("m1"));
        await Until(() => Steps("m1").EndsWith("read")); // and nothing else is written until the answer
        var (id, a, b, c) = (IdIn(_typed[0]), new string('a', 1200), new string('b', 1200), new string('c', 1200));
        await Assert.ThrowsAsync<InvalidOperationException>(() => d.Reply(id, $"{a}\n\n{b}"));
        off = false;
        await d.Reply(id, $"{a}\n\n{c}");
        Assert.Equal([a, a, c], _sent);
        var kept = Assert.Single(OnDisk);
        Assert.Equal((false, 0), (kept.Owed, kept.Parts));
        Assert.Null(kept.Partly);
    }

    [Fact]
    public async Task An_answer_that_the_courier_only_has_does_not_pass_for_one_that_went_out()
    {
        var off = false;
        var d = Terminal((x, text) =>
        {
            if (text[0] == 'a') x.Held = true;
            return off && text[0] == 'b' ? throw new InvalidOperationException("the courier is off") : Task.FromResult(true);
        });
        async Task<string> Ask(string id) { var n = _typed.Count; _live = Now("idle"); d.Add("a1b2c3", From(id)); await Until(() => _typed.Count == n + 1); return IdIn(_typed[^1]); }
        Assert.Contains("Do not send it again", await d.Reply(await Ask("m1"), "a word"));
        Assert.Null(await d.Reply(await Ask("m2"), "in other words"));
        var (three, a, b) = (await Ask("m3"), new string('a', 1200), new string('b', 1200));
        off = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => d.Reply(three, $"{a}\n\n{b}"));
        off = false;
        Assert.NotNull(await d.Reply(three, $"{a}\n\n{b}")); // the first part, from the time before
        Assert.Null(await d.Reply(three, "[silent]"));
        Assert.Equal(["accepted", "answered", "accepted"], new[] { "m1", "m2", "m3" }.Select(x => _store.Trail.Last(x, 1)[^1].What));

        var agent = new Agent(_store, Agent.Create(_dir, new() { Name = "Helper", Enabled = false })) { Reply = (m, text, _) => { if (text == "later") m.Held = true; return Task.FromResult(true); } };
        var to = To("m4", "phone/team");
        agent.Say(to, "later");
        await Until(() => Steps("m4") == "accepted");
        agent.Say(to, "now");
        await Until(() => Steps("m4") == "accepted answered");
    }

    [Fact]
    public async Task The_courier_says_when_it_only_has_the_message()
    {
        Assert.SkipUnless(HasPython(), "Python is not here.");
        var folder = Path.Combine(_dir, "courier");
        Directory.CreateDirectory(Path.Combine(folder, "client"));
        foreach (var code in new[] { 0, 3 })
        {
            File.WriteAllText(Path.Combine(folder, "client", "courier.py"), $"import sys\nsys.exit({code})\n");
            var held = false;
            Assert.True(await new Courier(folder, _store).Say("Helper", "helper", null, "m1", "hi", false, () => held = true));
            Assert.Equal(code == 3, held);
        }
    }

    [Fact]
    public async Task A_target_that_the_courier_does_not_know_yet_is_tried_for_some_minutes_and_no_more()
    {
        Agent Make(string name, TimeSpan patience, Func<bool> known) => new(_store, Agent.Create(_dir, new() { Name = name, Enabled = false }))
        {
            RetryAfter = TimeSpan.FromMilliseconds(10), UnknownFor = patience, Reply = (_, _, _) => known() ? Task.FromResult(true) : throw new CourierUnknown("Unknown target."),
        };
        var tries = 0;
        Make("Early", TimeSpan.FromMinutes(5), () => ++tries == 3).Say(To("m1", "phone/team"), "hi"); // the courier had just started
        await Until(() => Steps("m1") == "answered");
        Make("Late", TimeSpan.FromMilliseconds(50), () => false).Say(To("m2", "phone/team"), "hi");
        await Until(() => Steps("m2") == "failed");

        var n = new Notices(_store) { Retry = TimeSpan.FromMilliseconds(10), UnknownFor = TimeSpan.FromMilliseconds(50), Send = (_, _) => throw new CourierUnknown("Unknown target.") };
        n.Add("m3", "phone/team", "one");
        await Until(() => Steps("m3") == "untold");

        var texts = new List<string>();
        Assert.False(await Hub.Inform(t => { texts.Add(t); throw new CourierUnknown("Unknown target."); }, "long", "brief", _store, TimeSpan.FromMinutes(5), TimeSpan.FromMilliseconds(10), TestContext.Current.CancellationToken, TimeSpan.FromMilliseconds(50)));
        Assert.True(texts.Count(t => t == "long") > 1);
        Assert.Equal("brief", Assert.Single(texts, t => t == "brief"));
    }

    [Fact]
    public async Task A_notice_that_takes_long_does_not_hold_the_other_terminals_and_is_not_said_twice()
    {
        var (gate, asked, typed) = (new TaskCompletionSource<bool>(), new List<string>(), new List<string>());
        LiveSession? busy = Now("working"), free = null;
        var d = new Deliveries(_store)
        {
            Look = t => t == "aaaaaa" ? busy : free, Open = _ => Task.CompletedTask, Type = (_, line) => { lock (typed) typed.Add(line); free = Now("working"); }, Took = (_, _) => true,
            Send = (_, text, _) => { lock (asked) asked.Add(text); return gate.Task; }, ReceivedAfter = () => TimeSpan.FromMinutes(1), Step = TimeSpan.FromMilliseconds(10),
        };
        d.Add("aaaaaa", From("m1", "phone/ana"));
        await Until(() => asked.Count == 1); // and the courier does not answer
        d.Add("bbbbbb", From("m2"));
        free = Now("idle");
        await Until(() => typed.Count == 1);
        Assert.Contains("<m2>", typed[0]);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal([Received.Busy], asked);
        gate.SetResult(true);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal([Received.Busy], asked);
    }

    [Fact]
    public async Task A_notice_that_waited_for_its_turn_is_not_said_after_the_answer()
    {
        var (gate, asked) = (new TaskCompletionSource<bool>(), new List<string>());
        var free = new Dictionary<string, LiveSession>();
        var typed = new List<string>();
        var d = new Deliveries(_store)
        {
            Look = t => { lock (free) return free.GetValueOrDefault(t, Now("working")); }, Open = _ => Task.CompletedTask, Took = (_, _) => true, Step = TimeSpan.FromMilliseconds(10),
            Type = (_, line) => { lock (free) { typed.Add(line); free.Clear(); } }, ReceivedAfter = () => TimeSpan.FromMilliseconds(300),
            Send = (x, text, _) => { lock (asked) asked.Add($"{x.Message.Id} {text}"); return text == "the answer" ? Task.FromResult(true) : gate.Task; },
        };
        for (var i = 0; i < Deliveries.Senders; i++) d.Add($"aaaaa{i}", From($"n{i}", $"phone/p{i}"));
        await Until(() => asked.Count == Deliveries.Senders); // no place for another one
        lock (free) free["bbbbbb"] = Now("idle");
        var m1 = From("m1");
        d.Add("bbbbbb", m1);
        await Until(() => typed.Count == 1);
        await Until(() => m1.Received); // its notice waits
        await d.Reply(IdIn(typed[0]), "the answer");
        gate.SetResult(true);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal(["m1 the answer"], asked.Where(x => x.StartsWith("m1")));
    }

    [Fact]
    public async Task The_same_answer_asked_again_while_it_leaves_goes_once()
    {
        var gate = new TaskCompletionSource<bool>();
        var asked = 0;
        var d = Terminal((_, _) => { Interlocked.Increment(ref asked); return gate.Task; });
        d.Add("a1b2c3", From("m1"));
        await Until(() => Steps("m1").EndsWith("read"));
        var id = IdIn(_typed[0]);
        var (first, again) = (d.Reply(id, "the answer"), d.Reply(id, "the answer"));
        gate.SetResult(true);
        await Task.WhenAll(first, again);
        Assert.Equal(1, asked);
        Assert.Equal(["the answer"], _sent);
        Assert.Equal("queued delivered read answered", Steps("m1"));
    }

    private static bool HasPython()
    {
        if (Programs.Find(OperatingSystem.IsWindows() ? "python" : "python3") is not { } python) return false;
        using var p = Process.Start(new ProcessStartInfo(python, ["-c", "pass"]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        p.WaitForExit();
        return p.ExitCode == 0;
    }
}
