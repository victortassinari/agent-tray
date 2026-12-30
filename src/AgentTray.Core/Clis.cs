using System.Text.Json;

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
public readonly record struct RunEvent(string? SessionId = null, string? Text = null, string? Final = null, string? Tool = null, string? Error = null);

public sealed record RunCommand(string Exe, List<string> Args, string? Stdin);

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
    /// <summary>Arguments for a person's terminal. <paramref name="fork"/> opens a copy, so as not to fight with an agent that uses the session.</summary>
    public abstract List<string> Open(string? sessionId, bool resumeLast, string? model, string permission, bool fork = false);
    public abstract RunEvent Read(JsonElement line);

    /// <summary>Is this command line a session with a person in front of it?</summary>
    public bool IsTerminal(IReadOnlyList<string> args) => !args.Skip(1).Any(a => Headless.Contains(a.Split('=')[0]));

    public static readonly IReadOnlyList<Cli> All = [new Claude(), new Codex(), new OpenCode(), new Grok(), new Qwen(), new Antigravity()];
    public static Cli Get(string id) => All.FirstOrDefault(c => c.Id == id) ?? throw new ArgumentException($"Unknown CLI: {id}");

    public string? Find() => Programs.Find(Program);

    protected string Exe => Find() ?? throw new InvalidOperationException($"{Label} was not found in PATH.");

    protected static void Add(List<string> args, string flag, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) { args.Add(flag); args.Add(value.Trim()); }
    }

    protected static string? Str(JsonElement e, params string[] path)
    {
        foreach (var p in path)
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out e)) return null;
        return e.ValueKind == JsonValueKind.String ? e.GetString() : null;
    }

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
                return failed ? new(session, Error: result ?? Str(e, "subtype") ?? "error") : new(session, Final: result ?? "");
            default:
                return new(session);
        }
    }

    private sealed class Claude : Cli
    {
        public override string Id => "claude";
        public override string Label => "Claude Code";
        protected override string[] Headless => ["-p", "--print", "mcp", "daemon", "agents", "attach", "logs", "--bg", "--background", "update", "doctor", "plugin"];

        public override RunCommand Run(AgentConfig a, string prompt, string? sessionId)
        {
            List<string> r = ["-p", "--output-format", "stream-json", "--verbose"];
            Add(r, "--resume", sessionId);
            if (sessionId is null) Add(r, "--name", a.Name);
            Add(r, "--model", a.Model);
            Add(r, "--effort", a.Effort);
            Permission(r, a.Permission, true);
            if (!string.IsNullOrWhiteSpace(a.McpConfig)) { r.Add("--strict-mcp-config"); r.Add("--mcp-config=" + a.McpConfig); }
            r.AddRange(a.ExtraArgs);
            return new(Exe, r, prompt);
        }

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
        protected override string[] Headless => ["exec", "e", "mcp", "mcp-server", "app-server", "login", "logout", "update", "sandbox"];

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

        public override List<string> Open(string? sessionId, bool resumeLast, string? model, string permission, bool fork = false)
        {
            List<string> r = sessionId is not null ? [fork ? "fork" : "resume", sessionId] : resumeLast ? ["resume", "--last"] : [];
            Add(r, "--model", model);
            // Reopened hidden after a restart, it would stop at a question about updating.
            if (r.Count > 0) Add(r, "-c", "check_for_update_on_startup=false");
            if (permission == Permissions.Full) r.Add("--dangerously-bypass-approvals-and-sandbox");
            return r;
        }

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
            "turn.completed" => new(Final: ""),
            "turn.failed" => new(Error: Str(e, "error", "message") ?? "turn failed"),
            _ => default,
        };
    }

    private sealed class OpenCode : Cli
    {
        public override string Id => "opencode";
        public override string Label => "opencode";
        protected override string[] Headless => ["run", "serve", "web", "acp", "mcp", "auth", "stats", "upgrade", "models"];

        public override RunCommand Run(AgentConfig a, string prompt, string? sessionId)
        {
            List<string> r = ["run", "--format", "json"];
            Add(r, "--session", sessionId);
            Add(r, "--model", a.Model);
            if (a.Permission != Permissions.Safe) r.Add("--auto");
            r.AddRange(a.ExtraArgs);
            return new(Exe, r, prompt);
        }

        public override List<string> Open(string? sessionId, bool resumeLast, string? model, string permission, bool fork = false)
        {
            List<string> r = [];
            if (sessionId is not null) Add(r, "--session", sessionId); else if (resumeLast) r.Add("--continue");
            Add(r, "--model", model);
            return r;
        }

        public override RunEvent Read(JsonElement e) => Str(e, "type") switch
        {
            "text" => new(Str(e, "sessionID"), Text: Str(e, "part", "text")),
            "tool_use" => new(Str(e, "sessionID"), Tool: Str(e, "part", "tool")),
            "step_finish" when Str(e, "part", "reason") == "stop" => new(Str(e, "sessionID"), Final: ""),
            "error" => new(Str(e, "sessionID"), Error: Str(e, "error", "data", "message") ?? Str(e, "error", "name") ?? "error"),
            _ => new(Str(e, "sessionID")),
        };
    }

    private sealed class Grok : Cli
    {
        public override string Id => "grok";
        public override string Label => "Grok";
        protected override string[] Headless => ["-p", "--single", "--prompt-file", "--prompt-json", "agent", "agent-host", "leader", "worker", "mcp", "update", "login"];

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

        public override RunEvent Read(JsonElement e) => ReadStreamJson(e);
    }

    private sealed class Qwen : Cli
    {
        public override string Id => "qwen";
        public override string Label => "Qwen Code";
        protected override string[] Headless => ["-p", "--prompt", "-o", "--output-format", "mcp", "serve", "sessions", "agents", "extensions"];

        public override RunCommand Run(AgentConfig a, string prompt, string? sessionId)
        {
            List<string> r = ["--output-format", "stream-json"];
            Add(r, "--resume", sessionId);
            Add(r, "--model", a.Model);
            Permission(r, a.Permission);
            r.AddRange(a.ExtraArgs);
            return new(Exe, r, prompt);
        }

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

        public override RunEvent Read(JsonElement e) => ReadStreamJson(e);
    }

    private sealed class Antigravity : Cli
    {
        public override string Id => "agy";
        public override string Label => "Antigravity";
        protected override string[] Headless => ["-p", "--print", "--prompt", "acp", "mcp", "mic-serve", "--hub", "models", "update", "login"];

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
            _ => default,
        };
    }
}
