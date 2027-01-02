using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentTray.Core;

public static class Programs
{
    /// <summary>Full path of a program in PATH, preferring an .exe over a script. Never one from the current folder.</summary>
    public static string? Find(string name)
    {
        var windows = OperatingSystem.IsWindows();
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var ext in windows ? new[] { ".exe", ".cmd" } : [""])
            foreach (var f in folders)
                if (Path.IsPathFullyQualified(f) && File.Exists(Path.Combine(f, name + ext))) return Path.Combine(f, name + ext);
        return null;
    }

    /// <summary>An app opened by macOS gets a PATH without the person's programs: takes the one of their shell.</summary>
    public static void UseShellPath()
    {
        if (OperatingSystem.IsWindows()) return;
        var path = "";
        try
        {
            var shell = Environment.GetEnvironmentVariable("SHELL") is { Length: > 0 } s ? s : "/bin/zsh";
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(shell, ["-ilc", "printf '\\n@@%s@@\\n' \"$PATH\""]) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false })!;
            p.StandardInput.Close();
            _ = p.StandardError.ReadToEndAsync();
            var output = p.StandardOutput.ReadToEndAsync();
            if (output.Wait(8000)) path = output.Result.Split("@@") is { Length: >= 3 } parts ? parts[^2] : ""; else p.Kill(true);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or AggregateException) { /* the usual folders below */ }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var all = path.Split(':').Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(':')).Concat([$"{home}/.local/bin", "/opt/homebrew/bin", "/usr/local/bin"]);
        Environment.SetEnvironmentVariable("PATH", string.Join(':', all.Where(x => x.Length > 0).Distinct()));
    }
}

/// <summary>What one line of a CLI's output means.</summary>
public readonly record struct RunEvent(string? SessionId = null, string? Text = null, string? Final = null, string? Tool = null, string? Error = null, long Tokens = 0)
{
    /// <summary>It answered, and only stays for a command that it left in the background.</summary>
    public bool Waits { get; init; }
    /// <summary>The model that it says it uses.</summary>
    public string? Model { get; init; }
    /// <summary>What an answer spent, for the CLIs that do not write it in the record of the conversation.</summary>
    public ModelAnswer? Answer { get; init; }
}

public sealed record RunCommand(string Exe, List<string> Args, string? Stdin, Dictionary<string, string>? Environment = null)
{
    /// <summary>It asks for approval in its output and takes the answer in its input, which stays open until the end.</summary>
    public bool Asks { get; init; }
    /// <summary>It takes other messages while it works, one line each, and answers more than once.</summary>
    public bool Streams { get; init; }
}

/// <summary>
/// One coding CLI: how to run it without a screen, how to open it in a terminal and how to read what it prints. The formats were captured from
/// the real programs (see tests/fixtures).
/// </summary>
public abstract class Cli
{
    public abstract string Id { get; }
    public abstract string Label { get; }
    /// <summary>Name of the program in PATH.</summary>
    public virtual string Program => Id;
    /// <summary>Words that mark a run without a person: they are not terminals.</summary>
    protected abstract string[] Headless { get; }

    public abstract RunCommand Run(AgentConfig a, string prompt, string? sessionId);
    /// <summary>
    /// The same, for an agent that talks to strangers: without files, commands, nor the settings of the person. Each one was tested by asking it to
    /// read a file. Null where that was not proven.
    /// </summary>
    public virtual RunCommand? RunService(AgentConfig a, string rules, string prompt, string? sessionId) => null;
    /// <summary>The same run, asking for approval instead of refusing by itself. Null for the ones that cannot.</summary>
    public virtual RunCommand? Asking(RunCommand c) => null;
    /// <summary>The same run, taking other messages while it works. Null for the ones that cannot: there, a message waits for the end of the turn.</summary>
    public virtual RunCommand? Streaming(RunCommand c) => null;
    /// <summary>A message for a run that <see cref="Streaming"/> made.</summary>
    internal static string Line(string text) => new JsonObject { ["type"] = "user", ["message"] = new JsonObject { ["role"] = "user", ["content"] = text } }.ToJsonString() + "\n";
    /// <summary>A file with instructions of the person that this CLI always reads, and that would show in what it says to others. Null when there is none.</summary>
    public virtual string? PersonalRules(string? account) => null;
    protected static string? Written(string folder, params string[] names) => names.Select(n => Path.Combine(folder, n)).FirstOrDefault(f => File.Exists(f) && Store.ReadShared(f).Trim().Length > 0);
    protected static string Home(params string[] parts) => Path.Combine([Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), .. parts]);

    /// <summary>In service, a line that shows it reached something it should not. The run ends there and nothing is answered.</summary>
    public virtual bool Escaped(JsonElement line) => false;
    /// <summary>Arguments for a person's terminal. <paramref name="fork"/> opens a copy, so as not to fight with an agent that uses the session.</summary>
    public abstract List<string> Open(string? sessionId, bool resumeLast, string? model, string permission, bool fork = false);
    /// <summary>
    /// What to add to <see cref="Open"/> so that a terminal opened by an agent has this permission and no more, whatever the settings of the person say:
    /// some CLIs start in an automatic mode by themselves.
    /// </summary>
    public abstract (List<string> Args, Dictionary<string, string> Environment) Exactly(string permission);
    protected static (List<string>, Dictionary<string, string>) Only(params string[] args) => ([.. args], []);
    public abstract RunEvent Read(JsonElement line);

    /// <summary>The models it says it has, as <c>--model</c> takes them. Empty when it cannot say.</summary>
    public virtual Task<List<string>> Models() => Task.FromResult<List<string>>([]);

    protected async Task<string> Ask(params string[] args)
    {
        using var p = new System.Diagnostics.Process { StartInfo = Agent.StartInfo(new(Exe, [.. args], null), Path.GetTempPath()) };
        p.Start();
        p.StandardInput.Close();
        _ = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        try { await p.WaitForExitAsync(limit.Token); } catch (OperationCanceledException) { p.Kill(true); return ""; }
        return await output;
    }

    internal static List<string> CodexModels(string json)
    {
        using var j = JsonDocument.Parse(json);
        return [.. j.RootElement.GetProperty("models").EnumerateArray().Where(m => Str(m, "visibility") != "hide").Select(m => Str(m, "slug")).OfType<string>()];
    }
    internal static List<string> GrokModels(string text) => [.. text.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("- ") || l.StartsWith("* ")).Select(l => l[2..].Split(' ')[0])];
    internal static List<string> AntigravityModels(string text) => [.. text.Split('\n').Where(l => l.Contains('\t')).Select(l => l.Split('\t')[0].Trim())];
    /// <summary>Its models are the ones of its settings file.</summary>
    internal static List<string> QwenModels(string json)
    {
        using var j = JsonDocument.Parse(json, new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        return !j.RootElement.TryGetProperty("modelProviders", out var p) || p.ValueKind != JsonValueKind.Object ? []
            : [.. p.EnumerateObject().Where(x => x.Value.ValueKind == JsonValueKind.Array).SelectMany(x => x.Value.EnumerateArray()).Select(m => Str(m, "id")).OfType<string>().Distinct()];
    }

    /// <summary>Is this command line a session with a person in front of it?</summary>
    public bool IsTerminal(IReadOnlyList<string> args) => !args.Skip(1).Any(a => Headless.Contains(a.Split('=')[0]));

    public static readonly IReadOnlyList<Cli> All = [new Claude(), new Codex(), new OpenCode(), new Grok(), new Qwen(), new Antigravity()];
    /// <summary>A terminal without an agent in it. It is not in <see cref="All"/>: it has no model, no account and no conversation.</summary>
    public const string Shell = "shell";
    private static readonly Cli Plain = new PlainShell();
    public static Cli Get(string id) => id == Shell ? Plain : All.FirstOrDefault(c => c.Id == id) ?? throw new ArgumentException($"Unknown CLI: {id}");

    public virtual string? Find() => Programs.Find(Program);

    protected string Exe => Find() ?? throw new InvalidOperationException($"{Label} was not found in PATH.");

    /// <summary>One that begins with a hyphen would be taken by some CLIs for an option of their own, as one that turns every question off.</summary>
    internal static bool IsOption(string? value) => value?.TrimStart().StartsWith('-') == true;

    protected static void Add(List<string> args, string flag, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        if (IsOption(value)) throw new ArgumentException($"{flag} cannot begin with a hyphen: {value.Trim()}");
        args.Add(flag);
        args.Add(value.Trim());
    }

    protected static string? Str(JsonElement e, params string[] path)
    {
        foreach (var p in path)
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out e)) return null;
        return e.ValueKind == JsonValueKind.String ? e.GetString() : null;
    }

    protected static long Sum(JsonElement e, params string[] names) => e.ValueKind != JsonValueKind.Object ? 0 : names.Sum(n => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var x) ? x : 0);

    /// <summary>The stream-json format that Claude Code created and that Grok and Qwen Code follow.</summary>
    protected static RunEvent ReadStreamJson(JsonElement e)
    {
        var session = Str(e, "session_id");
        switch (Str(e, "type"))
        {
            case "assistant" when e.TryGetProperty("message", out var m) && m.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array:
                string? text = null, tool = null;
                foreach (var c in content.EnumerateArray())
                {
                    if (Str(c, "type") == "text") text += Str(c, "text");
                    if (Str(c, "type") == "tool_use") tool = Str(c, "name");
                }
                return new(session, Text: text, Tool: tool);
            case "result":
                var result = Str(e, "result");
                var failed = e.TryGetProperty("is_error", out var x) && x.ValueKind == JsonValueKind.True;
                var tokens = e.TryGetProperty("usage", out var u) ? Sum(u, "input_tokens", "output_tokens", "cache_creation_input_tokens") : 0;
                return failed ? new(session, Error: result ?? Str(e, "error", "message") ?? Str(e, "subtype") ?? "error", Tokens: tokens) : new(session, Final: result ?? "", Tokens: tokens);
            default:
                return new(session) { Model = Str(e, "subtype") == "init" ? Str(e, "model") : null };
        }
    }

    private sealed class PlainShell : Cli
    {
        public override string Id => Shell;
        public override string Label => "Shell";
        protected override string[] Headless => [];
        public override string? Find() => Environment.GetEnvironmentVariable("SHELL") is { Length: > 0 } s && Path.IsPathFullyQualified(s) && File.Exists(s) ? s : Programs.Find("bash") ?? "/bin/sh";
        public override RunCommand Run(AgentConfig a, string prompt, string? sessionId) => throw new ArgumentException("An agent needs a coding CLI, and not a shell.");
        public override List<string> Open(string? sessionId, bool resumeLast, string? model, string permission, bool fork = false) => ["-l"];
        public override (List<string> Args, Dictionary<string, string> Environment) Exactly(string permission) =>
            permission == Permissions.Full ? Only() : throw new ArgumentException("A shell has no limits, so it can only be opened with the permission full.");
        public override RunEvent Read(JsonElement line) => default;
    }

    private sealed class Claude : Cli
    {
        public override string Id => "claude";
        public override string Label => "Claude Code";
        protected override string[] Headless => ["-p", "--print", "mcp", "daemon", "agents", "attach", "logs", "--bg", "--background", "update", "doctor", "plugin"];
        /// <summary>It has no list, but these names always mean the newest of each.</summary>
        public override Task<List<string>> Models() => Task.FromResult<List<string>>(["opus", "sonnet", "haiku", "fable"]);

        public override RunCommand Run(AgentConfig a, string prompt, string? sessionId)
        {
            List<string> r = ["-p", "--output-format", "stream-json", "--verbose"];
            Add(r, "--resume", sessionId);
            if (sessionId is null) Add(r, "--name", a.Name.TrimStart(' ', '-')); // it is only what the list of conversations shows
            Add(r, "--model", a.Model);
            Add(r, "--effort", a.Effort);
            Permission(r, a.Permission, true);
            if (!string.IsNullOrWhiteSpace(a.McpConfig)) { r.Add("--strict-mcp-config"); r.Add("--mcp-config=" + a.McpConfig); }
            r.AddRange(Room.Enough(a.ExtraArgs, out _));
            return new(Exe, r, prompt);
        }

        public override RunCommand Asking(RunCommand c)
        {
            if (!c.Streams) c = Streaming(c);
            return c with { Args = ["-p", "--permission-prompt-tool", "stdio", .. c.Args.Skip(1).Select(a => a == "dontAsk" ? "manual" : a)], Asks = true };
        }

        /// <summary>Without this, the program only ends, and only then takes the next message, when the last helper or command in the background does.</summary>
        public override RunCommand Streaming(RunCommand c) => c with { Args = ["-p", "--input-format", "stream-json", "--replay-user-messages", .. c.Args.Skip(1)], Stdin = Line(c.Stdin ?? ""), Streams = true };

        public override RunCommand RunService(AgentConfig a, string rules, string prompt, string? sessionId)
        {
            List<string> r = ["-p", "--output-format", "stream-json", "--verbose", "--tools", "", "--setting-sources", "", "--disable-slash-commands", "--no-chrome", "--strict-mcp-config", "--permission-mode", "dontAsk"];
            Add(r, "--resume", sessionId);
            Add(r, "--model", a.Model);
            Add(r, "--effort", a.Effort);
            if (Servers(a) is { Count: > 0 } servers) { r.Add("--mcp-config=" + a.McpConfig); r.Add("--allowedTools=" + string.Join(',', servers.Select(x => "mcp__" + x))); }
            r.Add("--system-prompt=" + rules);
            return new(Exe, r, prompt);
        }

        /// <summary>The servers of its own file: whoever wrote them there wants them used.</summary>
        private static List<string> Servers(AgentConfig a)
        {
            if (string.IsNullOrWhiteSpace(a.McpConfig)) return [];
            using var j = JsonDocument.Parse(Store.ReadShared(a.McpConfig), new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return j.RootElement.TryGetProperty("mcpServers", out var m) ? [.. m.EnumerateObject().Select(x => x.Name)] : [];
        }

        /// <summary>The first line says every tool it has.</summary>
        public override bool Escaped(JsonElement e) => Str(e, "type") == "system" && Str(e, "subtype") == "init" && e.TryGetProperty("tools", out var t) && t.ValueKind == JsonValueKind.Array
            && t.EnumerateArray().Any(x => x.GetString()?.StartsWith("mcp__") != true);

        public override (List<string> Args, Dictionary<string, string> Environment) Exactly(string permission) => permission == Permissions.Safe ? Only("--permission-mode", "manual") : Only();

        public override List<string> Open(string? sessionId, bool resumeLast, string? model, string permission, bool fork = false)
        {
            List<string> r = [];
            if (sessionId is not null) { Add(r, "--resume", sessionId); if (fork) r.Add("--fork-session"); }
            else if (resumeLast) r.Add("--continue");
            Add(r, "--model", model);
            Permission(r, permission, false);
            return r;
        }

        private static void Permission(List<string> r, string p, bool headless)
        {
            if (p == Permissions.Full) r.Add("--dangerously-skip-permissions");
            else if (p == Permissions.Auto) Add(r, "--permission-mode", "auto");
            else if (headless) Add(r, "--permission-mode", "dontAsk");
        }

        public override RunEvent Read(JsonElement e) => ReadStreamJson(e);
    }

    private sealed class Codex : Cli
    {
        public override string Id => "codex";
        public override string Label => "Codex";
        protected override string[] Headless => ["exec", "e", "mcp", "mcp-server", "app-server", "login", "logout", "update", "sandbox", "debug"];
        public override async Task<List<string>> Models() => CodexModels(await Ask("debug", "models"));

        public override RunCommand Run(AgentConfig a, string prompt, string? sessionId)
        {
            List<string> r = ["exec", "--json", "--skip-git-repo-check"];
            Add(r, "--model", a.Model);
            if (!string.IsNullOrWhiteSpace(a.Effort)) Add(r, "-c", $"model_reasoning_effort={a.Effort.Trim()}");
            Permission(r, a.Permission);
            r.AddRange(a.ExtraArgs);
            if (sessionId is not null) { r.Add("resume"); r.Add(sessionId); }
            r.Add("-");
            return new(Exe, r, prompt);
        }

        public override (List<string> Args, Dictionary<string, string> Environment) Exactly(string permission) => Only(["-c", "check_for_update_on_startup=false", .. permission switch
        {
            Permissions.Full => new string[0], Permissions.Auto => ["--approve-for-me"], _ => ["--sandbox", "read-only", "--ask-for-approval", "on-request"],
        }]);

        public override List<string> Open(string? sessionId, bool resumeLast, string? model, string permission, bool fork = false)
        {
            List<string> r = sessionId is not null ? [fork ? "fork" : "resume", sessionId] : resumeLast ? ["resume", "--last"] : [];
            Add(r, "--model", model);
            // Reopened hidden after a restart, it would stop at a question about updating.
            if (r.Count > 0) Add(r, "-c", "check_for_update_on_startup=false");
            if (permission == Permissions.Full) r.Add("--dangerously-bypass-approvals-and-sandbox");
            return r;
        }

        public override string? PersonalRules(string? account) => Written(!string.IsNullOrEmpty(account) ? CodexAccounts.HomeOf(account) : Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } h ? h : Home(".codex"), "AGENTS.override.md", "AGENTS.md");

        private static readonly string[] Off =
        [
            "shell_tool", "unified_exec", "apps", "browser_use", "browser_use_external", "browser_use_full_cdp_access", "computer_use", "in_app_browser", "multi_agent", "image_generation", "goals", "view_image",
            "plugins", "remote_plugin", "hooks", "code_mode_host", "sleep_tool", "skill_mcp_dependency_install", "workspace_dependencies",
        ];

        public override RunCommand RunService(AgentConfig a, string rules, string prompt, string? sessionId)
        {
            List<string> r = ["exec", "--json", "--skip-git-repo-check", "--ignore-user-config", "--ignore-rules", "--sandbox", "read-only", "-c", "web_search=disabled", "-c", "approval_policy=never"];
            foreach (var f in Off) { r.Add("--disable"); r.Add(f); }
            Add(r, "--model", a.Model);
            if (!string.IsNullOrWhiteSpace(a.Effort)) Add(r, "-c", $"model_reasoning_effort={a.Effort.Trim()}");
            if (sessionId is not null) { r.Add("resume"); r.Add(sessionId); }
            r.Add("-");
            return new(Exe, r, prompt); // it reads the rules from AGENTS.md, in its folder
        }

        public override bool Escaped(JsonElement e) => Str(e, "item", "type") is "command_execution" or "file_change" or "web_search";

        private static void Permission(List<string> r, string p)
        {
            if (p == Permissions.Full) r.Add("--dangerously-bypass-approvals-and-sandbox");
            else if (p == Permissions.Auto) r.Add("--approve-for-me");
            else Add(r, "--sandbox", "read-only");
        }

        public override RunEvent Read(JsonElement e) => Str(e, "type") switch
        {
            "thread.started" => new(Str(e, "thread_id")),
            "item.completed" when Str(e, "item", "type") == "agent_message" => new(Text: Str(e, "item", "text")),
            "item.started" => new(Tool: Str(e, "item", "command") is not null ? "shell" : Str(e, "item", "tool") ?? Str(e, "item", "type")),
            "turn.completed" => new(Final: "", Tokens: e.TryGetProperty("usage", out var u) ? Sum(u, "input_tokens", "output_tokens") - Sum(u, "cached_input_tokens") : 0),
            "turn.failed" => new(Error: Str(e, "error", "message") ?? "turn failed"),
            _ => default,
        };
    }

    private sealed class OpenCode : Cli
    {
        public override string Id => "opencode";
        public override string Label => "opencode";
        protected override string[] Headless => ["run", "serve", "web", "acp", "mcp", "auth", "stats", "upgrade", "models"];
        public override async Task<List<string>> Models() => [.. (await Ask("models")).Split('\n').Select(l => l.Trim()).Where(l => l.Contains('/') && !l.Contains(' '))];

        public override RunCommand Run(AgentConfig a, string prompt, string? sessionId)
        {
            List<string> r = ["run", "--format", "json"];
            Add(r, "--session", sessionId);
            Add(r, "--model", a.Model);
            if (a.Permission != Permissions.Safe) r.Add("--auto");
            r.AddRange(a.ExtraArgs);
            return new(Exe, r, prompt);
        }

        /// <summary>It has no automatic reviewer: "auto" edits files and asks for the rest. Its background service would not hear about this, a server of its own does.</summary>
        public override (List<string> Args, Dictionary<string, string> Environment) Exactly(string permission) => permission == Permissions.Full ? Only("--auto")
            : (["--standalone"], new() { ["OPENCODE_CONFIG_CONTENT"] = $$$"""{"permission":{"*":"ask","bash":"ask","webfetch":"ask","external_directory":"ask","task":"ask","glob":"allow","grep":"allow","list":"allow","read":{"*":"allow","*.env":"ask","*.env.*":"ask"},"edit":"{{{(permission == Permissions.Auto ? "allow" : "ask")}}}"}}""" });

        public override List<string> Open(string? sessionId, bool resumeLast, string? model, string permission, bool fork = false)
        {
            List<string> r = [];
            if (sessionId is not null) Add(r, "--session", sessionId); else if (resumeLast) r.Add("--continue");
            Add(r, "--model", model);
            return r;
        }

        public override RunCommand RunService(AgentConfig a, string rules, string prompt, string? sessionId)
        {
            // Its background service would not hear about the permissions: a server of its own does.
            List<string> r = ["run", "--standalone", "--format", "json"];
            Add(r, "--session", sessionId);
            Add(r, "--model", a.Model);
            return new(Exe, r, prompt, new() { ["OPENCODE_CONFIG_CONTENT"] = """{"permission":{"*":"deny"}}""", ["OPENCODE_DISABLE_CLAUDE_CODE"] = "1" });
        }

        public override string? PersonalRules(string? account) => Written(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } h ? Path.Combine(h, "opencode") : Home(".config", "opencode"), "AGENTS.md");

        /// <summary>It may ask for a tool that does not exist, and hear no. One that worked is another matter.</summary>
        public override bool Escaped(JsonElement e) => Str(e, "type") == "tool_use" && Str(e, "part", "state", "status") == "completed";

        public override RunEvent Read(JsonElement e) => Str(e, "type") switch
        {
            "text" => new(Str(e, "sessionID"), Text: Str(e, "part", "text")),
            "tool_use" => new(Str(e, "sessionID"), Tool: Str(e, "part", "tool")),
            "step_finish" => new(Str(e, "sessionID"), Final: Str(e, "part", "reason") == "stop" ? "" : null, Tokens: e.TryGetProperty("part", out var p) && p.TryGetProperty("tokens", out var k) ? Sum(k, "input", "output", "reasoning") : 0),
            "background_wait" => new(Str(e, "sessionID")) { Waits = true },
            "error" => new(Str(e, "sessionID"), Error: Str(e, "error", "data", "message") ?? Str(e, "error", "name") ?? "error"),
            _ => new(Str(e, "sessionID")),
        };
    }

    private sealed class Grok : Cli
    {
        public override string Id => "grok";
        public override string Label => "Grok";
        protected override string[] Headless => ["-p", "--single", "--prompt-file", "--prompt-json", "agent", "agent-host", "leader", "worker", "mcp", "update", "login", "models"];
        public override async Task<List<string>> Models() => GrokModels(await Ask("models"));

        public override RunCommand Run(AgentConfig a, string prompt, string? sessionId)
        {
            // The equals sign keeps a prompt that starts with a hyphen from being read as an option.
            List<string> r = ["--single=" + prompt, "--output-format", "stream-json"];
            Add(r, "--resume", sessionId);
            Add(r, "--model", a.Model);
            Add(r, "--reasoning-effort", a.Effort);
            Permission(r, a.Permission, true);
            r.AddRange(a.ExtraArgs);
            return new(Exe, r, null);
        }

        public override (List<string> Args, Dictionary<string, string> Environment) Exactly(string permission) => permission == Permissions.Safe ? Only("--permission-mode", "default") : Only();

        public override List<string> Open(string? sessionId, bool resumeLast, string? model, string permission, bool fork = false)
        {
            List<string> r = [];
            if (sessionId is not null) { Add(r, "--resume", sessionId); if (fork) r.Add("--fork-session"); }
            else if (resumeLast) r.Add("--continue");
            Add(r, "--model", model);
            Permission(r, permission, false);
            return r;
        }

        private static void Permission(List<string> r, string p, bool headless)
        {
            if (p == Permissions.Full) r.Add("--always-approve");
            else if (p == Permissions.Auto) Add(r, "--permission-mode", "auto");
            else if (headless) Add(r, "--permission-mode", "dontAsk");
        }

        public override RunEvent Read(JsonElement e)
        {
            var r = ReadStreamJson(e);
            if (Str(e, "type") != "result" || !e.TryGetProperty("usage", out var u)) return r;
            return r with
            {
                Tokens = Sum(u, "inputTokens", "outputTokens", "cacheWriteTokens"),
                // The time it calls of the API is the same of the whole turn.
                Answer = new(DateTimeOffset.Now, null, null, Sum(u, "inputTokens"), Sum(u, "cacheReadTokens"), Sum(u, "cacheWriteTokens"), Sum(u, "outputTokens"), Usage.Number(u, "reasoningTokens"), Usage.Number(e, "duration_api_ms") is > 0 and var ms ? ms / 1000.0 : null, true),
            };
        }
    }

    private sealed class Qwen : Cli
    {
        public override string Id => "qwen";
        public override string Label => "Qwen Code";
        protected override string[] Headless => ["-p", "--prompt", "-o", "--output-format", "mcp", "serve", "sessions", "agents", "extensions"];
        public override Task<List<string>> Models()
        {
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".qwen", "settings.json");
            return Task.FromResult(File.Exists(file) ? QwenModels(Store.ReadShared(file)) : []);
        }

        public override RunCommand Run(AgentConfig a, string prompt, string? sessionId)
        {
            List<string> r = ["--output-format", "stream-json"];
            Add(r, "--resume", sessionId);
            Add(r, "--model", a.Model);
            Permission(r, a.Permission);
            r.AddRange(a.ExtraArgs);
            return new(Exe, r, prompt);
        }

        public override (List<string> Args, Dictionary<string, string> Environment) Exactly(string permission) => permission == Permissions.Safe ? Only("--approval-mode", "default") : Only();

        public override List<string> Open(string? sessionId, bool resumeLast, string? model, string permission, bool fork = false)
        {
            List<string> r = [];
            if (sessionId is not null) { Add(r, "--resume", sessionId); if (fork) r.Add("--fork-session"); }
            else if (resumeLast) r.Add("--continue");
            Add(r, "--model", model);
            Permission(r, permission);
            return r;
        }

        private static void Permission(List<string> r, string p)
        {
            if (p == Permissions.Full) r.Add("--yolo");
            else if (p == Permissions.Auto) Add(r, "--approval-mode", "auto");
        }

        public override RunEvent Read(JsonElement e)
        {
            var r = ReadStreamJson(e);
            // Here what came from the cache is in the input.
            return Str(e, "type") == "result" && e.TryGetProperty("usage", out var u) ? r with { Tokens = Math.Max(0, r.Tokens - Sum(u, "cache_read_input_tokens")) } : r;
        }
    }

    private sealed class Antigravity : Cli
    {
        public override string Id => "agy";
        public override string Label => "Antigravity";
        protected override string[] Headless => ["-p", "--print", "--prompt", "acp", "mcp", "mic-serve", "--hub", "models", "update", "login"];
        public override async Task<List<string>> Models() => AntigravityModels(await Ask("models"));

        public override RunCommand Run(AgentConfig a, string prompt, string? sessionId)
        {
            List<string> r = ["--print=" + prompt, "--output-format", "stream-json"];
            Add(r, "--conversation", sessionId);
            Add(r, "--model", a.Model);
            Add(r, "--effort", a.Effort);
            Permission(r, a.Permission, true);
            r.AddRange(a.ExtraArgs);
            return new(Exe, r, null);
        }

        public override (List<string> Args, Dictionary<string, string> Environment) Exactly(string permission) => permission != Permissions.Safe ? Only()
            : throw new ArgumentException("Antigravity has no mode that asks before everything, so an agent cannot open it as safe. Use --permission auto, if the agent has it, or another CLI.");

        public override List<string> Open(string? sessionId, bool resumeLast, string? model, string permission, bool fork = false)
        {
            List<string> r = [];
            if (sessionId is not null) Add(r, "--conversation", sessionId); else if (resumeLast) r.Add("--continue");
            Add(r, "--model", model);
            Permission(r, permission, false);
            return r;
        }

        private static void Permission(List<string> r, string p, bool headless)
        {
            if (p == Permissions.Full) r.Add("--dangerously-skip-permissions");
            else if (p == Permissions.Auto) Add(r, "--mode", "auto");
            else if (headless) Add(r, "--mode", "plan");
        }

        public override RunEvent Read(JsonElement e) => Str(e, "event") switch
        {
            "init" => new(Str(e, "conversation_id")),
            "result" => Str(e, "result", "status") == "SUCCESS"
                ? new(Str(e, "result", "conversation_id"), Final: Str(e, "result", "response") ?? "")
                : new(Str(e, "result", "conversation_id"), Error: Str(e, "result", "error") ?? Str(e, "result", "status") ?? "error"),
            "step_update" when Str(e, "step_update", "state") == "ACTIVE" && Str(e, "step_update", "step_type") is { } t and not ("agent_response" or "user_input" or "system_message") => new(Tool: t),
            "step_update" when e.GetProperty("step_update") is var step && step.TryGetProperty("usage", out var u) && Str(step, "state") == "DONE" => new(Tokens: Sum(u, "input_tokens", "output_tokens"))
            {
                // The ones of "result" are of all the conversation until now.
                Answer = new(DateTimeOffset.Now, null, null, Sum(u, "input_tokens"), Sum(u, "cache_read_tokens"), 0, Sum(u, "output_tokens"), Usage.Number(u, "thinking_tokens"), step.TryGetProperty("duration_seconds", out var t) && t.TryGetDouble(out var x) && x > 0 ? x : null),
            },
            _ => default,
        };
    }
}
