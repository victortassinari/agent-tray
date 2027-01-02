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
    /// <summary>A reopened terminal that was in the middle of a work is told to go on.</summary>
    public bool ContinueWork { get; set; } = true;
    /// <summary>Minutes without use after which a terminal that may hibernate is closed, until someone needs it. 0: never.</summary>
    public int HibernateAfter { get; set; } = 30;
    /// <summary>New terminals start hidden too, unless the person asks to see that one.</summary>
    public bool OpenHidden { get; set; } = true;
    /// <summary>Claude Code asks whether to trust a new folder. On: Agent Tray answers yes in the terminals it opens.</summary>
    public bool TrustFolders { get; set; }
    /// <summary>What a new terminal may do when nobody says it. One that an agent opens never gets more than the agent has.</summary>
    public string TerminalPermission { get; set; } = Permissions.Safe;
    /// <summary>The Claude Code terminals that Agent Tray opens ask where the owner last spoke: in a box on the screen, or in writing to the conversation.</summary>
    public bool WrittenQuestions { get; set; } = true;
    public string Theme { get; set; } = "light";
    public string Language { get; set; } = "system";
    public List<GroupConfig> Groups { get; set; } = [];
    /// <summary>What agents and terminals may do with each other. Null or empty: whatever their permission lets them.</summary>
    public List<Wall>? Walls { get; set; }
    /// <summary>Accounts of Claude between which a conversation is copied without asking. Null or empty: it always asks.</summary>
    public List<AccountGroup>? CopyBetween { get; set; }
    /// <summary>Which agent answers each WhatsApp or Telegram conversation.</summary>
    public List<RouteConfig> Routes { get; set; } = [];
    /// <summary>For each CLI, the model of whatever does not choose one.</summary>
    public Dictionary<string, string> Models { get; set; } = [];
    /// <summary>Conversation where the owner is asked to approve what stopped. Null: nobody is told, and the question waits on the computer.</summary>
    public ApprovalConfig? Approvals { get; set; }
    /// <summary>
    /// Tells who wrote that the message arrived: at once when it has to wait, or after this many seconds without an answer. 0: never.
    /// </summary>
    public int ReceivedAfter { get; set; } = 60;
    /// <summary>When the summary of the day goes to the conversation of the approvals, as 19:00. Empty: never.</summary>
    public string SummaryAt { get; set; } = "";
    /// <summary>The web panel starts with Agent Tray. Off, it only starts when someone asks for it.</summary>
    public bool WebPanel { get; set; }
    /// <summary>Only on this computer: nothing of it listens on the network.</summary>
    public int WebPort { get; set; } = 7391;
    /// <summary>Names by which a proxy of the person, as Tailscale, takes others to the panel. Any other name is refused.</summary>
    public List<string> WebHosts { get; set; } = [];
    /// <summary>Other computers with Agent Tray, by their SSH names, whose panel is opened from here.</summary>
    public List<string> Computers { get; set; } = [];
}

/// <summary>What Agent Tray says by itself, without a model, to who waits for an answer.</summary>
internal static class Received
{
    public static string Busy => Texts.T("👀 Got it. I am finishing something else, and your message is next in line.", "👀 Recebi. Estou terminando outra coisa e a sua mensagem está na fila.");
    public static string Slow => Texts.T("👀 Got it. I am working on it.", "👀 Recebi, estou avaliando.");
    /// <summary>It is in the middle of a long step, and reads the message when that ends.</summary>
    public static string Step(int minutes) => Texts.T($"👀 Got it. I am in the middle of something that began {Ago(minutes)}, and I read your message as soon as this step ends.",
        $"👀 Recebi. Estou no meio de algo que começou {Ago(minutes)} e leio a sua mensagem assim que este passo acabar.");
    public static string Still(int waiting, int quiet) => Texts.T($"⏳ Still on it: you have waited {waiting} min.", $"⏳ Ainda estou nisso: você espera há {waiting} min.")
        + (quiet < 10 ? "" : " " + Texts.T($"I gave no sign for {quiet} min and may be stuck. To stop me, write /stop.", $"Estou sem dar sinal há {quiet} min e posso ter travado. Para me parar, escreva /stop."));
    private static string Ago(int minutes) => minutes < 1 ? Texts.T("just now", "agora há pouco") : Texts.T($"{minutes} min ago", $"há {minutes} min");
}

public sealed class ApprovalConfig
{
    /// <summary>Account of the courier.</summary>
    public string Account { get; set; } = "";
    /// <summary>Alias in the courier.</summary>
    public string Conversation { get; set; } = "";
}

/// <summary>What arrives in a conversation wakes an agent, or is typed in a terminal.</summary>
public sealed class RouteConfig
{
    /// <summary>Account of the courier.</summary>
    public string Account { get; set; } = "";
    /// <summary>Alias in the courier. Empty: whoever writes to this account and is in no other route.</summary>
    public string Conversation { get; set; } = "";
    /// <summary>Id of the agent, or "terminal:" and the id of a terminal.</summary>
    public string Agent { get; set; } = "";
    /// <summary>The most it may do for this conversation. Null: what the agent may.</summary>
    public string? Permission { get; set; }
}

/// <summary>A conversation the courier knows.</summary>
public sealed class ConversationView
{
    public string Account { get; set; } = "";
    public string Channel { get; set; } = "";
    /// <summary>Empty for the ones without a route.</summary>
    public string Alias { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>group, person or others.</summary>
    public string Kind { get; set; } = "";
    public string State { get; set; } = "";
    /// <summary>Id of the agent that answers it, or empty.</summary>
    public string Agent { get; set; } = "";
    public string? Permission { get; set; }
    /// <summary>It is the own conversation of the agent, set in the agent.</summary>
    public bool Own { get; set; }
}

/// <summary>A folder in the tray. Sessions opened under one of its <see cref="Folders"/> fall into it by themselves.</summary>
public sealed class GroupConfig
{
    public string Name { get; set; } = "";
    public string Color { get; set; } = "#1A73E8";
    public List<string> Folders { get; set; } = [];
    public BrowserConfig? Browser { get; set; }
}

public sealed class BrowserConfig
{
    public bool Enabled { get; set; }
    /// <summary>Local debugging port that lets the agent drive this browser. 0: only a person uses it.</summary>
    public int Port { get; set; }
    public string StartPage { get; set; } = "";
    /// <summary>It does not close by itself when nobody uses it.</summary>
    public bool KeepOpen { get; set; }
}

/// <summary>A terminal kept in the tray.</summary>
public sealed class SavedSession
{
    /// <summary>Who else was above who opened it, so that what one opens gets no further than any of them.</summary>
    public List<string>? Line { get; set; }
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Group { get; set; } = "";
    public string Cli { get; set; } = "claude";
    public string Folder { get; set; } = "";
    public string? SessionId { get; set; }
    public string? Model { get; set; }
    public string Permission { get; set; } = Permissions.Safe;
    /// <summary>Account that it runs with: of claude-swap in Claude Code, or of <see cref="CodexAccounts"/>.</summary>
    public string? Account { get; set; }
    /// <summary>Another computer, by SSH. The folder is there.</summary>
    public string? Host { get; set; }
    /// <summary>Open it whenever Agent Tray starts.</summary>
    public bool OpenAtStartup { get; set; }
    /// <summary>It may be closed after a while without use; a message or the person opens it again. The ones from before this existed stay open.</summary>
    public bool Hibernates { get; set; }
    /// <summary>Closed like that, and not by the person.</summary>
    public bool Asleep { get; set; }
    /// <summary>The agent or terminal that opened it, as "agent:id" or "terminal:id". Null: a person.</summary>
    public string? OpenedBy { get; set; }
    /// <summary>The other options the person opened it with, to give them again. Taken from the running program, never from a request.</summary>
    public List<string>? Flags { get; set; }
    /// <summary>Nothing was said in it yet. It opens again empty, and not in the last conversation of the folder, which is of another one.</summary>
    public bool Blank { get; set; }
    /// <summary>Names of the options that are not kept, because they carry a secret or are not known.</summary>
    public List<string>? Omitted { get; set; }
    /// <summary>What a plain shell runs first. Only Agent Tray writes it, never a request.</summary>
    public string? Run { get; set; }
}

/// <summary>What was open, and in which boot of the computer it was seen.</summary>
public sealed class OpenSnapshot
{
    public long Boot { get; set; }
    public List<SavedSession> Sessions { get; set; } = [];
    /// <summary>The ids of those that were in the middle of a work.</summary>
    public List<string> Working { get; set; } = [];
    /// <summary>The ids of those that did not come back after a restart: they stay in the list, for the next one, until they are open or forgotten.</summary>
    public List<string> Missing { get; set; } = [];
    /// <summary>The browsers of agents and groups that were open.</summary>
    public List<string> Browsers { get; set; } = [];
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
    public static string Most(string? a, string? b) => Clean(Rank(a) >= Rank(b) ? a : b);
    public static int Rank(string? p) => Clean(p) switch { Full => 2, Auto => 1, _ => 0 };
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
    /// <summary>Account that it runs with: of claude-swap in Claude Code, or of <see cref="CodexAccounts"/>.</summary>
    public string? Account { get; set; }
    public List<string> ExtraArgs { get; set; } = [];
    public int TimeoutMinutes { get; set; } = 60;
    /// <summary>After about this many tokens in a day, it asks the owner before it works more. 0: no limit. One that serves others has its own.</summary>
    public int DailyTokens { get; set; }
    public InboxConfig? Inbox { get; set; }
    public BrowserConfig? Browser { get; set; }
    /// <summary>Set for an agent that talks to customers or strangers: it only answers.</summary>
    public ServiceConfig? Service { get; set; }

    internal AgentConfig Copy() => (AgentConfig)MemberwiseClone();
}

/// <summary>An agent that only talks: no files, no commands, none of the person's settings, and limits.</summary>
public sealed class ServiceConfig
{
    public bool Enabled { get; set; }
    /// <summary>For each person.</summary>
    public int MessagesPerDay { get; set; } = 40;
    /// <summary>For everyone together.</summary>
    public int TokensPerDay { get; set; } = 500_000;
    /// <summary>Said once a day to who goes over a limit. Empty: the standard text.</summary>
    public string LimitText { get; set; } = "";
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
    /// <summary>Its own conversation. The others are in <see cref="Sessions"/>, so that no one sees what another wrote.</summary>
    public string? SessionId { get; set; }
    public string? SessionCli { get; set; }
    public Dictionary<string, string> Sessions { get; set; } = [];
    public DateOnly Day { get; set; }
    public long Tokens { get; set; }
    /// <summary>What the owner gave today beyond the limit, and up to where they already heard that it is near.</summary>
    public long Extra { get; set; }
    public long Near { get; set; }
    /// <summary>When the owner heard that this agent has little room in its conversations.</summary>
    public DateTimeOffset Tight { get; set; }
    public Dictionary<string, int> Messages { get; set; } = [];
    public List<QueuedMessage> Queue { get; set; } = [];
    /// <summary>Written, and not sent yet: an answer that cost a run is not lost because the courier was off.</summary>
    public List<Answer> Answers { get; set; } = [];
    public List<string> Seen { get; set; } = [];
    /// <summary>The conversations where something it started goes on in the background, with the last message of each. Still here at startup, it was cut.</summary>
    public Dictionary<string, QueuedMessage> Behind { get; set; } = [];
    /// <summary>What runs now: the processes and when each began.</summary>
    public Dictionary<int, DateTime> Pids { get; set; } = [];
    public DateTimeOffset? LastRun { get; set; }
    public int Runs { get; set; }
}

public sealed class Answer
{
    public QueuedMessage To { get; set; } = new();
    /// <summary>What is left to send of it.</summary>
    public string Text { get; set; } = "";
    public bool Voice { get; set; }
    public DateTimeOffset At { get; set; }
    /// <summary>Only says that the message arrived: worth nothing once the answer is there.</summary>
    public bool Receipt { get; set; }
    /// <summary>The messages that are finished once this went out.</summary>
    public List<string> Done { get; set; } = [];
    /// <summary>The messages it answers.</summary>
    public List<string> About { get; set; } = [];
    /// <summary>It says that something went wrong.</summary>
    public bool Failed { get; set; }
    /// <summary>The courier took it, or a part of it, and did not say that it went out.</summary>
    public bool Held { get; set; }
}

public sealed class QueuedMessage
{
    /// <summary>From someone who is not in the list of people: only an agent for other people may have it.</summary>
    public bool Guest { get; set; }
    /// <summary>A run with it has begun. Still in the queue at startup, it means the run was cut in the middle.</summary>
    public bool Begun { get; set; }
    /// <summary>The conversation got full while it worked on this, and it is being done again in a new one. Only once.</summary>
    public bool Renewed { get; set; }
    /// <summary>Who wrote it knows that it arrived, by this message or by another of the same queue.</summary>
    public bool Received { get; set; }
    /// <summary>Who wrote it knows that the agent cannot work now.</summary>
    public bool Warned { get; set; }
    public string Id { get; set; } = "";
    /// <summary>The message of the conversation that the answer quotes, when it is not this one.</summary>
    public string? Answers { get; set; }
    /// <summary>The conversation where the answer goes, when no message there asked for it: it came from the schedule.</summary>
    public string? To { get; set; }
    public string Text { get; set; } = "";
    /// <summary>Route it came by, as account/conversation. Empty: the agent's own conversation.</summary>
    public string From { get; set; } = "";
    public string? Permission { get; set; }
    /// <summary>The last thing sent about it was taken by the courier, and did not go out yet. Not written down.</summary>
    internal bool Held { get; set; }
    public bool Reply { get; set; }
    public bool Voice { get; set; }
    /// <summary>What a routine runs with, when it is not what the agent has.</summary>
    public string? Cli { get; set; }
    public string? Model { get; set; }
    public string? Effort { get; set; }
    /// <summary>In a conversation that begins with it.</summary>
    public bool Fresh { get; set; }
    /// <summary>The agent or terminal that asked for it. Null: a person did, here or in a conversation.</summary>
    public string? By { get; set; }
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
    /// <summary>working, waiting, idle, closed, asleep, off or error.</summary>
    public string Status { get; set; } = "idle";
    public string Detail { get; set; } = "";
    public bool Saved { get; set; }
    public bool Managed { get; set; }
    public bool Visible { get; set; }
    /// <summary>Its window can be hidden, even if it was opened elsewhere.</summary>
    public bool CanHide { get; set; }
    public bool OpenAtStartup { get; set; }
    public bool Hibernates { get; set; }
    /// <summary>The options it comes back with, and the names of the ones it does not.</summary>
    public List<string>? Flags { get; set; }
    public List<string>? Omitted { get; set; }
    public bool HasBrowser { get; set; }
    public bool HasInbox { get; set; }
    public int Queued { get; set; }
    /// <summary>Name of the agent or terminal that opened it.</summary>
    public string? OpenedBy { get; set; }
    /// <summary>What is going on with the last task sent to it: see <see cref="TaskView"/>.</summary>
    public string? Task { get; set; }
    public int MemoryMb { get; set; }
    /// <summary>Why it is open now, or when it closes. Empty when that is not known yet, and null when it is not open.</summary>
    public string? Why { get; set; }
    /// <summary>When it got to this status, if that is known.</summary>
    public DateTimeOffset? Since { get; set; }
    /// <summary>How much of its limit of the day it used, in percent. Null without a limit.</summary>
    public int? Used { get; set; }
}

public sealed class StateView
{
    /// <summary>What can be chosen for a new terminal.</summary>
    public List<string> Accounts { get; set; } = [];
    public List<string> CodexAccounts { get; set; } = [];
    public List<string> Hosts { get; set; } = [];
    public List<ItemView> Items { get; set; } = [];
    /// <summary>Browsers that tools of the agents opened, and that are still open.</summary>
    public List<string> Browsers { get; set; } = [];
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

/// <summary>A task sent to a terminal.</summary>
public sealed class TaskView
{
    public string Id { get; set; } = "";
    public string Terminal { get; set; } = "";
    /// <summary>queued, working, asking (stopped at a question), done or closed (the terminal ended first).</summary>
    public string State { get; set; } = "";
    public string Text { get; set; } = "";
    /// <summary>The last thing the terminal said or, when that cannot be read, what was on its screen.</summary>
    public string? Answer { get; set; }
    public string? Question { get; set; }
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
    public RouteConfig? Route { get; set; }
    public ScheduledTask? Schedule { get; set; }
    /// <summary>The code that came with what an agent asks for beyond what it has: only that is granted.</summary>
    public string? Grant { get; set; }
    /// <summary>Agent and terminal where the command line runs, as it says itself. Agent Tray also looks at who really called.</summary>
    public string? FromAgent { get; set; }
    public string? FromTerminal { get; set; }
    /// <summary>A group of accounts, made or changed. The name it had goes in the id. Without this, the flag removes the one of the id, and "on" or "off" in the text turns it on or off.</summary>
    public AccountGroup? Trust { get; set; }
    /// <summary>The key of the browser that asks, put there by the web panel.</summary>
    public string? Device { get; set; }
    /// <summary>It is the person: nobody else is behind it, nor a browser that came in with a code of an agent. Agent Tray finds it out when that matters, and nobody says it.</summary>
    [JsonIgnore] internal bool Owner { get; set; }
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
    public List<ConversationView>? Conversations { get; set; }
    public List<string>? Models { get; set; }
    public List<QuotaView>? Quotas { get; set; }
    public List<UsageView>? Usage { get; set; }
    public TaskView? Task { get; set; }
    public List<Step>? Steps { get; set; }
    /// <summary>For each process that was asked about, what may be done with who runs it.</summary>
    public Dictionary<string, List<string>>? Reach { get; set; }
    public List<ScheduledTask>? Scheduled { get; set; }
    public WebView? Web { get; set; }
    public AccountsView? Accounts { get; set; }
    /// <summary>What another program answered, as it came.</summary>
    public System.Text.Json.JsonElement? Data { get; set; }
    /// <summary>The process of a terminal.</summary>
    public int? Pid { get; set; }
    /// <summary>What a terminal shows.</summary>
    public string? Screen { get; set; }
    /// <summary>All of a message.</summary>
    public string? Text { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Settings))]
[JsonSerializable(typeof(List<SavedSession>))]
[JsonSerializable(typeof(SavedSession))]
[JsonSerializable(typeof(OpenSnapshot))]
[JsonSerializable(typeof(AgentConfig))]
[JsonSerializable(typeof(Grant))]
[JsonSerializable(typeof(KnownAgents))]
[JsonSerializable(typeof(AgentState))]
[JsonSerializable(typeof(DeliveryState))]
[JsonSerializable(typeof(AgendaState))]
[JsonSerializable(typeof(List<Notice>))]
[JsonSerializable(typeof(List<SaidNotice>))]
[JsonSerializable(typeof(List<WrittenQuestion>))]
[JsonSerializable(typeof(List<ToldQuestion>))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(Dictionary<string, UsageMark>))]
[JsonSerializable(typeof(List<WebDevice>))]
public sealed partial class FileJson : JsonSerializerContext;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Request))]
[JsonSerializable(typeof(Response))]
[JsonSerializable(typeof(ActivityEntry))]
[JsonSerializable(typeof(Step))]
[JsonSerializable(typeof(Spent))]
[JsonSerializable(typeof(CopyMade))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(System.Text.Json.Nodes.JsonObject))]
public sealed partial class WireJson : JsonSerializerContext;
