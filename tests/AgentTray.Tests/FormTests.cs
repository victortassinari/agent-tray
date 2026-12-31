using System.Text.Json;
using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

public sealed class FormTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("atray").FullName;
    private readonly Store _store;
    private readonly List<string> _keys = [], _said = [];
    private readonly string[]? _options;
    private bool _open, _over;
    private int _cursor, _at; // 0 the field, 1 Accept, 2 Decline
    private string _value = "not set", _more = "  … (+18 more lines)";
    private string? _answer;

    public FormTests() : this(["Just this once", "For this session", "Always"]) { }
    private FormTests(string[]? options) { _store = new(_root); _options = options; }
    public void Dispose() => Directory.Delete(_root, true);

    /// <summary>As Claude Code 2.1 draws it and answers to each key.</summary>
    private string Screen()
    {
        if (_over) return "● done";
        var far = new string(' ', 28);
        string Mark(int at) => _at == at ? "❯" : " ";
        var field = _options is null ? far + _value : !_open ? far + (_at == 0 ? "▸ " : "") + _value
            : far + "▾\n" + string.Join('\n', _options.Select((o, i) => $"{far}{(i == _cursor ? "❯" : " ")} ◯ {o}"));
        return $"""
            ● Calling mail…
            {new string('─', 40)} Shop ─
              MCP server “mail” requests your input

              To: a@b.example
            {_more}

              {Mark(0)} Allow claude-code to use send_message for this …*:
            {field}

              {Mark(1)} Accept  {Mark(2)} Decline

              ↑/↓ to navigate · backspace to unset · esc to
              cancel
            """;
    }

    private void Key(string key)
    {
        _keys.Add(key);
        switch (key)
        {
            case "Right": _open = _at == 0 && _options is not null; break;
            case "Space" when _open: (_value, _open) = (_options![_cursor], false); break;
            case "Space": _value = _value == "Yes" ? "No" : "Yes"; break;
            case "Down" when _open && _cursor < _options!.Length - 1: _cursor++; break;
            case "Up" when _open && _cursor > 0: _cursor--; break;
            case "Down": (_at, _open) = ((_at + 1) % 3, false); break;
            case "Up": (_at, _open) = ((_at + 2) % 3, false); break;
            case "Enter" when _at == 2: (_answer, _over) = ("decline", true); break;
            case "Enter" when _at == 1 && _value != "not set": (_answer, _over) = (_value, true); break;
        }
    }

    private bool Choose(string print, int option) => ScreenChoice.Answer(Screen, _ => Key("arrow"), () => Key("Enter"), () => { _answer = "cancel"; _over = true; }, print, option, 1, key: Key);

    [Theory, InlineData(1, "Just this once"), InlineData(4, "decline"), InlineData(0, "cancel")]
    public void It_accepts_or_declines(int option, string answer)
    {
        Assert.Null(ServerForm.Read(Screen())!.Asked(null)); // the list is closed
        Assert.True(Choose(ScreenChoice.Keys(Screen())!.Print, ScreenChoice.Opens));
        Assert.True(Choose(ServerForm.Read(Screen())!.Print, option));
        Assert.Equal(answer, _answer);
    }

    [Theory, InlineData(2), InlineData(3), InlineData(5), InlineData(-1)]
    public void What_is_for_more_than_this_time_is_not_chosen(int option)
    {
        Key("Right");
        Assert.False(Choose(ServerForm.Read(Screen())!.Print, option));
        Assert.Equal(["Right"], _keys);
    }

    [Theory, InlineData(1, "Yes"), InlineData(2, "decline")]
    public void A_yes_or_no_is_the_same(int option, string answer)
    {
        using var t = new FormTests(null);
        Assert.Equal(2, ServerForm.Read(t.Screen())!.Asked("all")!.Options.Count);
        Assert.True(t.Choose(ServerForm.Read(t.Screen())!.Print, option));
        Assert.Equal(answer, t._answer);
    }

    [Fact]
    public void One_that_changed_gets_nothing()
    {
        Key("Right");
        var print = ServerForm.Read(Screen())!.Print;
        _more = "  Cc: c@d.example";
        Assert.False(Choose(print, 1));
        Assert.Equal(["Right"], _keys);
    }

    [Theory, InlineData("    Name*:\n                            ▸ not set"), InlineData("  ❯ other")]
    public void One_with_more_to_fill_in_is_not_this(string more)
    {
        _more = more;
        Assert.Null(ServerForm.Read(Screen()));
    }

    private Approvals Make(params string[] tools) => new(_store)
    {
        Where = () => new() { Account = "phone", Conversation = "home" }, Grace = TimeSpan.Zero, Screen = _ => Screen(), Look = l => _over ? null : l,
        Calls = _ => [.. tools.Select((t, i) => new PendingCall(t, JsonDocument.Parse("""{"to":"a@b.example","body":"all of the letter"}""").RootElement, $"c{i}"))],
        Send = (project, _, text, _) => { lock (_said) _said.Add($"{project}\n{text}"); return Task.FromResult(Handover.Sent); },
        Press = (_, _, _) => false, Choose = (_, print, option) => Choose(print, option),
    };

    private static readonly LiveSession Stopped = new() { Pid = 7, TrayId = "abc123", Cli = "claude", Name = "Shop", Status = "waiting", Folder = "/", Args = [], StatusAt = 5 };
    private int Said { get { lock (_said) return _said.Count; } }
    private string Id { get { lock (_said) return _said[^1].Split('\n')[0].Split(' ')[^1]; } }
    private static async Task Until(Func<bool> done) { for (var i = 0; i < 500 && !done(); i++) await Task.Delay(10, TestContext.Current.CancellationToken); Assert.True(done()); }
    private static Incoming Message(string text, string? authority, string id) => Incoming.Read(JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["id"] = id, ["authority"] = authority, ["conversation"] = "home", ["account"] = "phone", ["text"] = text, ["for"] = new Dictionary<string, string> { ["agent"] = "*", ["project"] = "home" },
    }))!.Value;

    [Fact]
    public async Task The_owner_sees_all_of_it_and_accepts_from_far()
    {
        var a = Make("mcp__mail__send_message");
        await a.Watch([Stopped]);
        await a.Watch([Stopped]);
        Assert.Equal(1, Said);
        Assert.Contains("all of the letter", _said[0]);
        Assert.Contains("*1*. Accept: Just this once", _said[0]);
        Assert.Contains("*4*. Decline", _said[0]);
        var id = Id;
        Assert.True(a.Take(Message(id + " 1", null, "m1"))); // forwarded, or nobody knows who
        Assert.True(a.Take(Message(id + " 1", "execute", "m2")));
        await Until(() => Said == 2);
        Assert.Null(_answer);
        Assert.True(a.Take(Message(id + " 1", "owner", "m3")));
        await Until(() => Said == 3);
        Assert.Equal("Just this once", _answer);
    }

    [Theory, InlineData("mcp__other__send_message"), InlineData("mcp__mail__send_message", "mcp__mail__send_message")]
    public async Task What_is_cut_and_not_in_the_record_is_not_accepted(params string[] tools)
    {
        var a = Make(tools);
        await a.Watch([Stopped]);
        Assert.DoesNotContain("all of the letter", _said[0]);
        Assert.True(a.Take(Message(Id + " 1", "owner", "m1")));
        await Until(() => Said == 2);
        Assert.Null(_answer);
        Assert.True(a.Take(Message(_said[0].Split('\n')[0].Split(' ')[^1] + " 0", "owner", "m2")));
        await Until(() => Said == 3);
        Assert.Equal("cancel", _answer);
    }

    [Fact]
    public async Task One_that_is_not_known_is_answered_key_by_key()
    {
        _more = "    Name*:\n                            ▸ not set";
        var a = Make();
        await a.Watch([Stopped]);
        Assert.Contains("*4*. →", _said[0]);
        Assert.True(a.Take(Message(Id + " 4", "owner", "m1")));
        await Until(() => Said == 2);
        Assert.Equal(["Right"], _keys);
        await Task.Delay(1100, TestContext.Current.CancellationToken);
        await a.Watch([Stopped]);
        Assert.Contains("◯ Just this once", _said[^1]);
    }
}
