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
}
