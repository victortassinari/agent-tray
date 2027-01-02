using System.Text.RegularExpressions;
using AgentTray.Core;
using Xunit;

namespace AgentTray.Tests;

public sealed class HelpTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("agent-tray-").FullName;
    public void Dispose() => Directory.Delete(_home, true);
    private string At(params string[] parts) => Path.Combine([_home, .. parts, "agent-tray", "SKILL.md"]);

    /// <summary>Each command of the program, as it is written there.</summary>
    private static List<string> Commands()
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "Directory.Build.props"))) dir = Path.GetDirectoryName(dir)!;
        var source = File.ReadAllText(Path.Combine(dir, "src", "AgentTray.Cli", "Program.cs"));
        // What only the programs of Agent Tray ask of each other is not for people.
        var inside = Regex.Match(source, "^        case (.*) when !Ours\\(\\)", RegexOptions.Multiline).Groups[1].Value;
        Assert.NotEmpty(inside);
        return [.. Regex.Matches(source, "^        case (\"[a-z-]+\"(?: or \"[a-z-]+\")*):", RegexOptions.Multiline).SelectMany(m => Regex.Matches(m.Groups[1].Value, "\"([a-z-]+)\"").Select(x => x.Groups[1].Value)).Distinct().Where(c => c != "question-box" && !inside.Contains($"\"{c}\""))];
    }

    [Fact]
    public void Every_command_has_its_help()
    {
        var all = Commands();
        Assert.Contains("schedule", all);
        Assert.Contains("wall", all);
        Assert.DoesNotContain(all, c => Help.Of(c) is null);
        Assert.Null(Help.Of("nothing"));
        Assert.Null(Help.Of("on")); // `atray web on | off` is not a command called on
    }

    [Fact]
    public void The_help_of_one_has_only_what_is_its_own()
    {
        var schedule = Help.Of("schedule")!;
        foreach (var word in new[] { "--check <file>", "--remove <id>", "28,000", "--daily-tokens 200000", "every-2h" }) Assert.Contains(word, schedule);
        Assert.DoesNotContain("atray activity", schedule);
        Assert.DoesNotContain("The web panel", Help.Of("connect"));
        Assert.Contains("--timeout", Help.Of("result"));
        Assert.Contains("--permission", Help.Of("new-agent"));
        Assert.Equal(Help.Of("show"), Help.Of("close"));
    }

    [Theory]
    [InlineData("schedule --help", true), InlineData("walls -h", true), InlineData("web allow --help", true), InlineData("send a1b2c3 what does this do --help", false), InlineData("ask shop run it with --help", false), InlineData("list", false)]
    [InlineData("schedule shop 30m --help", true), InlineData("schedule --remove x1 --help", true), InlineData("close a1b2c3 -h", true), InlineData("web revoke all -h", true), InlineData("send a1b2c3 --help", true), InlineData("quit --help", true)]
    public void A_text_with_help_in_it_is_still_a_text(string line, bool wanted) => Assert.Equal(wanted, Help.Wanted(line.Split(' ')));

    [Fact]
    public void The_skill_is_put_kept_up_to_date_and_taken_away()
    {
        Skill.Refresh(_home); // nobody asked for it
        Assert.Empty(Directory.EnumerateFileSystemEntries(_home));
        Assert.Equal(3, Skill.Install(_home).Count);
        string[] all = [At(".claude", "skills"), At(".agents", "skills"), At(".gemini", "config", "skills")];
        Assert.All(all, f => Assert.Equal(Skill.Text, File.ReadAllText(f)));
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(all[2])!, ".installed-by-agent-tray"), "cut in the middle");
        Skill.Refresh(_home);
        Assert.DoesNotContain("changed", Skill.Where(_home)[2]);
        // One of an older version, as Agent Tray left it, and one that a person changed.
        File.WriteAllText(all[0], "older\n");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(all[0])!, ".installed-by-agent-tray"), Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("older\n"u8)));
        File.AppendAllText(all[1], "\nmine");
        Skill.Refresh(_home);
        Assert.Equal(Skill.Text, File.ReadAllText(all[0]));
        Assert.EndsWith("mine", File.ReadAllText(all[1]));
        Assert.Contains("changed", Skill.Install(_home)[1]);
        Assert.Contains("changed by you", Skill.Where(_home)[1]);
        Skill.Remove(_home);
        Assert.Equal([false, true, false], all.Select(File.Exists));
    }

    /// <summary>It is read into every conversation that uses it, and its description into all of them.</summary>
    [Fact]
    public void The_skill_is_short_and_only_names_what_exists()
    {
        Assert.InRange(Skill.Text.Length, 1000, 6500);
        Assert.InRange(Regex.Match(Skill.Text, "^description: (.*)$", RegexOptions.Multiline).Groups[1].Length, 100, 500);
        Assert.DoesNotContain(Regex.Matches(Skill.Text, "(?<=atray )[a-z-]+").Select(m => m.Value), c => c != "help" && Help.Of(c) is null);
    }
}
