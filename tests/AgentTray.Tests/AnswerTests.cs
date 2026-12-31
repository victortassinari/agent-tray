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
    [InlineData(2, "Unknown target. Existing ones: owner, team. Nothing was sent.", true)]
    [InlineData(2, "Text with 1700 characters; the maximum is 1500. Summarize it. Nothing was sent.", true)]
    [InlineData(2, "Empty text. Nothing was sent.", true)]
    [InlineData(2, "The message to answer is no longer kept, so its conversation is not known: say it in `to`. Nothing was sent.", true)]
    [InlineData(2, "`reply_to` is the `id` of a received message. Nothing was sent.", true)]
    [InlineData(2, "Not possible: a guest can only be answered: use `reply_to`. Nothing was sent.", true)]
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
        foreach (var plan in new[] { "4|Unknown target. Existing ones: team.", "2|Unknown target. Existing ones: team." })
        {
            File.WriteAllText(Path.Combine(folder, "client", "plan.txt"), plan);
            Assert.Contains("Unknown target", (await Assert.ThrowsAsync<CourierRefused>(() => c.Say("Helper", "helper", null, "m1", "hi", false))).Message);
            Assert.False(await c.Warn("m1", "hi"));
            await Assert.ThrowsAsync<CourierRefused>(() => c.Mark("read", ["m1"]));
            await Assert.ThrowsAsync<CourierRefused>(() => c.Notify("x", "team", null, "hi", false)); // it is not the text: another one has the same end
        }
        File.WriteAllText(Path.Combine(folder, "client", "plan.txt"), "4|REFUSED: it looks like a password");
        Assert.False(await c.Notify("x", "team", null, "hi", false));
        File.WriteAllText(Path.Combine(folder, "client", "plan.txt"), "2|the courier is off");
        Assert.IsNotType<CourierRefused>(await Assert.ThrowsAnyAsync<InvalidOperationException>(() => c.Warn("m1", "hi")));
        Assert.IsNotType<CourierRefused>(await Assert.ThrowsAnyAsync<InvalidOperationException>(() => c.Notify("x", "team", null, "hi", false)));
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

    private static bool HasPython()
    {
        if (Programs.Find(OperatingSystem.IsWindows() ? "python" : "python3") is not { } python) return false;
        using var p = Process.Start(new ProcessStartInfo(python, ["-c", "pass"]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        p.WaitForExit();
        return p.ExitCode == 0;
    }
}
