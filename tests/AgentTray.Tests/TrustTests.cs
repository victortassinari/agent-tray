using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

public sealed class TrustTests
{
    private static string Screen(int cursor, string question = "Trust this folder?") =>
        $"\n {question}\n\n /code/shop\n\n Files here can run code without asking. Learn more\n\n {(cursor == 0 ? "❯" : " ")} No, exit\n {(cursor == 1 ? "❯" : " ")} Yes, I trust this folder\n\n enter to confirm";

    [Fact]
    public void It_moves_to_yes_and_only_then_presses_enter()
    {
        int cursor = 0, enters = 0;
        Assert.True(TrustQuestion.Answer(() => Screen(cursor), down => cursor += down ? 1 : -1, () => { Assert.Equal(1, cursor); enters++; }));
        Assert.Equal(1, enters);
    }

    [Fact]
    public void Without_the_cursor_on_yes_nothing_is_accepted() => Assert.False(TrustQuestion.Answer(() => Screen(0), _ => { }, () => Assert.Fail("accepted")));

    [Theory]
    [InlineData("Do you want to run rm -rf?\n❯ 1. Yes\n  2. No")]
    [InlineData("> it asked: Trust this folder?\n\n❯ ")]
    [InlineData("")]
    public void Any_other_question_is_left_alone(string screen) => Assert.Null(TrustQuestion.Distance(screen));

    [Fact]
    public void The_older_wording_is_known() => Assert.Equal(0, TrustQuestion.Distance("Do you trust the files in this folder?\n\n❯ 1. Yes, proceed\n  2. No, exit"));
}
