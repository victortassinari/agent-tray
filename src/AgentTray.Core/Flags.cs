using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>What a command line says, apart from the conversation, the model and the first message.</summary>
/// <param name="Keep">The options to give again, as they were written.</param>
/// <param name="Last">It asked for the last conversation of the folder.</param>
/// <param name="Omitted">Names of the ones that are not kept: with a secret, or that this version does not know and so cannot tell where they end.</param>
public sealed record CommandFlags(List<string> Keep, List<string> Omitted, string? Model, string? Folder, bool Last = false);

/// <summary>
/// The options a person opened a CLI with, so that its terminal comes back with the same ones. The tables were taken from the --help of each program:
/// only knowing how many values an option takes tells a value from the first message, which is never kept.
/// </summary>
public static partial class Flags
{
    private enum Kind { Keep, Permission, Model, Folder, Ours, Unknown }
    private sealed record Option(string Name, Kind Kind, List<string> Words, List<string> Values);

    /// <summary>Suffixes: = takes a value, ? may take one, * takes all that come. "Ours" is what is decided at each opening, or belongs only to the first one.</summary>
    private static readonly Dictionary<string, (string Keep, string Permission, string Model, string Folder, string Ours)> Tables = new()
    {
        ["claude"] = ("""
            --add-dir* --agent= --agents= --allow-account-switch --allow-dangerously-skip-permissions --allowedTools* --allowed-tools* --append-system-prompt= --append-system-prompt-file=
            --autocompact= --ax-screen-reader --bare --betas* --brief --channels* --chrome --dangerously-load-development-channels* -d? --debug? --debug-file= --disable-slash-commands
            --disallowedTools* --disallowed-tools* --effort= --exclude-dynamic-system-prompt-sections --fallback-model= --ide --max-budget-usd= --mcp-config* --no-chrome --no-session-persistence
            --plugin-dir= --plugin-url= --prompt-suggestions? --remote-control? --remote-control-session-name-prefix= --restricted --safe-mode --setting-sources= --settings= --strict-mcp-config
            --system-prompt= --system-prompt-file= --system-prompt-snapshot= --tools* --verbose
            """, "--dangerously-skip-permissions --permission-mode=", "--model=", "",
            "-c --continue -r? --resume? --session-id= --fork-session --from-pr? --teleport? --cloud? --environment= -n= --name= -w? --worktree? --tmux --file* --desktop"),
        ["codex"] = ("""
            -c= --config= --enable= --disable= --remote= --remote-auth-token-env= --strict-config --oss --local-provider= -p= --profile= --dangerously-bypass-hook-trust --add-dir= --search
            --no-alt-screen --no-daemon
            """, "-s= --sandbox= -a= --ask-for-approval= --approve-for-me --full-auto --yolo --dangerously-bypass-approvals-and-sandbox", "-m= --model=", "-C= --cd=",
            "--last --all --include-non-interactive --cloud --env= -i* --image* --worktree"),
        ["opencode"] = ("--standalone --server= --log-level= --print-logs", "--auto", "-m= --model=", "", "-c --continue -s= --session= --fork -p= --prompt="),
        ["grok"] = ("""
            --add-dir= --agent= --agents= --allow= --deny= --debug --debug-file= --disable-web-search --disallowed-tools= --fullscreen --leader-socket= --max-turns= --minimal --no-alt-screen --no-memory
            --no-plan --no-subagents --reasoning-effort= --effort= --rules= --sandbox= --system-prompt= --system-prompt-file= --system-prompt-override= --tools=
            """, "--always-approve --permission-mode=", "-m= --model=", "--cwd=",
            "-c --continue -r? --resume? -s= --session-id= --fork-session --restore-code -w? --worktree? --worktree-ref= --ref= --verbatim --oauth --memory-flush"),
        ["qwen"] = ("""
            --telemetry --telemetry-target= --telemetry-otlp-endpoint= --telemetry-otlp-protocol= --telemetry-log-prompts --telemetry-outfile= -d --debug --bare --safe-mode --proxy= --insecure
            --chat-recording --advisor= --workflow-mode= --fallback-model* --system-prompt= --append-system-prompt= --output-style= -s? --sandbox? --sandbox-image= --experimental-lsp
            --restore-ask-user-question --allowed-mcp-server-names* --disable-mcp-server* --mcp-config= --allowed-tools* -e* --extensions* --include-directories* --add-dir* --openai-logging
            --openai-logging-dir= --openai-api-key= --openai-base-url= --screen-reader --max-session-turns= --max-tool-calls= --max-subagent-depth= --core-tools* --exclude-tools*
            --disabled-slash-commands* --auth-type=
            """, "-y --yolo --approval-mode=", "-m= --model=", "", "-c --continue -r? --resume? --session-id= --fork-session -i= --prompt-interactive= --worktree?"),
        ["agy"] = ("--add-dir= --agent= --effort= --log-file= --no-server --project= --remote-agent --remote-control --sandbox --server --settings=", "--dangerously-skip-permissions --mode=", "--model=", "",
            "-c --continue -r= --resume= --conversation= -i= --prompt-interactive= --new-project"),
    };

    private static readonly Dictionary<string, Dictionary<string, (char Takes, Kind Kind)>> Known = Tables.ToDictionary(t => t.Key, t =>
    {
        var r = new Dictionary<string, (char, Kind)>();
        foreach (var (words, kind) in new[] { (t.Value.Keep, Kind.Keep), (t.Value.Permission, Kind.Permission), (t.Value.Model, Kind.Model), (t.Value.Folder, Kind.Folder), (t.Value.Ours, Kind.Ours) })
            foreach (var w in words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                r.Add(w.TrimEnd('=', '?', '*'), (w[^1] is '=' or '?' or '*' ? w[^1] : ' ', kind));
        return r;
    });

    /// <summary>What this command line says. The first word is the program.</summary>
    public static CommandFlags Of(string cli, IReadOnlyList<string> args)
    {
        var (options, loose) = Read(cli, args.Skip(1).ToList());
        List<string> keep = [], omitted = [];
        foreach (var o in options)
            if (o.Kind == Kind.Unknown && (o.Values.Count > 0 || Secrets.IsName(o.Name)) || o.Kind == Kind.Keep && Private(o)) omitted.Add(o.Name);
            else if (o.Kind is Kind.Keep or Kind.Permission or Kind.Unknown) keep.AddRange(o.Words);
        var folder = options.LastOrDefault(o => o.Kind == Kind.Folder)?.Values.FirstOrDefault() ?? (cli == "opencode" ? loose.FirstOrDefault(Directory.Exists) : null);
        return new(keep, [.. omitted.Distinct()], options.LastOrDefault(o => o.Kind == Kind.Model)?.Values.FirstOrDefault(), folder, options.Any(o => o.Kind == Kind.Ours && o.Name is "--continue" or "-c" or "--last" && o.Kind == Kind.Ours));
    }

    /// <summary>
    /// The arguments to open it again. Its own words for the permission come back only while they mean what the person chose here; nothing that is already
    /// there is said twice. What does not fit on the way is left out, and its name goes to <paramref name="left"/>.
    /// </summary>
    public static List<string> Open(Cli cli, List<string>? flags, string? sessionId, bool resumeLast, string? model, string permission, bool fork = false, Func<string, bool>? fits = null, List<string>? left = null)
    {
        var options = Read(cli.Id, flags ?? []).Options;
        var mine = options.Where(o => o.Kind == Kind.Permission).ToList();
        var same = mine.Count > 0 && Hub.PermissionOf([.. mine.SelectMany(o => o.Words)]) == permission;
        var r = cli.Open(sessionId, resumeLast, model, same ? Permissions.Safe : permission, fork);
        var said = new HashSet<string>();
        foreach (var o in options.Where(o => o.Kind is Kind.Keep or Kind.Unknown || same && o.Kind == Kind.Permission))
            if (fits is not null && !o.Words.All(fits)) left?.Add(o.Name);
            else if (said.Add(string.Join('\0', o.Words))) r.AddRange(o.Words);
        return r;
    }

    private static (List<Option> Options, List<string> Loose) Read(string cli, List<string> args)
    {
        var known = Known[cli];
        List<Option> r = [];
        List<string> loose = [];
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (a == "--") break; // from here on it is the message
            if (a.Length < 2 || a[0] != '-') { loose.Add(a); continue; }
            var cut = a.IndexOf('=');
            var (name, value) = cut > 0 ? (a[..cut], a[(cut + 1)..]) : (a, null);
            if (cli == "agy" && name.Length > 2 && name[1] != '-') name = "-" + name; // it takes one hyphen or two
            if (!known.TryGetValue(name, out var k))
            {
                // -cname=value and -mname, together.
                if (a[1] != '-' && a.Length > 2 && known.TryGetValue(a[..2], out k) && k.Takes is '=' or '*') (name, value) = (a[..2], a[2..]);
                else
                {
                    if (!Word().IsMatch(name)) continue;
                    // What comes after may be its value or the first message: with either, it cannot be repeated safely.
                    r.Add(new(name, Kind.Unknown, [a], value is not null ? [value] : [.. args.Skip(i + 1).Take(1).Where(v => !v.StartsWith('-'))]));
                    continue;
                }
            }
            List<string> words = [a], values = value is null ? [] : [value];
            if (value is null)
                while (i + 1 < args.Count && (k.Takes == '=' && values.Count == 0 || k.Takes is '?' or '*' && !args[i + 1].StartsWith('-') && (k.Takes == '*' || values.Count == 0)))
                {
                    words.Add(args[++i]);
                    values.Add(args[i]);
                }
            if (k.Takes == '=' && values.Count == 0) continue;
            // `--add-dir ../a "fix the build"`: the program takes the message for one more value. It is still the message.
            while (k.Takes is '*' or '?' && values.Count > 0 && Message(values[^1])) { values.RemoveAt(values.Count - 1); words.RemoveAt(words.Count - 1); }
            if (k.Takes == '*' && values.Count == 0) continue;
            // Written here at each opening.
            if (cli == "codex" && k.Kind == Kind.Keep && values is ["check_for_update_on_startup=false"]) continue;
            if (cli == "claude" && InWriting.Ours(name, values)) continue;
            r.Add(new(name, k.Kind, words, values));
        }
        return (r, loose);
    }

    /// <summary>Words with spaces between them that are neither a rule, as Bash(git *), nor settings, nor a path.</summary>
    private static bool Message(string v) => v.Any(char.IsWhiteSpace) && !v.Contains('(') && !v.StartsWith('{') && !Path.Exists(v);

    private static bool Private(Option o) => o.Name != "--remote-auth-token-env" && o.Values.Count > 0 && (Secrets.IsName(o.Name)
        || o.Values.Any(v => !Path.Exists(v) && !Number().IsMatch(v) && (Secrets.Hide(v) != v || o.Name is "--mcp-config" or "--settings" or "--agents" or "-c" or "--config" && Environments().IsMatch(v))));

    [GeneratedRegex(@"^--?[A-Za-z][\w-]*$")] private static partial Regex Word();
    /// <summary>A limit of tokens is not a token.</summary>
    [GeneratedRegex(@"^([\w.]+=)?(\d+|true|false)$")] private static partial Regex Number();
    /// <summary>Where the settings of a server keep what it signs in with, under any name.</summary>
    [GeneratedRegex(@"\b(env|headers|http_headers)\b", RegexOptions.IgnoreCase)] private static partial Regex Environments();
}
