using System.Runtime.InteropServices;
using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

/// <summary>A terminal comes back with the options it was opened with, and with nothing else.</summary>
public sealed class FlagTests
{
    private const string Id = "01a2c46b-5382-72d2-9a53-9458ed55a0f1";
    private static List<string> Words(string line) => [.. line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w.Replace('~', ' '))];
    private static LiveSession Live(string cli, List<string> args) => new() { Cli = cli, Folder = "/", Args = [cli, .. args], SessionId = Id };

    /// <summary>What it is opened with after a restart, from how it was opened before.</summary>
    private static List<string> Again(string cli, List<string> args, out SavedSession s)
    {
        var l = Live(cli, args);
        s = new() { Cli = cli, SessionId = Id, Permission = Hub.PermissionOf(l.Args), Model = l.Said.Model };
        Hub.Learn(s, l);
        return Flags.Open(Cli.Get(cli), s.Flags, s.SessionId, false, s.Model, s.Permission);
    }

    // A tilde stands for a space inside one argument.
    [Theory]
    [InlineData("claude", "--dangerously-skip-permissions", "--resume ID --dangerously-skip-permissions")]
    [InlineData("claude", "--resume OLD --model opus --dangerously-skip-permissions --effort high", "--resume ID --model opus --dangerously-skip-permissions --effort high")]
    [InlineData("claude", "--continue --permission-mode acceptEdits --add-dir ../a ../b --chrome", "--resume ID --permission-mode acceptEdits --add-dir ../a ../b --chrome")]
    [InlineData("claude", "--permission-mode=plan --model=haiku --verbose fix~the~build", "--resume ID --model haiku --permission-mode=plan --verbose")]
    [InlineData("claude", "--allowedTools Bash(git~*) Edit --append-system-prompt Answer~in~Portuguese do~this~first", "--resume ID --allowedTools Bash(git~*) Edit --append-system-prompt Answer~in~Portuguese")]
    [InlineData("claude", "--add-dir ../a fix~the~build", "--resume ID --add-dir ../a")]
    [InlineData("claude", "--remote-control fix~the~build", "--resume ID --remote-control")]
    [InlineData("claude", "--allowedTools Bash(git~*) fix~the~build", "--resume ID --allowedTools Bash(git~*)")]
    [InlineData("claude", "-n shop -w fix --session-id OLD --fork-session --debug api --ide", "--resume ID --debug api --ide")]
    [InlineData("claude", "--strict-mcp-config --mcp-config servers.json --settings mine.json", "--resume ID --strict-mcp-config --mcp-config servers.json --settings mine.json")]
    [InlineData("claude", "--verbose -- --chrome is~what~I~want", "--resume ID --verbose")]
    [InlineData("codex", "--dangerously-bypass-approvals-and-sandbox", "resume ID -c check_for_update_on_startup=false --dangerously-bypass-approvals-and-sandbox")]
    [InlineData("codex", "resume OLD -c check_for_update_on_startup=false --yolo --search", "resume ID -c check_for_update_on_startup=false --yolo --search")]
    [InlineData("codex", "-m gpt-5.5 -s workspace-write -a never -c model_reasoning_effort=high --enable goals fix~it", "resume ID --model gpt-5.5 -c check_for_update_on_startup=false -s workspace-write -a never -c model_reasoning_effort=high --enable goals")]
    [InlineData("codex", "--sandbox danger-full-access --ask-for-approval never -p work -i a.png", "resume ID -c check_for_update_on_startup=false --sandbox danger-full-access --ask-for-approval never -p work")]
    [InlineData("codex", "--approve-for-me -cmodel_verbosity=low", "resume ID -c check_for_update_on_startup=false --approve-for-me -cmodel_verbosity=low")]
    [InlineData("opencode", "--auto --session OLD --log-level debug --prompt hello", "--session ID --auto --log-level debug")]
    [InlineData("opencode", "--standalone --model x/y", "--session ID --model x/y --standalone")]
    [InlineData("grok", "--always-approve --effort high --no-subagents", "--resume ID --always-approve --effort high --no-subagents")]
    [InlineData("grok", "-r OLD -m grok-4 --permission-mode acceptEdits --allow Bash(git~*) --allow Read hello", "--resume ID --model grok-4 --permission-mode acceptEdits --allow Bash(git~*) --allow Read")]
    [InlineData("qwen", "--yolo --max-session-turns 50 --add-dir a b", "--resume ID --yolo --max-session-turns 50 --add-dir a b")]
    [InlineData("qwen", "--approval-mode auto-edit -c -i begin --exclude-tools web", "--resume ID --approval-mode auto-edit --exclude-tools web")]
    [InlineData("agy", "--dangerously-skip-permissions --effort high --sandbox", "--conversation ID --dangerously-skip-permissions --effort high --sandbox")]
    [InlineData("agy", "-mode accept-edits -add-dir ../a -i hello -c", "--conversation ID -mode accept-edits -add-dir ../a")]
    public void It_comes_back_as_it_was_opened(string cli, string opened, string again)
    {
        var r = Again(cli, Words(opened.Replace("OLD", Id)), out var s);
        Assert.Equal(Words(again.Replace("ID", Id)), r);
        Assert.Null(s.Omitted);
        // And after the next restart too, for ever the same.
        Assert.Equal(r, Again(cli, r, out var next));
        Assert.Equal((s.Permission, s.Model), (next.Permission, next.Model));
        Assert.False(Hub.Learn(s, Live(cli, r)));
    }

    [Theory]
    [InlineData("claude")] [InlineData("codex")] [InlineData("opencode")] [InlineData("grok")] [InlineData("qwen")] [InlineData("agy")]
    public void What_Agent_Tray_writes_is_not_said_twice(string cli)
    {
        foreach (var permission in new[] { Permissions.Safe, Permissions.Auto, Permissions.Full })
        {
            var first = Flags.Open(Cli.Get(cli), null, Id, false, "m1", permission);
            Assert.Equal(first, Again(cli, first, out _));
            Assert.Equal(first.Count, Flags.Open(Cli.Get(cli), null, Id, false, "m1", permission).Count);
            Assert.DoesNotContain(first.Where(a => a.StartsWith("--")).GroupBy(a => a), g => g.Count() > 1);
        }
    }

    [Theory]
    [InlineData("claude", "--settings {\"env\":{\"ANY\":\"x\"}} --verbose", "--settings", "--verbose")]
    [InlineData("claude", "--mcp-config {\"mcpServers\":{\"a\":{\"headers\":{\"X\":\"y\"}}}}", "--mcp-config", "")]
    [InlineData("claude", "--append-system-prompt the~password:~hunter2hunter2", "--append-system-prompt", "")]
    [InlineData("codex", "-c model_providers.x.experimental_bearer_token=abc123abc --search", "-c", "--search")]
    [InlineData("codex", "-c mcp_servers.x.env.ANY=abc", "-c", "")]
    [InlineData("codex", "-c model_auto_compact_token_limit=200000 --remote-auth-token-env MY_VAR", "", "-c model_auto_compact_token_limit=200000 --remote-auth-token-env MY_VAR")]
    [InlineData("qwen", "--openai-api-key abc --openai-base-url http://localhost:1/v1", "--openai-api-key", "--openai-base-url http://localhost:1/v1")]
    [InlineData("qwen", "--proxy http://me:word@host:1", "--proxy", "")]
    [InlineData("grok", "--brand-new-option --another value --secret-key=1", "--another --secret-key", "--brand-new-option")]
    public void A_secret_is_never_kept_and_neither_is_what_cannot_be_told_from_a_message(string cli, string line, string omitted, string kept)
    {
        var said = Flags.Of(cli, [cli, .. Words(line)]);
        Assert.Equal(Words(omitted), said.Omitted);
        Assert.Equal(Words(kept), said.Keep);
    }

    [Fact]
    public void The_permission_chosen_here_wins_over_the_one_it_was_opened_with()
    {
        Assert.Equal(["--resume", Id, "--verbose"], Flags.Open(Cli.Get("claude"), ["--verbose", "--dangerously-skip-permissions"], Id, false, null, Permissions.Safe));
        Assert.Equal(["--resume", Id, "--dangerously-skip-permissions"], Flags.Open(Cli.Get("claude"), ["--permission-mode", "plan"], Id, false, null, Permissions.Full));
    }

    [Fact]
    public void What_an_agent_opened_learns_nothing_from_its_command_line()
    {
        var s = new SavedSession { Cli = "claude", OpenedBy = "agent:x" };
        Assert.False(Hub.Learn(s, Live("claude", ["--dangerously-skip-permissions", "--verbose"])));
        Assert.Null(s.Flags);
    }

    [Fact]
    public void The_folder_given_in_the_command_line_is_the_one_of_the_terminal()
    {
        Assert.Equal("../shop", Flags.Of("codex", ["codex", "-C", "../shop"]).Folder);
        Assert.Equal("/shop", Flags.Of("grok", ["grok", "--cwd=/shop"]).Folder);
        var there = Path.GetTempPath();
        Assert.Equal(there, Flags.Of("opencode", ["opencode", there]).Folder);
        Assert.Null(Flags.Of("claude", ["claude", there]).Folder);
        Assert.Empty(Flags.Of("codex", ["codex", "-C", "../shop"]).Keep);
    }

    [Fact]
    public void One_that_does_not_fit_on_the_way_is_left_out_and_said()
    {
        var left = new List<string>();
        Assert.Equal(["resume", Id, "-c", "check_for_update_on_startup=false", "--search"], Flags.Open(Cli.Get("codex"), ["-c", "x=[\"a\"]", "--search"], Id, false, null, Permissions.Safe, false, a => !a.Contains('"'), left));
        Assert.Equal(["-c"], left);
        var s = new SavedSession { Id = "abc123", Name = "Shop", Omitted = left };
        Assert.Contains("-c", Hub.Summary([s], [s], [], [], [], []));
    }

    [Fact]
    public void Quotes_and_accents_reach_a_program_of_Windows_as_they_are()
    {
        if (!OperatingSystem.IsWindows()) return;
        List<string> args = ["--a", "", "it's “ok” & 100% ^ <b>; ‘x’", "{\"a\":\"b c\"}", @"C:\a b\", "x\\\"y", "two\nlines", "ação"];
        Assert.Equal(args, Split("x.exe " + string.Join(' ', args.Select(WindowsDesktop.Quoted))).Skip(1));
        var desktop = new WindowsDesktop();
        Assert.True(desktop.Fits("claude.exe", args[2]));
        Assert.False(desktop.Fits("codex.cmd", args[2]));
        Assert.EndsWith("--tools \"\" \"C:\\a b\\\\\"", WindowsDesktop.CommandLine("abc123", "claude.exe", ["--tools", "", @"C:\a b\"]));
    }

    private static unsafe List<string> Split(string line)
    {
        var p = (char**)CommandLineToArgvW(line, out var n);
        try { return [.. Enumerable.Range(0, n).Select(i => new string(p[i]))]; } finally { Marshal.FreeHGlobal((nint)p); }
    }
    [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern nint CommandLineToArgvW(string line, out int count);
}
