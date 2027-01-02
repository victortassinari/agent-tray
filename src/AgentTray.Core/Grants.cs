using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>
/// What the owner granted to an agent, in the data folder. agent.json is in the folder where the agent works, so the agent may write it: what is there is what
/// it asks for, and what it gets is never more than this.
/// </summary>
public sealed class Grant
{
    /// <summary>Null when nothing was granted yet: the agent was not seen before.</summary>
    public AgentConfig? Config { get; set; }
    /// <summary>The seal of what the owner already heard that it asks for beyond this, so that they hear it once, and grant that and nothing else.</summary>
    public string Told { get; set; } = "";
    /// <summary>Somebody made its folder by hand, and the owner did not say yes to it yet: it does nothing.</summary>
    public bool Waits { get; set; }
    /// <summary>The owner said no. It is not asked again; saving it on the computer still lets it work.</summary>
    public bool Denied { get; set; }
}

/// <summary>The agents that were there before a folder made by hand had to wait for the owner.</summary>
public sealed class KnownAgents { public List<string> Ids { get; set; } = []; }

internal static partial class Grants
{
    internal static AgentConfig Clone(AgentConfig c) => JsonSerializer.Deserialize(JsonSerializer.Serialize(c, FileJson.Default.AgentConfig), FileJson.Default.AgentConfig)!;

    /// <summary>For one whose grant cannot be read: the least, until the owner saves it.</summary>
    internal static AgentConfig Least(AgentConfig asked)
    {
        var c = Clone(asked);
        c.Permission = Permissions.Safe;
        c.ExtraArgs = [];
        return c;
    }

    /// <summary>What one that waits for the owner has: how it is shown, and nothing that works, listens or opens.</summary>
    internal static AgentConfig Stopped(AgentConfig asked) => new() { Name = asked.Name, Description = asked.Description, Group = asked.Group, Cli = asked.Cli, Permission = Permissions.Safe, Enabled = false };

    /// <summary>What an agent has when nothing at all was given to it, to tell what these settings have.</summary>
    internal static AgentConfig Nothing(AgentConfig asked) => new() { Enabled = false, Service = asked.Service is { Enabled: true } ? new() { Enabled = true, MessagesPerDay = 0, TokensPerDay = 0 } : null };

    /// <summary>
    /// What is asked for, with every field that would give more power left as it was granted, and those with their values, exactly as they are: who shows them
    /// uses <see cref="Brief"/> or <see cref="All"/>. Less power counts at once. The name is one of them, because it is how the owner knows who asks. The
    /// description, the model, the effort, the time limit and the text of the service give none, except for a model or an effort that is an option; nor does the
    /// group, unless the owner set groups apart (<paramref name="group"/>).
    /// </summary>
    internal static (AgentConfig Config, List<string> Wider) Weigh(AgentConfig asked, AgentConfig granted, bool group = false)
    {
        var (c, had, wider) = (Clone(asked), Clone(granted), new List<string>());
        void Hold(bool more, string what, Action back)
        {
            if (!more) return;
            wider.Add(what);
            back();
        }
        // Where one ends and the other begins is part of what they do.
        static string Word(string a) => a.Length > 0 && !a.Any(c => char.IsWhiteSpace(c) || c == '"') ? a : Deliveries.Quoted(a);
        static bool Same(string? a, string? b) => (string.IsNullOrWhiteSpace(a) ? null : a) == (string.IsNullOrWhiteSpace(b) ? null : b);

        Hold(asked.Name != had.Name, $"name ({asked.Name})", () => c.Name = had.Name);
        Hold(group && !asked.Group.Trim().Equals(had.Group.Trim(), StringComparison.OrdinalIgnoreCase), $"group ({(asked.Group.Length == 0 ? "none" : asked.Group)})", () => c.Group = had.Group);
        // The same permission is something else in another CLI, and the model belongs to it.
        Hold(asked.Cli != had.Cli, $"cli ({asked.Cli})", () => (c.Cli, c.Model, c.Effort) = (had.Cli, had.Model, had.Effort));
        Hold(Cli.IsOption(asked.Model) && !Same(asked.Model, had.Model), $"model ({asked.Model})", () => c.Model = had.Model);
        Hold(Cli.IsOption(asked.Effort) && !Same(asked.Effort, had.Effort), $"effort ({asked.Effort})", () => c.Effort = had.Effort);
        Hold(Permissions.Rank(asked.Permission) > Permissions.Rank(had.Permission), $"permission ({asked.Permission})", () => c.Permission = had.Permission);
        // Any option may open a door, and taking one away may too. Only the ones known to give permission can simply go.
        Hold(!asked.ExtraArgs.SequenceEqual(had.ExtraArgs) && !asked.ExtraArgs.SequenceEqual(Plain(had.ExtraArgs)), $"extraArgs ({string.Join(' ', asked.ExtraArgs.Select(Word))})", () => c.ExtraArgs = had.ExtraArgs);
        // Each server is a program that runs. Without a file, the ones of the person load, except for who serves others, who then has none.
        var serves = asked.Service is { Enabled: true };
        Hold(!Same(asked.McpConfig, had.McpConfig) && !(serves && Same(asked.McpConfig, null)), $"mcpConfig ({(Same(asked.McpConfig, null) ? "none" : asked.McpConfig)})", () => c.McpConfig = had.McpConfig);
        Hold(!Same(asked.Account, had.Account), $"account ({(Same(asked.Account, null) ? "none" : asked.Account)})", () => c.Account = had.Account);
        Hold(asked.Enabled && !had.Enabled, "enabled", () => c.Enabled = false);
        // Whoever writes there gives it orders, and its answers go there.
        Hold(asked.Inbox is { Conversation.Length: > 0 } box && (box.Conversation, box.Project) != (had.Inbox?.Conversation, had.Inbox?.Project), $"inbox ({asked.Inbox?.Conversation}, project {asked.Inbox?.Project})", () => c.Inbox = had.Inbox);
        if (asked.Browser is { Enabled: true } browser)
        {
            var before = had.Browser is { Enabled: true } ? had.Browser : null;
            Hold(before is null, browser.Port == 0 ? "browser" : $"browser (port {browser.Port})", () => c.Browser = had.Browser);
            Hold(before is not null && browser.Port != 0 && browser.Port != before.Port, $"browser.port ({browser.Port})", () => c.Browser!.Port = before!.Port);
        }
        Hold(had.DailyTokens > 0 && (asked.DailyTokens <= 0 || asked.DailyTokens > had.DailyTokens), $"dailyTokens ({(asked.DailyTokens <= 0 ? "no limit" : asked.DailyTokens)})", () => c.DailyTokens = had.DailyTokens);
        if (had.Service is { Enabled: true } limits)
        {
            Hold(!serves, "service (off)", () => c.Service = limits);
            Hold(serves && (asked.Service!.MessagesPerDay > limits.MessagesPerDay || asked.Service.TokensPerDay > limits.TokensPerDay), $"service (higher limits: {asked.Service?.MessagesPerDay} messages, {asked.Service?.TokensPerDay} tokens)",
                () => (c.Service!.MessagesPerDay, c.Service.TokensPerDay) = (Math.Min(c.Service.MessagesPerDay, limits.MessagesPerDay), Math.Min(c.Service.TokensPerDay, limits.TokensPerDay)));
        }
        return (c, wider);
    }

    /// <summary>The same for the same values, and for no others: a text that was cut or cleaned to be shown would not tell them apart.</summary>
    internal static string Seal(List<string> wider) => wider.Count == 0 ? "" : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(wider.Select(x => $"{x.Length}:{x}")))))[..32];

    /// <summary>For the history, the log and a line of the window.</summary>
    internal static string Brief(IEnumerable<string> wider) => string.Join(", ", wider.Select(x => Agent.Short(Secrets.Hide(Visible(x)), 300)));

    /// <summary>For who decides, at the computer: all of it, and what is known about its options.</summary>
    internal static string All(List<string> wider, AgentConfig asked)
    {
        var text = string.Join("\n", wider.Select(x => "- " + Visible(x)));
        if (!wider.Any(x => x.StartsWith("extraArgs "))) return text;
        var gives = Hub.PermissionOf(asked.ExtraArgs);
        return text + "\n" + (gives != Permissions.Safe ? Texts.T($"⚠️ These options give it the permission {gives}, whatever its permission says.", $"⚠️ Essas opções dão a ele a permissão {gives}, seja qual for a permissão escolhida.")
            : asked.ExtraArgs.FirstOrDefault(Loosens().IsMatch) is { } one ? Texts.T($"⚠️ This option looks like one that changes what it may do without asking: {Visible(one)}", $"⚠️ Esta opção parece mudar o que ele pode fazer sem perguntar: {Visible(one)}")
            : asked.ExtraArgs.Count == 0 ? Texts.T("It asks to run without the options that it has now.", "Ele pede para rodar sem as opções que tem agora.")
            : Texts.T("None of these options is one that Agent Tray knows to give more permission. The help of the CLI says what each one does.", "Nenhuma dessas opções é uma que o Agent Tray saiba que dá mais permissão. A ajuda do CLI diz o que cada uma faz."));
    }

    /// <summary>Not an answer, only a reason to look twice: each CLI has its own words, and new ones appear.</summary>
    [GeneratedRegex(@"bypass|danger|yolo|sandbox|approv|permission|allow|trust|full-auto|hooks", RegexOptions.IgnoreCase)] private static partial Regex Loosens();

    /// <summary>What a person would not see is written as its number, and so is a space that is not the usual one.</summary>
    internal static string Visible(string text) => string.Concat(text.EnumerateRunes().Select(r => r.Value != ' ' && (Rune.GetUnicodeCategory(r) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
        or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned or UnicodeCategory.SpaceSeparator
        || r.Value is 0x34F or 0x115F or 0x1160 or 0x2800 or 0x3164 or 0xFFA0 or (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF)) ? $"<U+{r.Value:X4}>" : r.ToString()));

    /// <summary>What two names have in common when a person would read them as the same: neither case, accents, spaces nor signs.</summary>
    internal static string Alike(string name) => string.Concat(string.Concat(name.EnumerateRunes().Select(r => r.ToString())).Normalize(NormalizationForm.FormKD).ToLowerInvariant().Where(char.IsLetterOrDigit));

    /// <summary>The options without the ones that give permission, with their values.</summary>
    private static List<string> Plain(List<string> args)
    {
        static bool Gives(params string[] some) => Hub.PermissionOf([.. some]) != Permissions.Safe;
        var r = new List<string>();
        for (var i = 0; i < args.Count; i++)
            if (Gives(args[i])) continue;
            else if (i + 1 < args.Count && args[i].StartsWith('-') && !args[i + 1].StartsWith('-') && Gives(args[i], args[i + 1])) i++;
            else r.Add(args[i]);
        return r;
    }
}
