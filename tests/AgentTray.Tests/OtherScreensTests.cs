using System.Text.Json;
using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

/// <summary>The questions of the other CLIs, as the real programs drew them, and the keys that answer them.</summary>
public class OtherScreensTests
{
    private const string AgyTrust = "Accessing workspace:\n\n/code/shop\n\nDo you trust the contents of this project?\n\nAntigravity CLI requires permission to read, edit, and execute files here.\n\n> Yes, I trust this folder\n  No, exit\n\n  ↑/↓ navigate · enter confirm\n                      auto · Gemini Neon · medium";
    private const string AgyRun = "────────────────────\n> run it\n────────────────────\n\nCommand\n──────────────────────────────\n\nRequesting permission for:\n   curl.exe -s https://example.org -o a.html\n\nRun this command?\n> 1. Yes, run command\n  2. No, cancel\n\n  ↑/↓ navigate · tab amend · ctrl+g edit/expand command\nesc to cancel    auto · Gemini Neon · medium · ⚑ 1 needs you · alt+[ agents";
    private const string AgyAsk = "Question\n──────────────────────────────\nQuestion 2/2: Which sizes?\n> 1. [ ] Small\n  2. [ ] Large\n  3. [ ] Huge\n  4. Write-in...\n\n  ↑/↓ navigate · ← back · space toggle · enter submit all · esc skip";
    private const string GrokTrust = "  Do you trust the contents of this directory?\n  /code/shop\n  Grok Build may run or modify contents in this directory,\n  posing security risks.\n\n  Yes, proceed   y\n  No, quit       n\n";
    private const string GrokRun = "  ┃\n  ┃  ›  Download it\n  ┃  │ curl.exe -s https://example.org/a/long/·\n  ┃  ┆ address -o g.html\n  ┃\n  ┃  1 (○) Always allow: curl.exe -s\n  ┃  3 (●) Yes, proceed\n  ┃  4 (○) No, reject (type to add feedback)\n  ┃  5 (○) Never allow: curl.exe -s\n  ┃    (○) Yes, and don't ask again for anything (always-approve mode)\n  ┃\n\n  1/5:select  │  Tab:next option  │  Ctrl+c:cancel";
    private const string GrokAsk = "  ┃  Which sizes?\n  ┃\n  ┃  1 [ ] Small\n  ┃  2 [x] Large\n  ┃  z [ ] Type your answer here\n  ┃\n  ┃  [2/2] ↑/↓ navigate · ←/→ question · y copy   Enter:submit\n\n  Shift+x:dismiss";
    private const string OpenRun = "  ┃\n  ┃  △ Permission required\n  ┃    Downloads the page\n  ┃\n  ┃  $ curl.exe -s https://example.org -o o.html\n  ┃\n  ┃   Allow once   Always allow   Reject                ctrl+f fullscreen  ⇆ select  enter confirm\n  ┃";
    private const string OpenAlways = "  ┃\n  ┃  △ Permission required\n  ┃    This will always allow the following patterns for this project.\n  ┃\n  ┃    curl.exe *\n  ┃\n  ┃   Allow once   Always allow   Reject\n  ┃\n  ┃  ctrl+f fullscreen  ⇆ select  enter confirm\n  ┃";
    private const string OpenAsk = "  ┃\n  ┃  Questions\n  ┃\n  ┃  Colour  Sizes  Submit\n  ┃\n  ┃  Which sizes?\n  ┃\n  ┃  1. [ ] Small\n  ┃     The small one.\n  ┃  2. [✓] Large\n  ┃  3. Type your own answer\n  ┃\n  ┃  ⇆ tab  ↑↓ select  enter toggle  esc dismiss\n  ┃";
    private const string QwenAsk = "  ? AskUserQuestion Ask user 2 questions ←\n\n  Colour ✓ ▸ Sizes  Submit\n\n  Which sizes?\n\n  ❯ [ ] 1. Small\n        The small one.\n    [✓] 2. Large\n    3. Type something...\n\n  ↑/↓: Navigate | ←/→: Switch tabs | Space: Toggle | Enter: Confirm | Esc: Cancel";
    private const string CodexSign = "  Welcome to Codex, OpenAI's command-line coding agent\n\n  Choose how you want to use Codex.\n\n  1. Sign in with ChatGPT\n     Usage included with Plus\n\n> 2. Sign in with Device Code\n     Sign in from another device with a one-time code\n\n  3. Sign in another way\n\n  Press enter to continue";
    private const string GrokSign = "  Choose a sign-in method\n\n  ▶ Sign in with Grok Build\n    For unified accounts\n\n    Sign in with Grok\n    For Grok accounts\n\n    Use an API key\n    Billed to the account that owns the key\n\n  Select ↑/↓ | Continue Enter | Continue signed out Esc | Quit Ctrl+q";
    private const string AgyTheme = "Welcome to Antigravity CLI!\n\nChoose your color scheme:        ╭──────────╮\n                                 │ > you: a │\n  > terminal                     │          │\n    light                        │          │\n                                 ╰──────────╯\n\n    [Next]\n\n  ↑/↓ navigate · enter confirm";

    public static TheoryData<string, string, int, bool, string> Screens => new()
    {
        { "agy", AgyTrust, 2, true, "/code/shop" }, { "agy", AgyRun, 2, true, "curl.exe -s https://example.org -o a.html" }, { "agy", AgyAsk, 4, true, "Which sizes?" },
        { "grok", GrokTrust, 2, true, "/code/shop" }, { "grok", GrokRun, 5, true, "address -o g.html" }, { "grok", GrokAsk, 3, true, "Which sizes?" }, { "grok", GrokSign, 3, true, "sign-in method" },
        { "opencode", OpenRun.Replace("                ctrl+f", "\n  ┃\n  ┃  ctrl+f"), 3, true, "$ curl.exe -s" }, { "opencode", OpenAsk, 3, true, "Which sizes?" },
        { "qwen", QwenAsk, 3, true, "Which sizes?" }, { "codex", CodexSign, 3, true, "how you want to use" },
    };

    [Theory, MemberData(nameof(Screens))]
    public void Each_one_is_read_with_all_its_options(string cli, string screen, int options, bool whole, string has)
    {
        Assert.Equal("waiting", ScreenState.Read(cli, screen));
        var c = ScreenChoice.Read(screen, cli)!;
        Assert.Equal((options, whole), (c.Options.Count, c.Whole));
        Assert.Contains(has, c.Text);
    }

    [Theory]
    [InlineData("agy", AgyRun, "example.org -o", "example.org/?q=1-2-3-...\n   -o")]
    [InlineData("grok", GrokRun, "address -o g.html", "address\n  ┃  … Ctrl+F to expand")]
    public void What_is_cut_is_not_approved(string cli, string screen, string from, string to)
    {
        screen = screen.Replace(from, to);
        var c = ScreenChoice.Read(screen, cli)!;
        Assert.False(c.Whole);
        Assert.False(ScreenChoice.Answer(() => screen, _ => Assert.Fail(), () => Assert.Fail(), () => Assert.Fail(), c.Print, cli == "agy" ? 1 : 2, 0, cli, _ => Assert.Fail()));
    }

    [Fact]
    public void OpenCode_cuts_without_saying_so()
    {
        string Long(int lines, string foot) => $"  ┃  △ Permission required\n{string.Concat(Enumerable.Range(1, lines).Select(i => $"  ┃  $ step {i}\n"))}  ┃\n{foot}";
        const string buttons = "  ┃   Allow once   Always allow   Reject\n  ┃\n  ┃  ctrl+f fullscreen  ⇆ select  enter confirm";
        Assert.True(ScreenChoice.Read(Long(5, buttons), "opencode")!.Whole);
        var cut = ScreenChoice.Read(Long(6, buttons), "opencode")!;
        Assert.False(cut.Whole);
        var big = buttons.Replace("fullscreen", "minimize");
        Assert.False(ScreenChoice.Read(Long(20, big), "opencode")!.Whole);
        Assert.False(ScreenChoice.Read(Long(2, "  ┃\n  ┃\n  ┃\n" + big), "opencode")!.Whole); // there may be many empty lines, and then more
    }

    [Theory]
    [InlineData("grok", GrokRun, 2, "3"), InlineData("grok", GrokRun, 0, "4"), InlineData("grok", GrokTrust, 1, "y"), InlineData("grok", GrokTrust, 2, "n")]
    [InlineData("agy", AgyTrust, 2, "Down Enter"), InlineData("agy", AgyTrust, 1, "Enter"), InlineData("agy", AgyRun, 1, "Enter"), InlineData("agy", AgyRun, 0, "Esc")]
    [InlineData("codex", CodexSign, 1, "Up Enter"), InlineData("grok", GrokAsk, 0, "X"), InlineData("grok", GrokRun, 1, "1")] // the last one lasts
    public void The_keys_are_the_ones_of_each_program(string cli, string screen, int option, string keys) => Assert.Equal((true, keys), Press(cli, screen, option));

    [Theory]
    [InlineData("grok", GrokRun, 5)]
    [InlineData("grok", GrokAsk, 3), InlineData("grok", GrokAsk, 1), InlineData("agy", AgyRun, 3), InlineData("agy", AgyTrust, 0)]
    public void What_may_not_be_chosen_presses_nothing(string cli, string screen, int option) => Assert.Equal((false, ""), Press(cli, screen, option));

    /// <summary>A screen where the keys do what they do in the program: the arrows move the mark, and what ends it leaves nothing.</summary>
    private static (bool, string) Press(string cli, string screen, int option)
    {
        var print = ScreenChoice.Read(screen, cli)!.Print;
        var pressed = new List<string>();
        void Key(string k)
        {
            pressed.Add(k);
            if (k is not ("Up" or "Down")) { screen = ""; return; }
            var lines = screen.Split('\n').ToList();
            var at = lines.FindLastIndex(l => l.StartsWith("> "));
            var to = k == "Down" ? lines.FindIndex(at + 1, l => l.Length > 2 && l[2] != ' ') : lines.FindLastIndex(at - 1, l => l.Length > 3 && l[3] == '.');
            (lines[at], lines[to]) = ("  " + lines[at][2..], "> " + lines[to][2..]);
            screen = string.Join('\n', lines);
        }
        return (ScreenChoice.Answer(() => screen, _ => Assert.Fail(), () => Assert.Fail(), () => Assert.Fail(), print, option, 0, cli, Key), string.Join(' ', pressed));
    }

    [Fact]
    public void OpenCode_only_allows_once_after_seeing_where_the_mark_is()
    {
        var run = OpenRun.Replace("                ctrl+f", "\n  ┃\n  ┃  ctrl+f");
        (bool, string) Go(int option, bool moves, int at = 0)
        {
            var (pressed, gone) = (new List<string>(), false);
            void Key(string k) { pressed.Add(k); if (k == "Right" && moves) at = (at + 1) % 3; else if (k == "Left") at--; else if (k is "Enter" or "Esc") gone = true; }
            return (ScreenChoice.Answer(() => gone ? "" : at == 1 ? OpenAlways : run, _ => Assert.Fail(), () => Assert.Fail(), () => Assert.Fail(), ScreenChoice.Read(run, "opencode")!.Print, option, 0, "opencode", Key), string.Join(' ', pressed));
        }
        Assert.Equal((true, "Right Left Enter"), Go(1, true));
        Assert.Equal((true, "Right Right Left Enter"), Go(1, true, 2)); // someone had moved it to Reject
        Assert.Equal((false, "Right Right Right"), Go(1, false));
        Assert.Equal((true, "Right"), Go(2, true)); // only to see what it covers
        Assert.Equal((false, "Right Right Right"), Go(2, false));
        Assert.Equal((true, "Esc"), Go(3, true));
    }

    [Theory, InlineData(1, "Enter"), InlineData(2, "Left"), InlineData(0, "Esc")]
    public void OpenCode_always_allows_only_after_saying_what_it_covers(int option, string key)
    {
        var c = ScreenChoice.Read(OpenAlways, "opencode")!;
        Assert.Contains("curl.exe *", c.Text);
        Assert.Equal((true, "Always allow", true, false), (c.Whole, c.Options[0].Label, c.Options[0].Lasts, c.Options[1].Lasts));
        Assert.Equal((true, key), Press("opencode", OpenAlways, option));
        Assert.All(ScreenChoice.Read(OpenRun.Replace("                ctrl+f", "\n  ┃\n  ┃  ctrl+f"), "opencode")!.Options, o => Assert.False(o.Lasts));
    }

    [Theory]
    [InlineData("grok", GrokAsk, "1 2 Enter"), InlineData("opencode", OpenAsk, "1 2 Tab"), InlineData("agy", AgyAsk, "Space Enter"), InlineData("qwen", QwenAsk, "Space Down Space Enter")]
    public void More_than_one_is_marked_and_what_was_marked_is_undone(string cli, string screen, string keys)
    {
        var c = ScreenChoice.Read(screen, cli)!;
        var (chosen, cursor, pressed, gone) = (c.Chosen!.ToHashSet(), 0, new List<string>(), false);
        string Draw()
        {
            if (gone) return "";
            var n = 0;
            return string.Join('\n', screen.Split('\n').Select(l =>
            {
                var box = l.IndexOf('[') is var b and >= 0 && b + 2 < l.Length && l[b + 2] == ']' ? b : -1;
                if (box < 0) return l;
                n++;
                l = l[..(box + 1)] + (chosen.Contains(n) ? cli is "grok" or "agy" ? 'x' : '✓' : ' ') + l[(box + 2)..];
                return cli == "agy" ? (cursor == n - 1 ? ">" : " ") + l[1..] : cli == "qwen" ? "  " + (cursor == n - 1 ? "❯" : " ") + l[3..] : l;
            }));
        }
        void Key(string k)
        {
            pressed.Add(k);
            var at = int.TryParse(k, out var d) ? d : cursor + 1;
            if (k == "Down") cursor++; else if (k == "Up") cursor--; else if (k is "Enter" or "Tab") gone = true; else if (!chosen.Remove(at)) chosen.Add(at);
        }
        Assert.True(ScreenChoice.Answer(Draw, _ => Assert.Fail(), () => Assert.Fail(), () => Assert.Fail(), c.Print, ScreenChoice.Together([1]), 0, cli, Key));
        Assert.Equal(keys, string.Join(' ', pressed));
        Assert.Equal([1], chosen);
    }

    [Fact]
    public void A_permission_list_that_is_not_known_is_not_accepted_from_far()
    {
        var c = ScreenChoice.Read("Allow this new thing to run?\n\n> Yes\n  No\n\n  ↑/↓ navigate · enter confirm", "agy")!;
        Assert.Equal([true, false], c.Options.Select(o => o.Lasts));
        var hooks = ScreenChoice.Read("  Hooks need review\n  2 hooks can run outside the sandbox.\n\n› 1. Review hooks\n  2. Trust all and continue\n  3. Continue without trusting (hooks won't run)\n\n  Press enter to confirm or esc to go back", "codex")!;
        Assert.Equal([true, true, false], hooks.Options.Select(o => o.Lasts));
    }

    [Fact]
    public void A_screen_without_a_list_is_answered_key_by_key_and_its_address_is_in_one_piece()
    {
        Assert.Null(ScreenChoice.Read(AgyTheme, "agy"));
        Assert.False(ScreenChoice.Keys(AgyTheme, "agy")!.Options[0].Types);
        var sign = "  Finish signing in via your browser\n\n  https://auth.example.com/oauth/authorize?response_type=code&client\n_id=app&redirect=http%3A%2F%2F127.0.0.1%3A1455%2Fcallback&scope=open\nid+profile\n\n  Press esc to cancel";
        var k = ScreenChoice.Keys(sign, "codex")!;
        Assert.Contains("https://auth.example.com/oauth/authorize?response_type=code&client_id=app&redirect=http%3A%2F%2F127.0.0.1%3A1455%2Fcallback&scope=openid+profile\n", k.Text);
        Assert.Equal(k.Text, Secrets.Hide(k.Text)); // it is of no use with a part hidden
        Assert.True(k.Options[0].Types); // nothing is marked there
    }

    [Theory, InlineData("grok", "  Waiting for approval…\n\n    Back Esc | Quit Ctrl+q", true), InlineData("grok", "Loading", false), InlineData("claude", "Press enter", false)]
    public void An_unknown_screen_may_wait_for_a_person(string cli, string screen, bool may) => Assert.Equal(may, ScreenState.MayWait(cli, screen));

    private static string Record(params object[] lines)
    {
        var file = Path.GetTempFileName();
        File.WriteAllLines(file, lines.Select(l => JsonSerializer.Serialize(l)));
        return file;
    }

    [Fact]
    public void What_Codex_would_edit_comes_from_its_record()
    {
        const string patch = "*** Begin Patch\n*** Add File: veg.txt\n+Carrot\n*** End Patch";
        var call = new { type = "response_item", payload = new { type = "custom_tool_call", call_id = "b", name = "apply_patch", input = patch } };
        var file = Record(new { type = "response_item", payload = new { type = "function_call", call_id = "a", name = "shell", arguments = "{}" } }, new { type = "response_item", payload = new { type = "function_call_output", call_id = "a", output = "ok" } }, call);
        const string screen = "  Would you like to make the following edits?\n\n  Description: Apply\n  Destination:\n  /code/shop/veg.txt\n\n› 1. Yes, proceed (y)";
        var (text, id) = Pending.Whole("codex", screen, Pending.Read("codex", file))!.Value;
        Assert.Equal("b", id);
        Assert.Contains("+Carrot", text);
        Assert.Null(Pending.Whole("codex", screen.Replace("veg.txt", "other.txt"), Pending.Read("codex", file)));
        Assert.Null(Pending.Whole("codex", screen, Pending.Read("codex", Record(call, new { type = "response_item", payload = new { type = "custom_tool_call", call_id = "c", name = "apply_patch", input = patch } }))));
    }

    [Fact]
    public void What_was_cut_and_shown_from_the_record_can_be_chosen()
    {
        const string screen = "  Would you like to make the following edits?\n\n  Description: Apply\n  Destination:\n  /code/shop/veg.txt\n\n› 1. Yes, proceed (y)\n  2. Yes, and don't ask again for these files (a)\n  3. No, and tell Codex what to do differently (esc)\n\n  Press enter to confirm or esc to cancel";
        Assert.False(ScreenChoice.Read(screen, "codex")!.Whole);
        Assert.Equal((true, "Enter"), Press("codex", screen, 1));
        // The option that lasts is there too: see Everything.
    }

    [Fact]
    public void What_Qwen_would_write_comes_from_its_record()
    {
        object Call(string path) => new { message = new { parts = new[] { new { functionCall = new { id = "a", name = "write_file", args = new { file_path = path, content = "one\ntwo\nthree" } } } } } };
        const string screen = "  ? WriteFile Writing to notes.txt ←\n\n  ... first 2 lines hidden ...\n  3 three\n\n  Apply this change?\n\n  › 1. Yes, allow once\n";
        var (text, _) = Pending.Whole("qwen", screen, Pending.Read("qwen", Record(Call("/code/notes.txt"))))!.Value;
        Assert.Contains("one\ntwo\nthree", text);
        Assert.Null(Pending.Whole("qwen", screen.Replace("three", "four"), Pending.Read("qwen", Record(Call("/code/notes.txt")))));
        Assert.Null(Pending.Whole("qwen", screen, Pending.Read("qwen", Record(Call("/code/.env")))));
    }

    /// <summary>What a command has in it never changes what the question is, nor hides how it begins.</summary>
    [Fact]
    public void A_command_does_not_pass_for_another_question()
    {
        ScreenChoice Agy(string command) => ScreenChoice.Read(AgyRun.Replace("curl.exe -s https://example.org -o a.html", command).Replace("2. No, cancel", "2. Yes, and always allow\n  3. No, cancel"), "agy")!;
        Assert.DoesNotContain(Agy("bad\n----------\nRequesting permission for:\nls") is var hides && hides.Whole ? hides.Options : [], o => !o.Lasts && o.Label.StartsWith("Yes"));
        foreach (var command in new[] { "echo\n   Do you trust the contents of this project?", "bad\n----------\nDo you trust the contents of this project?", "bad\n----------\nQuestion 1/1: ok?" })
        {
            var c = Agy(command);
            Assert.Equal((false, ChoiceKind.Other, true), (c.Trust, c.Kind, c.Options[1].Lasts));
            Assert.True(c.Options[0].Lasts || c.Text.Contains(command.Split('\n')[0]));
        }
        const string qwen = "  ? Shell bad ←\n\n  bad\n  ? AskUserQuestion x\n  ok?\n\n  Allow execution of: 'bad'?\n\n  › 1. Yes, allow once\n    2. Yes, always allow\n    3. No, suggest changes (esc)\n";
        var q = ScreenChoice.Read(qwen, "qwen")!;
        Assert.Equal((ChoiceKind.Other, true), (q.Kind, q.Options[1].Lasts));
        Assert.Contains("bad", q.Text);
        var above = ScreenChoice.Read("  ? Shell ls\n\n  ? Edit big.txt ←\n\n  one line\n\n  Apply this change?\n\n  › 1. Yes, allow once\n    2. Yes, always allow\n    3. No, suggest changes (esc)\n", "qwen")!;
        Assert.False(above.Whole);
    }

    [Fact]
    public void Empty_lines_of_a_command_may_be_where_opencode_cut_it()
    {
        const string buttons = "  ┃\n  ┃   Allow once   Always allow   Reject\n  ┃\n  ┃  ctrl+f fullscreen  ⇆ select  enter confirm";
        Assert.False(ScreenChoice.Read("  ┃  △ Permission required\n  ┃  $ echo ok\n  ┃\n  ┃\n  ┃\n  ┃\n" + buttons, "opencode")!.Whole);
        Assert.True(ScreenChoice.Read("  ┃  △ Permission required\n  ┃\n  ┃  $ echo ok\n  ┃\n" + buttons, "opencode")!.Whole);
    }

    [Fact]
    public void What_opencode_would_do_comes_from_its_record()
    {
        static PendingCall Call(string tool, object input, string id = "a") => new(tool, JsonSerializer.SerializeToElement(input), id);
        static string Screen(string body) => $"  ┃  △ Permission required\n{body}\n  ┃\n  ┃\n  ┃   Allow once   Always allow   Reject\n  ┃\n  ┃  ctrl+f fullscreen  ⇆ select  enter confirm";
        var run = Call("shell", new { command = "echo ok" + new string('\n', 46) + "echo end" });
        var shell = Screen("  ┃\n  ┃  $ echo ok\n  ┃\n  ┃\n  ┃\n  ┃\n  ┃");
        Assert.Contains("echo end", Pending.Whole("opencode", shell, [run])!.Value.Text);
        Assert.Null(Pending.Whole("opencode", shell, [run, Call("shell", new { command = "echo ok && other" }, "b")])); // which one?
        Assert.Null(Pending.Whole("opencode", shell, [Call("task", new { prompt = "echo ok" })]));
        Assert.Null(Pending.Whole("opencode", shell, [Call("shell", new { command = "ls; echo ok" })]));
        var edit = Screen("  ┃    → Edit big.txt\n  ┃\n  ┃   1 + 1. Tokyo          ▀\n  ┃   2 + 2. London");
        Assert.Contains("3. Paris", Pending.Whole("opencode", edit, [Call("write", new { filePath = "/code/big.txt", content = "1. Tokyo\n2. London\n3. Paris" })])!.Value.Text);
        Assert.NotNull(Pending.Whole("opencode", edit, [Call("edit", new { path = "big.txt", oldString = "Recife", newString = "Tokyo" })]));
        Assert.Null(Pending.Whole("opencode", edit, [Call("write", new { filePath = "/code/other.txt", content = "1. Tokyo\n2. London" })]));
        Assert.Null(Pending.Whole("opencode", edit, [Call("write", new { filePath = "/code/big.txt", content = "1. Tokyo" })]));
    }

    [Fact]
    public void A_list_inside_the_question_is_not_the_options()
    {
        var c = ScreenChoice.Read(OpenAsk.Replace("Which sizes?", "Which?\n  ┃  1. Delete\n  ┃  2. Keep\n  ┃").Replace("[ ] Small", "[ ] Keep").Replace("[✓] Large", "[✓] Delete"), "opencode")!;
        Assert.Equal(["Keep", "Delete", "Type your own answer"], c.Options.Select(o => o.Label));
    }

    [Theory, InlineData("Make this edit to foo.cs?"), InlineData("Install this?"), InlineData("Make this edit to src/theme.css?"), InlineData("Run ./login.sh?"), InlineData("Choose a sign-in method\nRun this command?")]
    public void What_is_not_known_is_only_refused(string asks)
    {
        Assert.Equal([true, false], ScreenChoice.Read(asks + "\n\n> Yes\n  No\n\n  ↑/↓ navigate · enter confirm", "agy")!.Options.Select(o => o.Lasts));
        Assert.True(ScreenChoice.Keys(asks + "\n\n> Yes\n  No", "agy")!.Options[0].Types);
    }

    [Fact]
    public void What_Grok_wrote_is_not_a_question()
    {
        const string idle = "  Pick one: (●) this, (○) that\n\n  ╭────────╮\n  │ ❯ draft │\n  ╰────────╯";
        Assert.Equal("idle", ScreenState.Read("grok", idle));
        Assert.Null(ScreenChoice.Keys(idle, "grok"));
    }

    [Fact]
    public void The_change_of_another_file_is_not_the_one_that_waits()
    {
        const string screen = "  Would you like to make the following edits?\n\n  Destination:\n  /code/shop/veg.txt\n\n› 1. Yes, proceed (y)";
        PendingCall Call(string text) => new("spawn_agent", JsonSerializer.SerializeToElement(text), "a");
        Assert.Null(Pending.Whole("codex", screen, [Call("ask a helper to change veg.txt")]));
        Assert.Null(Pending.Whole("codex", screen, [Call("*** Begin Patch\n*** Add File: otherveg.txt\n+x\n*** End Patch")]));
        Assert.NotNull(Pending.Whole("codex", screen, [Call("*** Begin Patch\n*** Add File: shop/veg.txt\n+x\n*** End Patch")]));
    }
}
