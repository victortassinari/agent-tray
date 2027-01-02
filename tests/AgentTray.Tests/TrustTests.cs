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
        Assert.True(TrustQuestion.Answer(() => Screen(cursor), down => cursor += down ? 1 : -1, () => { Assert.Equal(1, cursor); enters++; }, () => Assert.Fail("typed")));
        Assert.Equal(1, enters);
    }

    [Fact]
    public void Without_the_cursor_on_yes_nothing_is_accepted() => Assert.False(TrustQuestion.Answer(() => Screen(0), _ => { }, () => Assert.Fail("accepted"), () => Assert.Fail("accepted")));

    [Theory]
    [InlineData("Do you want to run rm -rf?\n❯ 1. Yes\n  2. No")]
    [InlineData("> it asked: Trust this folder?\n\n❯ ")]
    [InlineData("")]
    public void Any_other_question_is_left_alone(string screen) => Assert.Null(TrustQuestion.Distance(screen));

    private const string Agy = "Accessing workspace:\n\nC:\\code\\shop\n\nDo you trust the contents of this project?\n\nAntigravity CLI requires permission to read, edit, and execute files\nhere.\n\n{0} Yes, I trust this folder\n{1} No, exit\n\n  ↑/↓ navigate · enter confirm\n\n          auto · Gemini Neon · medium";
    private const string Grok = "  ~/code/shop\n\n      Do you trust the contents of this directory?\n\n           C:\\code\\shop\n\n Grok Build may run or modify contents in this directory,\n      posing security risks.\n\n   Yes, proceed                 y\n   No, quit                     n\n\n\n               Grok Build  2.0.31 [unified]";

    [Theory, InlineData(0), InlineData(1)]
    public void Antigravity_is_answered_on_its_yes(int cursor)
    {
        var enters = 0;
        Assert.True(TrustQuestion.Answer(() => string.Format(Agy, cursor == 0 ? ">" : " ", cursor == 1 ? ">" : " "), down => cursor += down ? 1 : -1, () => { Assert.Equal(0, cursor); enters++; }, () => Assert.Fail("typed")));
        Assert.Equal(1, enters);
    }

    [Fact]
    public void Grok_is_answered_with_its_key()
    {
        var typed = 0;
        Assert.True(TrustQuestion.Answer(() => Grok, _ => Assert.Fail("moved"), () => Assert.Fail("enter"), () => typed++));
        Assert.Equal(1, typed);
    }

    [Theory]
    [InlineData("Do you trust the contents of this directory?\n  Yes, proceed   y")] // not all of it is there
    [InlineData("Do you trust the contents of this directory?\n  Yes, proceed   y\n  No, quit   n\n\n that is what it asked\n\n ❯ \n  Shift+Tab:mode\n Grok")] // a text about it
    [InlineData("Run rm -rf?\n  Yes, proceed   y\n  No, quit   n")]
    public void Nothing_else_gets_a_key(string screen) => Assert.False(TrustQuestion.Answer(() => screen, _ => Assert.Fail("moved"), () => Assert.Fail("enter"), () => Assert.Fail("typed")));

    [Fact]
    public void The_older_wording_is_known() => Assert.Equal(0, TrustQuestion.Distance("Do you trust the files in this folder?\n\n❯ 1. Yes, proceed\n  2. No, exit"));
}
