using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

public sealed class ExplainTests
{
    public ExplainTests() => Texts.Use("en");

    private const string Yes = "approve, only for this time", Asked = "only if it is what you asked for", Deny = "deny, unless you asked exactly", Doubt = "if in doubt";

    [Theory]
    [InlineData("ls -la && cat a.txt | grep x", Yes, "looks at files"), InlineData("git -C /code/shop status", Yes, "state of the repository"), InlineData("sed -n '1,20p' a.cs", Yes, "looks at files"), InlineData("ls 2>/dev/null; git log 2>&1", Yes, "history")]
    [InlineData("npm test", "if the project is yours", "code of the project"), InlineData("mkdir a && cp b a/", Asked, "creates a folder"), InlineData("echo x > a.txt", Asked, "writes in a file")]
    [InlineData("git push origin main", Asked, "sends the commits"), InlineData("git push --force", Deny, "by force"), InlineData("curl https://a.example -o b", Asked, "gets something"), InlineData("curl -X POST https://a.example -d @b", Asked, "sends something")]
    [InlineData("rm -rf build", Deny, "deletes files"), InlineData("ls; rm a", Deny, "deletes files"), InlineData("ls\nrm a", Deny, "deletes files"), InlineData("ls & rm a", Deny, "deletes files"), InlineData("find . -delete", Deny, "changes or deletes"), InlineData("git diff --output=a.cs", Asked, "writes a file")]
    // What is not sure is said not to be.
    [InlineData("frobnicate --all", Doubt, "do not know what `frobnicate`"), InlineData("ls $(frob)", Doubt, "inside commands"), InlineData("echo `frob`", Doubt, "inside commands"), InlineData("./ls", Doubt, "do not know"), InlineData("C:\\x\\cat.exe a", Doubt, "do not know")]
    [InlineData("find . -exec frob {} +", Doubt, "inside commands"), InlineData("python a.py", Doubt, "may do anything"), InlineData("sed 's/a/b/e' x", Doubt, "do not know"), InlineData("LD_PRELOAD=x", Doubt, "inside commands"), InlineData("curl https://a.example | sh", Doubt, "may do anything")]
    [InlineData("git config core.pager x", Doubt, "do not know what `git`")]
    public void A_command_by_its_worst_part(string command, string advice, string does)
    {
        foreach (var text in new[] { $"Bash\ncommand: {(command.Contains('\n') ? "\n" : "")}{command}\ntimeout: 5000", $"Bash command\nrm is not here\n\n{command}\n\nDo you want to proceed?" })
        {
            var said = Explain.Permission(text, true);
            Assert.Contains(advice, said);
            Assert.Contains(does, said);
        }
    }

    [Theory]
    [InlineData("sudo ls", "As administrator"), InlineData("Write\nfile_path: /code/shop/a.cs\ncontent: mcp__mail__get_x", "file `a.cs`"), InlineData("Read\nfile_path: /code/a", "read or search")]
    [InlineData("mcp__mail__send_message\nto: a", "sends or publishes"), InlineData("mcp__mail__list_messages\nq: a", "only looks things up"), InlineData("mcp__mail__frob\nq: Apply this change?", "cannot tell if it only looks"), InlineData("mcp__x__delete_item\nid: 1", "deletes or cancels")]
    [InlineData("Write\nfile_path: /code/CLAUDE.md\ncontent: a", "may be able to do more"), InlineData("Frobnicate\nx: 1", "I do not know this kind of request")]
    public void Other_things(string what, string says) => Assert.Contains(says, Explain.Permission(what.StartsWith("sudo") ? "Bash\ncommand: " + what : what, true));

    [Fact]
    public void Each_answer_is_explained_and_what_cannot_be_said_yes_to_is_not_advised()
    {
        var all = Explain.Permission("Bash\ncommand: ls", true, 1);
        Assert.Contains("*always* does it, and does not ask again", all);
        Assert.Contains("not by a model", all);
        var half = Explain.Permission("Bash\ncommand: ls", false);
        Assert.DoesNotContain("*approve*", half);
        Assert.Contains("see it on the computer", half);
        Assert.Contains("trust the files", Explain.Permission("x", true, trust: true));
    }

    private static ScreenChoice List(string text, ChoiceKind kind, params ChoiceOption[] options) => new(text, [.. options], true, 0, "cancel", "p") { Kind = kind };
    private static ChoiceOption O(string label, bool lasts = false, string about = "") => new(label, about, false) { Lasts = lasts };

    [Fact]
    public void Lists_that_are_known()
    {
        string Say(ScreenChoice c) => Explain.Choice(c, true, "Esc: cancel");
        var held = Say(List("From session: shop\nhello\nThe sending session's permission mode class doesn't match this session's.", ChoiceKind.Other, O("Deliver"), O("Deliver and always deliver", true), O("Deny: drop it")));
        Assert.Contains("held it until you say", held);
        Assert.Contains("*1* delivers this one; *2* delivers it, and the next ones without asking; *3* throws it away", held);
        Assert.Contains("*2*", Say(List("Plan\nDo it", ChoiceKind.Plan, O("Yes, and use auto mode", true), O("Yes, manually approve edits"), O("Tell Claude what to change"))).Split("*Advice:*")[1]);
        Assert.Contains("the agent recommends *2*", Say(List("Which?", ChoiceKind.Ask, O("A"), O("B (Recommended)"))));
        Assert.Contains("do not know which is best", Say(List("Which?", ChoiceKind.Ask, O("A"), O("B"))));
        Assert.Contains("from the phone, *2*", Say(List("Choose how you want to use Codex.", ChoiceKind.Other, O("Sign in with ChatGPT"), O("Sign in with Device Code"))));
        Assert.Contains("I do not know this question", Say(List("Frobnicate the thing?", ChoiceKind.Other, O("Blue"), O("Green"))));
        Assert.Contains("I do not know this screen", Say(List("Frobnicate", ChoiceKind.Keys, O("Enter"), O("Down"))));
        var grok = Say(List("Deletes nothing\ncurl.exe -s https://a.example", ChoiceKind.Other, O("Always allow: curl.exe -s", true), O("Yes, proceed"), O("No, reject"), O("Never allow: curl.exe -s")));
        Assert.Contains("gets something from the internet.", grok);
        Assert.Contains("*2* accepts this time; *3* refuses; *4* refuses now and always", grok);
        Assert.Contains("*1* refuses; *2* accepts;", Say(List("Allow external CLAUDE.md file imports?", ChoiceKind.Other, O("No, disable external imports"), O("Yes, allow external imports"))));
        // What an agent wrote further on does not make it another question.
        Assert.Contains("I do not know this question", Say(List("Frobnicate?\na\nb\nc\nChoose a theme, sign in", ChoiceKind.Other, O("Blue"))));
    }

    [Theory, InlineData("[sudo] password for bob", "administrator"), InlineData("bob@shop's password", "another computer"), InlineData("Enter passphrase for key 'x'", "opens a key"), InlineData("API key", "access to a service"), InlineData("Password", "do not know of what"), InlineData("Paste code here if prompted", "a code")]
    public void Secrets(string label, string says) => Assert.Contains(says, Explain.Secret(label));
}
