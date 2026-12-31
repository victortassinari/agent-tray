using System.Diagnostics;
using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

/// <summary>Nothing is lost, nor stops, without anyone hearing about it.</summary>
public sealed class SilenceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-tray-").FullName;
    private readonly Store _store;
    public SilenceTests() => _store = new(Path.Combine(_dir, "data"));
    public void Dispose()
    {
        // The state may still be on its way to the disk.
        for (var i = 0; ; i++) try { Directory.Delete(_dir, true); return; } catch (Exception e) when (e is IOException or UnauthorizedAccessException && i < 20) { Thread.Sleep(100); }
    }

    private static async Task Until(Func<bool> done) { for (var i = 0; i < 500 && !done(); i++) await Task.Delay(20, TestContext.Current.CancellationToken); Assert.True(done()); }
    private string Steps(string id) => string.Join(" ", _store.Trail.Last(id, 1).Select(s => s.What));

    // ---------------------------------------------------------------- an answer that the courier refuses

    [Fact]
    public async Task An_answer_that_the_courier_refuses_does_not_hold_the_next_ones_and_the_conversation_is_told()
    {
        var (said, warned) = (new List<string>(), new List<string>());
        var a = new Agent(_store, Agent.Create(_dir, new() { Name = "Helper", Enabled = false }))
        {
            RetryAfter = TimeSpan.FromMinutes(5), // one that is tried again would not end in the time of this test
            Reply = (_, text, _) => { if (text.StartsWith("first")) throw new CourierRefused("REFUSED: it looks like a password"); lock (said) said.Add(text); return Task.FromResult(true); },
        };
        a.Warn = (m, text) => { lock (warned) warned.Add($"{m.Id} {text}"); };
        a.Say(new() { Id = "m1", From = "phone/team", Reply = true }, "first answer");
        a.Say(new() { Id = "m2", From = "phone/team", Reply = true }, "second answer");
        await Until(() => said.Count == 1);
        Assert.Equal(["second answer"], said);
        Assert.Equal(["m1 " + Notices.Refused], warned);
        Assert.Equal("failed", Steps("m1"));
        Assert.DoesNotContain("first answer", File.ReadAllText(_store.PathOf("agents", "helper", "state.json")));
        Assert.Contains(a.Activity, x => x.Kind == "error" && x.Text.Contains("looks like a password"));
    }

    [Fact]
    public async Task What_the_courier_answers_says_whether_to_try_again()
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
        Task<bool> Say(string plan, bool voice = false)
        {
            File.WriteAllText(Path.Combine(folder, "client", "plan.txt"), plan);
            return new Courier(folder, _store).Say("Helper", "helper", null, "m1", "hi", voice);
        }
        Assert.True(await Say("0|"));
        Assert.True(await Say("3|kept for later"));
        Assert.False(await Say("1|not allowed"));
        Assert.Contains("looks like a password", (await Assert.ThrowsAsync<CourierRefused>(() => Say("2|REFUSED: it looks like a password"))).Message);
        Assert.Contains("is off", (await Assert.ThrowsAsync<InvalidOperationException>(() => Say("2|the courier is off"))).Message); // worth trying again: not a refusal
        Assert.False(await Say("2|REFUSED: it looks like a password", true)); // the same goes in writing, and then the reason comes
    }

    /// <summary>On Windows there may be only the one that opens the store.</summary>
    private static bool HasPython()
    {
        if (Programs.Find(OperatingSystem.IsWindows() ? "python" : "python3") is not { } python) return false;
        using var p = Process.Start(new ProcessStartInfo(python, ["-c", "pass"]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        p.WaitForExit();
        return p.ExitCode == 0;
    }
}
