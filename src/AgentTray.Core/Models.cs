using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentTray.Core;

/// <summary>User settings, in <c>settings.json</c>. Everything has a default, so the file may be missing or partial.</summary>
public sealed class Settings
{
    public string AgentsFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "agents");
    /// <summary>Folder of whatsapp-agent-courier. Empty turns the WhatsApp inbox off.</summary>
    public string CourierFolder { get; set; } = "";
    /// <summary>After a restart of the computer, reopen the terminals that were open.</summary>
    public bool RestoreSessions { get; set; } = true;
    /// <summary>Terminals reopened at startup start hidden, one click away in the tray.</summary>
    public bool RestoreHidden { get; set; } = true;
    public string Theme { get; set; } = "system";
    public string Language { get; set; } = "system";
    public List<GroupConfig> Groups { get; set; } = [];
}

/// <summary>A folder in the tray. Sessions opened under one of its <see cref="Folders"/> fall into it by themselves.</summary>
public sealed class GroupConfig
{
    public string Name { get; set; } = "";
    public string Color { get; set; } = "#7C4DFF";
    public List<string> Folders { get; set; } = [];
    public BrowserConfig? Browser { get; set; }
}

public sealed class BrowserConfig
{
    public bool Enabled { get; set; }
    /// <summary>Local debugging port that lets the agent drive this browser. 0: only a person uses it.</summary>
    public int Port { get; set; }
    public string StartPage { get; set; } = "";
}

/// <summary>A terminal kept in the tray.</summary>
public sealed class SavedSession
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Group { get; set; } = "";
    public string Cli { get; set; } = "claude";
    public string Folder { get; set; } = "";
    public string? SessionId { get; set; }
    public string? Model { get; set; }
    public string Permission { get; set; } = Permissions.Safe;
    /// <summary>Account of claude-swap that it runs with.</summary>
    public string? Account { get; set; }
    /// <summary>Another computer, by SSH. The folder is there.</summary>
    public string? Host { get; set; }
    /// <summary>Open it whenever Agent Tray starts.</summary>
    public bool OpenAtStartup { get; set; }
}

/// <summary>What was open, and in which boot of the computer it was seen.</summary>
public sealed class OpenSnapshot
{
    public long Boot { get; set; }
    public List<SavedSession> Sessions { get; set; } = [];
}

public static class Permissions
{
    /// <summary>Whatever would need approval is refused (headless) or asked (terminal).</summary>
    public const string Safe = "safe";
    /// <summary>The CLI's own reviewer decides.</summary>
    public const string Auto = "auto";
    /// <summary>No checks.</summary>
    public const string Full = "full";
    public static string Clean(string? p) => p is Auto or Full ? p : Safe;
}

/// <summary><c>agent.json</c>, inside the agent's folder. Rules live next to it, in AGENTS.md, and skills in .claude/skills.</summary>
public sealed class AgentConfig
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Group { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string Cli { get; set; } = "claude";
    public string? Model { get; set; }
    public string? Effort { get; set; }
    public string Permission { get; set; } = Permissions.Safe;
    /// <summary>MCP servers of this agent only, relative to its folder (Claude Code). Fewer tools, fewer tokens.</summary>
    public string? McpConfig { get; set; }
    /// <summary>Account of claude-swap that it runs with (Claude Code).</summary>
    public string? Account { get; set; }
    public List<string> ExtraArgs { get; set; } = [];
    public int TimeoutMinutes { get; set; } = 60;
    public InboxConfig? Inbox { get; set; }
    public BrowserConfig? Browser { get; set; }
}

public sealed class InboxConfig
{
    /// <summary>Alias of the conversation in the courier's contacts.json.</summary>
    public string Conversation { get; set; } = "";
    public string Project { get; set; } = "";
}

/// <summary>What an agent remembers between runs. Kept out of its folder, which may be under version control.</summary>
public sealed class AgentState
{
    public string? SessionId { get; set; }
    public string? SessionCli { get; set; }
    public List<QueuedMessage> Queue { get; set; } = [];
    public List<string> Seen { get; set; } = [];
    public DateTimeOffset? LastRun { get; set; }
    public int Runs { get; set; }
}

public sealed class QueuedMessage
{
    /// <summary>A run with it has begun. Still in the queue at startup, it means the run was cut in the middle.</summary>
    public bool Begun { get; set; }
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    public bool Reply { get; set; }
    public bool Voice { get; set; }
    public DateTimeOffset At { get; set; }
}

public sealed class ActivityEntry
{
    public DateTimeOffset At { get; set; }
    /// <summary>in, out, tool, info or error.</summary>
    public string Kind { get; set; } = "info";
    public string Text { get; set; } = "";
}

/// <summary>One row for the menu, the window and the command line.</summary>
public sealed class ItemView
{
    public string Id { get; set; } = "";
    /// <summary>agent or terminal.</summary>
    public string Kind { get; set; } = "terminal";
    public string Name { get; set; } = "";
    public string Group { get; set; } = "";
    public string Cli { get; set; } = "";
    public string Folder { get; set; } = "";
    public string? Model { get; set; }
    public string? Account { get; set; }
    public string? Host { get; set; }
    /// <summary>working, waiting, idle, closed, off or error.</summary>
    public string Status { get; set; } = "idle";
    public string Detail { get; set; } = "";
    public bool Saved { get; set; }
    public bool Managed { get; set; }
    public bool Visible { get; set; }
    public bool OpenAtStartup { get; set; }
    public bool HasBrowser { get; set; }
    public bool HasInbox { get; set; }
    public int Queued { get; set; }
    public int MemoryMb { get; set; }
}

public sealed class StateView
{
    /// <summary>What can be chosen for a new terminal.</summary>
    public List<string> Accounts { get; set; } = [];
    public List<string> Hosts { get; set; } = [];
    public List<ItemView> Items { get; set; } = [];
    public Settings Settings { get; set; } = new();
    public List<string> Clis { get; set; } = [];
    public bool StartsWithWindows { get; set; }
    public string InboxProblem { get; set; } = "";
}

public sealed class RecentSession
{
    public string Cli { get; set; } = "claude";
    public string SessionId { get; set; } = "";
    public string Folder { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTimeOffset At { get; set; }
}

public sealed class Request
{
    public string Command { get; set; } = "";
    public string? Id { get; set; }
    public string? Text { get; set; }
    public bool Flag { get; set; }
    public SavedSession? Session { get; set; }
    public AgentConfig? Agent { get; set; }
    public Settings? Settings { get; set; }
}

public sealed class Response
{
    public bool Ok { get; set; } = true;
    public string? Error { get; set; }
    public string? Id { get; set; }
    public StateView? State { get; set; }
    public AgentConfig? Agent { get; set; }
    public List<ActivityEntry>? Activity { get; set; }
    public List<RecentSession>? Recent { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Settings))]
[JsonSerializable(typeof(List<SavedSession>))]
[JsonSerializable(typeof(SavedSession))]
[JsonSerializable(typeof(OpenSnapshot))]
[JsonSerializable(typeof(AgentConfig))]
[JsonSerializable(typeof(AgentState))]
public sealed partial class FileJson : JsonSerializerContext;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Request))]
[JsonSerializable(typeof(Response))]
[JsonSerializable(typeof(ActivityEntry))]
[JsonSerializable(typeof(string[]))]
public sealed partial class WireJson : JsonSerializerContext;
