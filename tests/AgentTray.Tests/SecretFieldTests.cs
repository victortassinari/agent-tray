using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

public sealed class SecretFieldTests : IDisposable
{
    private const string Value = "Xy-9secretvalue";
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-tray-").FullName;
    private readonly Store _store;
    public SecretFieldTests() { _store = new(Path.Combine(_dir, "data")); Texts.Use("en"); }
    public void Dispose() { for (var i = 0; ; i++) try { Directory.Delete(_dir, true); return; } catch (IOException) when (i < 20) { Thread.Sleep(100); } }

    /// <summary>The cursor is at the end of the line that has the mark, where the mark was.</summary>
    private static SecretField? Read(string cli, string marked)
    {
        var lines = marked.Split('\n');
        var at = Array.FindIndex(lines, l => l.Contains('¦'));
        return SecretField.Read(cli, marked.Replace("¦", ""), (lines[at].IndexOf('¦'), at > 0 ? lines[at - 1] : "", lines[at].Replace("¦", "")));
    }

    [Theory]
    [InlineData("shell", "Last login: today\nbob@shop's password: ¦", "bob@shop's password")]
    [InlineData("shell", "$ sudo ls\n[sudo] password for bob: ¦\n\n", "[sudo] password for bob")]
    [InlineData("shell", "Enter passphrase for key 'C:\\keys\\id': ¦", "Enter passphrase for key 'C:\\keys\\id'")]
    [InlineData("shell", "[sudo] senha para bob: ¦", "[sudo] senha para bob")]
    [InlineData("claude", " Browser didn't open? Use the url below to sign in\n\n https://x.dev/a\n\n Paste code here if prompted > ¦", "Paste code here if prompted")]
    [InlineData("codex", "  Use your own OpenAI API key\n\n  Paste or type your API key below\n\n  ╭──────────╮\n  │ ¦         │\n  ╰──────────╯\n  Press Enter to save", "Paste or type your API key below")]
    [InlineData("opencode", "  ┃  API key\n  ┃\n  ┃  ¦API key\n  ┃\n  ┃  enter submit", "API key")]
    public void Knows_a_field_for_a_secret(string cli, string screen, string label) => Assert.Equal(label, Read(cli, screen)?.Label);

    [Theory]
    [InlineData("shell", "PS C:\\code> ¦")]
    [InlineData("shell", "PS C:\\my code> ¦")]
    [InlineData("shell", "~/token> ¦")]
    [InlineData("shell", "the password: hunter22 is wrong\n$ ¦")]
    [InlineData("shell", "bob@shop's password: ab¦")] // someone writes there
    [InlineData("shell", "password:¦ hidden")]
    [InlineData("claude", "  Paste your API key:\n\n────────────\n❯ ¦\n────────────")] // the model said it, and this is where the person talks
    [InlineData("claude", "────────────\n❯ my password: ¦\n────────────")]
    [InlineData("claude", "────────────\n❯ login:\n  my password: ¦\n────────────\n  ? for shortcuts")]
    [InlineData("shell", "a.ts(3,5): error TS2322: Type 'string' is not assignable to type 'Token'.\n❯ ¦")]
    [InlineData("shell", "Enter your password\n¦")]
    [InlineData("codex", "  Enter your password\n\n› ¦\n\n  gpt · ~/shop")]
    public void Nothing_else_is_one(string cli, string screen) => Assert.Null(Read(cli, screen));

    [Fact]
    public void It_types_only_in_that_field()
    {
        var line = "password: ";
        var (typed, echoes) = (new List<string>(), false);
        Filled Go(string print) => SecretField.Fill("shell", () => line, () => (line.Length, "", line), t => { typed.Add(t); if (echoes) line = "$ " + t; return true; }, () => { typed.Add("Enter"); return true; }, print, Value, 0);
        var print = Read("shell", "password: ¦")!.Print;
        Assert.Equal(Filled.Yes, Go(print));
        Assert.Equal([Value, "Enter"], typed);
        typed.Clear();
        line = "passphrase: ";
        Assert.Equal(Filled.No, Go(print));
        line = "$ ";
        Assert.Equal(Filled.No, Go(print));
        Assert.Empty(typed);
        (line, echoes) = ("password: ", true); // it gave up in between, and a shell got it
        Assert.Equal(Filled.Left, Go(print));
        Assert.Equal([Value], typed);
    }

    [Theory]
    [InlineData("code: ", "code: @", true), InlineData("code: ", "code: ", true), InlineData("code: ", "code: ******", true)] // it shows it, or not, or a mark for each
    [InlineData("code: ", "code: Xy-9sec\nretvalue", true)] // in two lines
    [InlineData("code: ", "code:\nbye\n$ @", false), InlineData("code: ", "code:\n$ Xy-9sec\nretvalue", false), InlineData("code: ", "$ @", false)]
    public void Enter_only_while_it_still_asks(string before, string after, bool enters)
    {
        var (shown, entered) = (before, false);
        var got = SecretField.Fill("shell", () => shown, () => shown == before ? (before.Length, "", before) : (0, "", shown.Split('\n')[^1]), t => { shown = after.Replace("@", t); return true; }, () => entered = true, Read("shell", "code: ¦")!.Print, Value, 0);
        Assert.Equal((enters ? Filled.Yes : Filled.Left, enters), (got, entered));
    }

    /// <summary>As the courier does it.</summary>
    private static string Close(string key, string text, bool alone = false)
    {
        using var theirs = ECDiffieHellman.Create();
        theirs.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
        using var ours = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var spki = ours.ExportSubjectPublicKeyInfo();
        var k = HKDF.DeriveKey(HashAlgorithmName.SHA256, ours.DeriveRawSecretAgreement(theirs.PublicKey), 32, spki, Encoding.ASCII.GetBytes("whatsapp-agent-courier sealed 1"));
        var (nonce, tag) = (RandomNumberGenerator.GetBytes(12), new byte[16]);
        var plain = Encoding.UTF8.GetBytes((alone ? JsonSerializer.Serialize(new { text, alone }) : JsonSerializer.Serialize(new { text })).PadRight(256));
        var body = new byte[plain.Length];
        using (var gcm = new AesGcm(k, 16)) gcm.Encrypt(nonce, plain, body, tag);
        return Convert.ToBase64String([.. spki, .. nonce, .. tag, .. body]);
    }

    [Fact]
    public void Only_its_own_key_opens_it()
    {
        using var one = new Seal();
        using var two = new Seal();
        var box = Close(one.Public, "ç 🔒 value", true);
        Assert.Equal(("ç 🔒 value", true), one.Open(box));
        Assert.Null(two.Open(box));
        foreach (var bad in new[] { "", "x", "AAAA", box[..^8] + "AAAAAAA=" }) Assert.Null(one.Open(bad));
    }

    private readonly List<(string Project, string Text)> _said = [];
    private readonly List<(string Text, string Key)> _asked = [];
    private readonly List<string> _typed = [];
    private string _screen = "bob@shop's password: ";
    private int _n;
    private static readonly LiveSession Shop = new() { Pid = 7, Cli = "shell", Folder = "C:\\shop", Args = [], TrayId = "aaaaaa", Name = "Shop" };
    private Approvals Make(Func<Handover>? courier = null) => new(_store)
    {
        Where = () => new() { Account = "phone", Conversation = "home" }, Grace = TimeSpan.Zero,
        Send = (project, to, text, _) => { Assert.Null(to); lock (_said) _said.Add((project, text)); return Task.FromResult(Handover.Sent); },
        SendSealed = (project, text, key) => { if (courier?.Invoke() is { } how and not Handover.Sent) return Task.FromResult(how); lock (_said) { _said.Add((project, text)); _asked.Add((text, key)); } return Task.FromResult(Handover.Sent); },
        Caret = _ => (_screen.Length, "", _screen), Fill = (_, print, value) => { if (SecretField.Read("shell", _screen, (_screen.Length, "", _screen))?.Print != print) return Filled.No; _typed.Add(value); return Filled.Yes; },
    };
    private Task Look(Approvals a) => a.Fields([(Shop, _screen)]);
    private string Id { get { lock (_said) return _said.Last(s => s.Project.StartsWith("request ")).Project[^4..]; } }
    private Incoming Answer(string text, string? authority = "owner", bool alone = false, bool erased = false, string conversation = "home", string? id = null, string? key = null, bool forwarded = false) => Incoming.Read(JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["id"] = $"m{++_n}", ["authority"] = authority, ["conversation"] = conversation, ["account"] = "phone", ["text"] = "🔒", ["sealed"] = Close(key ?? _asked[^1].Key, text, alone), ["erased"] = erased, ["forwarded"] = forwarded,
        ["for"] = new Dictionary<string, string> { ["agent"] = "Agent Tray", ["project"] = "request " + (id ?? Id) },
    }))!.Value;
    private async Task<string> Say(Approvals a, Incoming m)
    {
        int before;
        lock (_said) before = _said.Count;
        a.Sealed(m);
        for (var i = 0; i < 300; i++) { lock (_said) if (_said.Count > before) return _said[^1].Text; await Task.Delay(10, TestContext.Current.CancellationToken); }
        throw new TimeoutException();
    }

    [Fact]
    public async Task The_owner_answers_it_and_nothing_of_it_stays()
    {
        var a = Make();
        await Look(a);
        await Look(a);
        await Look(a);
        var (text, _) = Assert.Single(_asked);
        Assert.Contains("bob@shop's password", text);
        Assert.Contains("Shop", text);
        var said = await Say(a, Answer(Value, erased: true));
        Assert.Contains("typed in the program", said);
        Assert.Contains("already deleted", said);
        Assert.Equal([Value], _typed);
        Assert.Contains("does not wait", await Say(a, Answer(Value, erased: false))); // one answer
        Assert.Contains("delete your message now", _said[^1].Text);
        Assert.DoesNotContain(_said, s => s.Text.Contains(Value));
        foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) Assert.DoesNotContain(Value, Store.ReadShared(f));
        Assert.Single(_typed);
    }

    [Fact]
    public async Task By_its_name_too_and_a_field_that_comes_back_asks_with_another_key()
    {
        var a = Make();
        await Look(a); await Look(a);
        var (id, key) = (Id, _asked[0].Key);
        await Say(a, Answer($"{id.ToUpperInvariant()} {Value}"));
        Assert.Equal([Value], _typed);
        _screen = "$ ";
        await Look(a);
        _screen = "bob@shop's password: ";
        await Look(a); await Look(a);
        Assert.Equal(2, _asked.Count);
        Assert.NotEqual(key, _asked[1].Key);
        Assert.NotEqual(id, Id);
        Assert.Contains("does not wait", await Say(a, Answer(Value, id: id, key: key)));
        Assert.Contains("does not wait", await Say(a, Answer(Value, key: key))); // closed with the key of another
        _screen = "passphrase: "; // it changed, and was not looked at yet
        Assert.Contains("does not wait", await Say(a, Answer(Value)));
        Assert.Single(_typed);
    }

    [Fact]
    public async Task Nobody_else_and_nothing_that_is_another_answer()
    {
        var a = Make();
        await Look(a); await Look(a);
        foreach (var who in new[] { "execute", "read", "guest" }) Assert.Contains("Only the owner", await Say(a, Answer(Value, who)));
        var before = _said.Count;
        a.Sealed(Answer(Value, null));
        a.Sealed(Answer(Value, null, forwarded: true));
        a.Sealed(Answer(Value, conversation: "other"));
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(before, _said.Count);
        foreach (var word in new[] { "sim", "Ok.", "2", "v2.3", Value }) Assert.Contains("did not use it", await Say(a, Answer(word, alone: true)));
        Assert.Contains("still waits", await Say(a, Answer("não")));
        Assert.Contains("no text", await Say(a, Answer("")));
        Assert.Contains("more than one line", await Say(a, Answer("a\nb")));
        Assert.Empty(_typed);
        Assert.Equal("request " + Id, _said[^1].Project); // what quotes it is closed too
        Assert.Contains("typed in", await Say(a, Answer(Value)));
        Assert.Equal([Value], _typed);
    }

    [Fact]
    public async Task Where_others_read_it_is_not_asked_for()
    {
        var a = Make(() => Handover.Refused);
        await Look(a); await Look(a); await Look(a);
        Assert.Contains("other people", Assert.Single(_said).Text);
        var old = Make(() => throw new CourierUnsealed());
        await Look(old); await Look(old); await Look(old);
        Assert.Equal(2, _said.Count);
        Assert.Contains("updated", _said[^1].Text);
    }

    [Fact]
    public void No_agent_gets_one()
    {
        var m = Answer(Value, key: new Seal().Public, id: "bcd2");
        Assert.Equal("🔒", m.Words);
        Assert.DoesNotContain(Value, m.Message.Text);
    }
}
