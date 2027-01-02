using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

public sealed class SpeechTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-tray-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Theory]
    [InlineData("pode mandar o resumo?", true), InlineData("sim", true), InlineData("Não", true), InlineData("could you send the summary please?", false), InlineData("yes", false), InlineData("atualiza a página", true)]
    [InlineData("ok", null), InlineData("1", null), InlineData("", null), InlineData("approve kfm7", null), InlineData("sim kfm7", null), InlineData("deploy", null)]
    [InlineData("olha isso: ```the build is broken and you should not use it``` o que foi?", true), InlineData("no", null), InlineData("do it", false)]
    public void The_language_of_a_message(string text, bool? portuguese) => Assert.Equal(portuguese, Speech.Of(text));

    [Fact]
    public void Most_of_the_last_messages_say_it_and_only_the_owner_counts()
    {
        var store = new Store(Path.Combine(_dir, "data"));
        var n = 0;
        Incoming Say(string text, string? authority = "owner", string conversation = "home") => new("phone", conversation, authority, null, null, null, text, new() { Id = $"m{++n}" });
        var s = new Speech(store);
        Assert.Null(s.In("phone", "home"));
        foreach (var t in new[] { "pode mandar", "quero ver isso", "está bom" }) s.Hear(Say(t));
        s.Hear(Say("what is this?")); // one that was pasted
        foreach (var other in new[] { "execute", null }) for (var i = 0; i < 6; i++) s.Hear(Say("what is this?", other));
        s.Hear(Say("what is this?") with { Forwarded = true });
        Assert.True(s.In("phone", "home"));
        Assert.Null(s.In("phone", "other"));
        var file = File.ReadAllText(store.PathOf("speech.json"));
        Assert.DoesNotContain("mandar", file);
        s = new(store); // also after a restart
        Assert.True(s.In("phone", "home"));
        foreach (var t in new[] { "what is this?", "send it to me please" }) s.Hear(Say(t));
        Assert.False(s.In("phone", "home"));
    }
}
