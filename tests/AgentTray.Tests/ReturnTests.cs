using System.Text.Json;
using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

/// <summary>What was open comes back, and what could not is neither forgotten nor holds the others.</summary>
public sealed class ReturnTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-tray-").FullName;
    private readonly Store _store;
    public ReturnTests() => _store = new(Path.Combine(_dir, "data"));
    public void Dispose()
    {
        // The state may still be on its way to the disk.
        for (var i = 0; ; i++) try { Directory.Delete(_dir, true); return; } catch (Exception e) when (e is IOException or UnauthorizedAccessException && i < 20) { Thread.Sleep(100); }
    }

    private static CancellationToken End => TestContext.Current.CancellationToken;

    // ---------------------------------------------------------------- each step by itself

    [Theory]
    [InlineData("not json", "{\"conversations\":[]}")]
    [InlineData("{}", "{\"conversations\":[]}")]
    [InlineData("[]", "{\"conversations\":[]}")]
    [InlineData("{\"accounts\":[{\"id\":\"a\"}]}", "{}")]
    [InlineData("{\"accounts\":[1]}", "{\"conversations\":[]}")]
    [InlineData("", "")]
    public void An_odd_answer_of_the_courier_is_an_error_that_is_waited_for(string accounts, string conversations) =>
        Assert.Contains("not a list", Assert.Throws<InvalidOperationException>(() => Courier.Parse(accounts, conversations)).Message);

    [Fact]
    public async Task A_step_that_goes_wrong_does_not_stop_the_return()
    {
        var n = 0;
        Assert.True(await Hub.Until(() => ++n < 3 ? throw new KeyNotFoundException("odd") : Task.FromResult(true), TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(1), End));
        await Hub.Stage("the courier", () => throw new JsonException("odd"), _store, End);
        await Hub.Stage("the browser", () => throw new TaskCanceledException("of something else"), _store, End);
        Assert.Contains("restore, the courier", File.ReadAllText(_store.PathOf("agent-tray.log")));
        using var over = new CancellationTokenSource();
        over.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Hub.Stage("the network", () => Task.Delay(1000, over.Token), _store, over.Token)); // the program ends
    }

    // ---------------------------------------------------------------- the ones that did not come back

    [Fact]
    public async Task A_terminal_that_did_not_come_back_stays_in_the_list_until_it_is_forgotten()
    {
        SavedSession Of(string id) => new() { Id = id, Name = id, Folder = Path.Combine(_dir, id), SessionId = "no-such-conversation-" + id };
        var file = _store.PathOf("open.json");
        Store.Write(_store.PathOf("settings.json"), new Settings { AgentsFolder = _dir }, FileJson.Default.Settings);
        Store.Write(file, new OpenSnapshot { Boot = 1, Sessions = [Of("aaaaa1"), Of("aaaaa2")], Working = ["aaaaa1"] }, FileJson.Default.OpenSnapshot);
        using var hub = new Hub(_store); // not started: for it, nothing is open
        hub.NotBack([Of("aaaaa1")]);
        var now = DateTime.UtcNow;
        hub.Remember(now);
        hub.Remember(now.AddMinutes(2));
        hub.Remember(now.AddMinutes(4));
        var open = Store.Read(file, FileJson.Default.OpenSnapshot);
        Assert.Equal("aaaaa1", Assert.Single(open.Sessions).Id); // the other one was closed by the person
        Assert.Equal(["aaaaa1"], open.Missing);
        Assert.Equal(["aaaaa1"], open.Working);
        Assert.Equal("aaaaa1", Assert.Single(Store.Read(_store.PathOf("sessions.json"), FileJson.Default.ListSavedSession)).Id);

        using (var again = new Hub(_store)) // only Agent Tray restarted
        {
            again.Remember(now.AddMinutes(5));
            again.Remember(now.AddMinutes(7));
            Assert.Single(Store.Read(file, FileJson.Default.OpenSnapshot).Sessions);
            Assert.True((await again.Handle(new() { Command = "forget", Id = "aaaaa1" })).Ok);
            again.Remember(now.AddMinutes(8));
            Assert.Empty(Store.Read(file, FileJson.Default.OpenSnapshot).Sessions);
        }
    }

    [Fact]
    public void A_list_from_before_has_nobody_missing() => Assert.Empty(JsonSerializer.Deserialize("""{"boot":5,"sessions":[{"id":"a1b2c3"}]}""", FileJson.Default.OpenSnapshot)!.Missing);
}
