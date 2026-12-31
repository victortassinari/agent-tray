using System.Text.Json;

namespace AgentTray.Core;

/// <summary>
/// What the owner granted to an agent, in the data folder. agent.json is in the folder where the agent works, so the agent may write it: what is there is what
/// it asks for, and what it gets is never more than this.
/// </summary>
public sealed class Grant
{
    /// <summary>Null when nothing was granted yet: the agent was not seen before.</summary>
    public AgentConfig? Config { get; set; }
    /// <summary>What the owner already heard that it asks for beyond this, so that they hear it once.</summary>
    public string Told { get; set; } = "";
}

internal static class Grants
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

    /// <summary>
    /// What is asked for, with every field that would give more power left as it was granted, and the names of those. Less power counts at once. The name, the
    /// description, the group, the model, the effort, the time limit and the text of the service give none, except for a model or an effort that is an option.
    /// </summary>
    internal static (AgentConfig Config, List<string> Wider) Weigh(AgentConfig asked, AgentConfig granted)
    {
        var (c, had, wider) = (Clone(asked), Clone(granted), new List<string>());
        void Hold(bool more, string what, Action back)
        {
            if (!more) return;
            wider.Add(Agent.Short(Secrets.Hide(new(what.Where(x => !char.IsControl(x)).ToArray())), 300)); // an agent may have written it
            back();
        }
        static bool Same(string? a, string? b) => (string.IsNullOrWhiteSpace(a) ? null : a) == (string.IsNullOrWhiteSpace(b) ? null : b);

        // The same permission is something else in another CLI, and the model belongs to it.
        Hold(asked.Cli != had.Cli, $"cli ({asked.Cli})", () => (c.Cli, c.Model, c.Effort) = (had.Cli, had.Model, had.Effort));
        Hold(Cli.IsOption(asked.Model) && !Same(asked.Model, had.Model), $"model ({asked.Model})", () => c.Model = had.Model);
        Hold(Cli.IsOption(asked.Effort) && !Same(asked.Effort, had.Effort), $"effort ({asked.Effort})", () => c.Effort = had.Effort);
        Hold(Permissions.Rank(asked.Permission) > Permissions.Rank(had.Permission), $"permission ({asked.Permission})", () => c.Permission = had.Permission);
        // Any option may open a door, and taking one away may too. Only the ones known to give permission can simply go.
        Hold(!asked.ExtraArgs.SequenceEqual(had.ExtraArgs) && !asked.ExtraArgs.SequenceEqual(Plain(had.ExtraArgs)), $"extraArgs ({string.Join(' ', asked.ExtraArgs)})", () => c.ExtraArgs = had.ExtraArgs);
        // Each server is a program that runs. Without a file, the ones of the person load, except for who serves others, who then has none.
        var serves = asked.Service is { Enabled: true };
        Hold(!Same(asked.McpConfig, had.McpConfig) && !(serves && Same(asked.McpConfig, null)), $"mcpConfig ({(Same(asked.McpConfig, null) ? "none" : asked.McpConfig)})", () => c.McpConfig = had.McpConfig);
        Hold(!Same(asked.Account, had.Account), $"account ({(Same(asked.Account, null) ? "none" : asked.Account)})", () => c.Account = had.Account);
        Hold(asked.Enabled && !had.Enabled, "enabled", () => c.Enabled = false);
        // Whoever writes there gives it orders, and its answers go there.
        Hold(asked.Inbox is { Conversation.Length: > 0 } box && (box.Conversation, box.Project) != (had.Inbox?.Conversation, had.Inbox?.Project), $"inbox ({asked.Inbox?.Conversation})", () => c.Inbox = had.Inbox);
        if (asked.Browser is { Enabled: true } browser)
        {
            var before = had.Browser is { Enabled: true } ? had.Browser : null;
            Hold(before is null, "browser", () => c.Browser = had.Browser);
            Hold(before is not null && browser.Port != 0 && browser.Port != before.Port, $"browser.port ({browser.Port})", () => c.Browser!.Port = before!.Port);
        }
        if (had.Service is { Enabled: true } limits)
        {
            Hold(!serves, "service (off)", () => c.Service = limits);
            Hold(serves && (asked.Service!.MessagesPerDay > limits.MessagesPerDay || asked.Service.TokensPerDay > limits.TokensPerDay), "service (higher limits)",
                () => (c.Service!.MessagesPerDay, c.Service.TokensPerDay) = (Math.Min(c.Service.MessagesPerDay, limits.MessagesPerDay), Math.Min(c.Service.TokensPerDay, limits.TokensPerDay)));
        }
        return (c, wider);
    }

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
