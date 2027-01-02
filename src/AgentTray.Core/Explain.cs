using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>
/// What a question is, in plain words, for who answers it from the phone: what it asks, what each answer does, which one is advised, and the risk. It comes from rules, never from a model,
/// and says so when it does not know. It goes in the place of the words of the program, which the owner sees when they ask for them; where it knows nothing, those words are there at once.
/// Of what an agent wrote it repeats only the names of programs, files and places.
/// </summary>
internal static partial class Explain
{
    /// <param name="Options">One line for each answer, with its number. Null when the words of who asks say it better.</param>
    /// <param name="Known">False: the words of the program have to be there too, because these are not enough to decide.</param>
    internal sealed record Meaning(string Asks, string? Options, string Advice, string Risk, bool Known = true)
    {
        public override string ToString() => (Asks.Length == 0 ? "" : Texts.T($"*It asks:* {Asks}\n", $"*O que pede:* {Asks}\n")) + (Options is null ? "" : Options + "\n")
            + Texts.T($"*Advice:* {Advice}", $"*Recomendo:* {Advice}") + (Risk.Length == 0 ? "" : Texts.T($"\n*Risk:* {Risk}", $"\n*Risco:* {Risk}"));
    }

    /// <summary>From what does less to what does more: the worst part of a command is the one that counts.</summary>
    private enum Risk { Reads, Runs, Changes, Goes, Destroys, Unknown }

    private sealed record Known(string En, string Pt, Risk Risk) { public string Said => Texts.T(En, Pt); }

    private static Known K(string en, string pt, Risk risk) => new(en, pt, risk);
    private static readonly Known Lists = K("looks at files or folders", "olha arquivos ou pastas", Risk.Reads), Prints = K("prints text", "escreve texto na tela", Risk.Reads),
        Installs = K("downloads and installs packages", "baixa e instala pacotes", Risk.Goes), Builds = K("builds or runs the code of the project", "compila ou roda o código do projeto", Risk.Runs),
        Anything = K("runs a program that may do anything", "roda um programa que pode fazer qualquer coisa", Risk.Unknown), Downloads = K("gets something from the internet", "busca algo na internet", Risk.Goes),
        Moves = K("copies, moves or creates files", "copia, move ou cria arquivos", Risk.Changes), Deletes = K("deletes files", "apaga arquivos", Risk.Destroys);

    /// <summary>A program, or a program and its first word. Only what is sure: anything else is said not to be known.</summary>
    private static readonly Dictionary<string, Known> Programs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ls"] = Lists, ["dir"] = Lists, ["cat"] = Lists, ["head"] = Lists, ["tail"] = Lists, ["pwd"] = Lists, ["cd"] = Lists, ["wc"] = Lists, ["file"] = Lists, ["stat"] = Lists, ["du"] = Lists, ["df"] = Lists, ["tree"] = Lists,
        ["find"] = Lists, ["grep"] = Lists, ["rg"] = Lists, ["diff"] = Lists, ["which"] = Lists, ["get-childitem"] = Lists, ["get-content"] = Lists, ["select-string"] = Lists, ["test-path"] = Lists, ["get-item"] = Lists,
        ["set-location"] = Lists, ["sed"] = Lists, ["sort"] = Lists, ["uniq"] = Lists, ["cut"] = Lists, ["jq"] = Lists,
        ["echo"] = Prints, ["printf"] = Prints, ["date"] = Prints, ["whoami"] = Prints, ["write-output"] = Prints, ["write-host"] = Prints, ["sleep"] = K("waits", "espera um tempo", Risk.Reads), ["true"] = Prints,
        ["ps"] = K("lists programs that are running", "lista programas abertos", Risk.Reads), ["get-process"] = K("lists programs that are running", "lista programas abertos", Risk.Reads),
        ["mkdir"] = K("creates a folder", "cria uma pasta", Risk.Changes), ["touch"] = Moves, ["cp"] = Moves, ["mv"] = Moves, ["copy-item"] = Moves, ["move-item"] = Moves, ["new-item"] = Moves, ["tee"] = Moves, ["set-content"] = Moves,
        ["add-content"] = Moves, ["out-file"] = Moves, ["ln"] = Moves, ["chmod"] = K("changes who may use a file", "muda quem pode usar um arquivo", Risk.Changes), ["chown"] = K("changes the owner of a file", "muda o dono de um arquivo", Risk.Changes),
        ["rm"] = Deletes, ["rmdir"] = Deletes, ["del"] = Deletes, ["remove-item"] = Deletes, ["shred"] = Deletes,
        ["kill"] = K("closes a program", "fecha um programa", Risk.Destroys), ["pkill"] = K("closes programs", "fecha programas", Risk.Destroys), ["taskkill"] = K("closes a program", "fecha um programa", Risk.Destroys), ["stop-process"] = K("closes a program", "fecha um programa", Risk.Destroys),
        ["curl"] = Downloads, ["wget"] = Downloads, ["invoke-webrequest"] = Downloads, ["iwr"] = Downloads, ["invoke-restmethod"] = Downloads, ["irm"] = Downloads,
        ["ssh"] = K("runs something on another computer", "roda algo em outro computador", Risk.Goes), ["scp"] = K("copies files between computers", "copia arquivos entre computadores", Risk.Goes), ["rsync"] = K("copies files, maybe to another computer", "copia arquivos, talvez para outro computador", Risk.Goes),
        ["git status"] = K("looks at the state of the repository", "olha o estado do repositório", Risk.Reads), ["git log"] = K("looks at the history", "olha o histórico", Risk.Reads), ["git diff"] = K("looks at the changes", "olha as mudanças", Risk.Reads), ["git show"] = K("looks at a commit", "olha um commit", Risk.Reads),
        ["git fetch"] = K("gets news from the server, without changing your files", "busca novidades do servidor, sem mudar seus arquivos", Risk.Reads), ["git add"] = K("marks files for the next commit", "separa arquivos para o próximo commit", Risk.Changes),
        ["git commit"] = K("saves the changes in the local history", "salva as mudanças no histórico local", Risk.Changes), ["git pull"] = K("gets and joins the changes of the server", "traz e junta as mudanças do servidor", Risk.Changes), ["git checkout"] = K("changes branch, or throws away changes of files", "troca de branch, ou descarta mudanças de arquivos", Risk.Destroys),
        ["git switch"] = K("changes branch", "troca de branch", Risk.Changes), ["git merge"] = K("joins two branches", "junta dois branches", Risk.Changes), ["git rebase"] = K("rewrites commits", "reescreve commits", Risk.Destroys), ["git stash"] = K("puts changes aside", "guarda mudanças à parte", Risk.Changes),
        ["git push"] = K("sends the commits to the server, where others may see them", "envia os commits ao servidor, onde outros podem ver", Risk.Goes), ["git reset"] = K("undoes commits or throws changes away", "desfaz commits ou descarta mudanças", Risk.Destroys), ["git clean"] = K("deletes files that are not in git", "apaga arquivos que não estão no git", Risk.Destroys),
        ["git restore"] = K("throws away changes of files", "descarta mudanças de arquivos", Risk.Destroys), ["git clone"] = K("downloads a repository", "baixa um repositório", Risk.Goes),
        ["gh pr"] = K("works with a pull request on GitHub", "mexe num pull request no GitHub", Risk.Goes), ["gh release"] = K("works with a release on GitHub", "mexe numa versão publicada no GitHub", Risk.Goes), ["gh issue"] = K("works with an issue on GitHub", "mexe num issue no GitHub", Risk.Goes),
        ["npm install"] = Installs, ["npm i"] = Installs, ["npm ci"] = Installs, ["pip install"] = Installs, ["pnpm install"] = Installs, ["yarn add"] = Installs, ["winget install"] = Installs, ["apt install"] = Installs, ["apt-get install"] = Installs, ["brew install"] = Installs,
        ["npm publish"] = K("publishes a package for everyone", "publica um pacote para todos", Risk.Goes), ["npm test"] = Builds, ["npm run"] = Builds, ["npm start"] = Builds, ["dotnet build"] = Builds, ["dotnet test"] = Builds, ["dotnet run"] = Builds, ["dotnet restore"] = Installs,
        ["cargo build"] = Builds, ["cargo test"] = Builds, ["go build"] = Builds, ["go test"] = Builds, ["make"] = Builds, ["pytest"] = Builds,
        ["node"] = Anything, ["python"] = Anything, ["python3"] = Anything, ["bash"] = Anything, ["sh"] = Anything, ["pwsh"] = Anything, ["powershell"] = Anything, ["npx"] = K("downloads and runs a program", "baixa e roda um programa", Risk.Unknown),
        ["docker ps"] = K("lists containers", "lista contêineres", Risk.Reads), ["docker logs"] = K("reads the log of a container", "lê o registro de um contêiner", Risk.Reads),
        ["shutdown"] = K("turns off or restarts the computer", "desliga ou reinicia o computador", Risk.Destroys), ["restart-computer"] = K("restarts the computer", "reinicia o computador", Risk.Destroys),
    };

    /// <summary>
    /// The options with which a program that only looks still only looks. With any other, what it does is not known. No pattern: any option. Nothing here may run, write or send.
    /// </summary>
    private static readonly Dictionary<string, string?> Safe = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ls"] = null, ["dir"] = null, ["cat"] = null, ["head"] = null, ["tail"] = null, ["pwd"] = null, ["cd"] = null, ["wc"] = null, ["stat"] = null, ["du"] = null, ["df"] = null, ["which"] = null, ["cut"] = null, ["jq"] = null,
        ["grep"] = null, ["diff"] = null, ["get-childitem"] = null, ["get-content"] = null, ["select-string"] = null, ["test-path"] = null, ["get-item"] = null, ["set-location"] = null, ["get-process"] = null,
        ["echo"] = null, ["printf"] = null, ["write-output"] = null, ["write-host"] = null, ["whoami"] = null, ["sleep"] = null, ["true"] = null, ["ps"] = null,
        ["file"] = "-[bikL]+", ["tree"] = "-[adfL]+", ["uniq"] = "-[cdui]+", ["sort"] = @"-[nrufhVbd]+|-k[\d,nr.]*", ["date"] = "-[uR]", ["sed"] = "-n",
        ["rg"] = "-[nilcoweFSuvHNABCgtT]+|--(?:files|hidden|no-heading|line-number|ignore-case|count|glob|type|fixed-strings)",
        ["find"] = "-(?:i?name|i?path|type|maxdepth|mindepth|not|o|a|size|mtime|mmin|newer|print|empty|prune)",
        ["git status"] = "-[sbu]+|--(?:short|porcelain|branch)", ["git fetch"] = "-[pqt]+|--(?:all|prune|tags|quiet)", ["docker ps"] = "-[aqn]+|--all", ["docker logs"] = "-[ft]+|--(?:tail|since)",
        ["git log"] = Shown, ["git diff"] = Shown, ["git show"] = Shown,
    };
    private const string Shown = @"-[spbwn]+|-\d+|--|--(?:stat|oneline|name-only|name-status|cached|staged|all|graph|decorate|shortstat|no-merges)|--(?:format|pretty|author|since|until|grep)=[\s\S]*";

    /// <summary>With one of these, a program does more than its name says, or works on something else than the project.</summary>
    [GeneratedRegex(@"^(?:-f|--file|-C|--prefix|--makefile|--directory|--manifest-path|--upload-pack|--receive-pack|--exec|-c|--config|--script-shell|--node-options)(?:=|$)|^-[fC].")] private static partial Regex Elsewhere();
    [GeneratedRegex(@"^(?:--force|-f|--hard|--force-with-lease|--delete|-d|--mirror|--discard-changes|\+.*)(?:=|$)", RegexOptions.IgnoreCase)] private static partial Regex Forces();
    [GeneratedRegex(@"^(?:-X.*|--request|--data.*|--json|-d.*|-F.*|--form.*|-T.*|--upload-file|-method|-body|-infile|-form|--post.*|--body.*|-K.*|--config|-u.*|-H.*|--header.*|-headers)$", RegexOptions.IgnoreCase)] private static partial Regex Sends();
    [GeneratedRegex(@"^\d+(?:,(?:\d+|\$))?p$")] private static partial Regex Pages();
    [GeneratedRegex(@"^[\w-]+(?:/[\w.-]+)*$")] private static partial Regex Plain();
    [GeneratedRegex(@"^(?:timeout|run_in_background): \S+$")] private static partial Regex Extra();
    [GeneratedRegex(@"^\s*(?:Do you want to \b.*|Run this command\?|Allow execution of\b.*|Permitir a execução de: .*)$")] private static partial Regex Asked();
    [GeneratedRegex(@"^[\w.@+-]{1,40}$")] private static partial Regex Name();

    /// <summary>
    /// A command in its parts and words, as bash and PowerShell would both read it. What they read each in its way, or may have another command inside, is odd: then nobody says that it is harmless.
    /// A redirection is a word of its own.
    /// </summary>
    private static (List<List<string>> Parts, bool Odd, bool Writes) Words(string text)
    {
        var (parts, words, word, odd, writes, open) = (new List<List<string>>(), new List<string>(), new System.Text.StringBuilder(), false, false, false);
        void Word() { if (open) words.Add(word.ToString()); word.Clear(); open = false; }
        void Part() { Word(); if (words.Count > 0) parts.Add(words); words = []; }
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\n';
            if (c == '\n' || c == ';' || c == '|') Part();
            else if (c == '&') Part();
            else if (c is ' ' or '\t') Word();
            else if (c == '#' && !open) { while (i + 1 < text.Length && text[i + 1] != '\n') if (text[++i] is '\u2028' or '\u2029' || char.IsControl(text[i])) odd = true; }
            else if (c is '"' or '\'')
            {
                var end = text.IndexOf(c, i + 1);
                if (end < 0) { odd = true; end = text.Length; }
                var inside = text[(i + 1)..end];
                // What looks like an option only after the quotes are gone, or goes on beside them.
                if (open && !(word.ToString() is var so && so.StartsWith("--") && so.EndsWith('=')) || inside.StartsWith('-') || end + 1 < text.Length && text[end + 1] is not (' ' or '\t' or '\n' or ';' or '|' or '&')) odd = true;
                if (inside.Any(x => x is '\n' or (>= '‘' and <= '„') or (>= '–' and <= '―') || char.IsControl(x)) || c == '"' && (inside.IndexOfAny(['$', '`']) >= 0 || inside.EndsWith('\\'))) odd = true;
                word.Append(inside); open = true; i = end;
            }
            else if (c == '>')
            {
                // Only the two places where nothing is kept, and one exit into the other, do not write.
                var rest = text[(i + 1)..];
                var way = Nowhere().Match(rest);
                if (open && word.ToString() is not ("1" or "2")) { writes = true; Word(); } else { word.Clear(); open = false; }
                if (way.Success) i += way.Length; else { writes = true; if (next is '>' or '&') i++; }
            }
            else if (c == '\\' ? open && word.Length >= 2 && char.IsAsciiLetter(word[0]) && word[1] == ':' && char.IsLetterOrDigit(next) : char.IsLetterOrDigit(c) || "_./:=,+-~*?[]%@".Contains(c))
            {
                if (!open && c is '*' or '?' or '[' or '@' && !open) odd = true; // a file may have the name of an option
                word.Append(c); open = true;
            }
            else { odd = true; word.Append(c); open = true; }
        }
        Part();
        return (parts, odd, writes);
    }

    [GeneratedRegex(@"^(?:&[12]|\s?/dev/null|\s?\$null)(?=[\s;|]|$)")] private static partial Regex Nowhere();

    /// <summary>What a command does, part by part. Null when there is no command.</summary>
    /// <param name="broken">It was read from a screen, that breaks long lines: two commands may look like one.</param>
    private static (string Does, Risk Risk, bool Admin)? Command(string? text, bool broken)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var (does, strange, risk, admin, away) = (new List<string>(), new List<string>(), Risk.Reads, false, false);
        var (parts, inside, writes) = Words(text);
        var named = Secrets.Hide(text) == text;
        foreach (var words in parts)
        {
            while (words.Count > 0 && words[0] is "sudo" or "doas" or "time" or "nice") { admin |= words[0] is "sudo" or "doas"; words.RemoveAt(0); }
            if (words.Count == 0) { inside = true; continue; }
            var name = words[0];
            var exe = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
            if (exe) name = name[..^4];
            if (words.Count > 3 && name == "git" && words[1] == "-C" && words[2].All(x => char.IsLetterOrDigit(x) || "/\\:._-~".Contains(x))) { words.RemoveRange(1, 2); away = true; }
            var (key, rest) = words.Count > 1 && Programs.ContainsKey($"{name} {words[1]}") ? ($"{name} {words[1]}", words[2..]) : (name, words[1..]);
            var options = rest.Where(w => w.StartsWith('-') || w.StartsWith('+')).ToList();
            // A path, or a variable before it, makes it another program.
            if (!Programs.TryGetValue(key, out var one)) { strange.Add(named && Name().IsMatch(name) ? $"`{name}`" : Texts.T("a part of it", "uma parte dele")); continue; }
            var (said, its) = (one.Said, one.Risk);
            if (key == "find" && options.Contains("-delete")) (said, its) = (Texts.T("changes or deletes files", "muda ou apaga arquivos"), Risk.Destroys);
            else if (its == Risk.Reads && (exe && name != "git" || !Looks(key, rest, options)) || its == Risk.Runs && !rest.All(w => Usual().IsMatch(w) || key.StartsWith("dotnet ") && w is "-c")) { strange.Add(Texts.T($"`{key}` with those options", $"`{key}` com essas opções")); continue; }
            else if (its is Risk.Changes or Risk.Goes && one != Downloads && !key.StartsWith("gh ") && rest.Any(o => Elsewhere().IsMatch(o)) && !(key is "git push" or "git commit" or "cp" or "mv")) { strange.Add(Texts.T($"`{key}` with those options", $"`{key}` com essas opções")); continue; }
            if (one == Downloads && rest.Any(o => Sends().IsMatch(o))) said = Texts.T("sends something to the internet", "envia algo para a internet");
            if (name == "git" && its != Risk.Reads && rest.Any(o => Forces().IsMatch(o))) (said, its) = (said + Texts.T(", by force", ", à força"), Risk.Destroys);
            if (key == "git stash" && rest.Any(w => w is "clear" or "drop")) (said, its) = (Texts.T("throws away changes that were put aside", "joga fora mudanças guardadas à parte"), Risk.Destroys);
            // In another folder git follows the settings of that one, and they may run programs.
            away |= key is "cd" or "set-location";
            if (away && name == "git" && its == Risk.Reads) its = Risk.Runs;
            if (named && one == Deletes && Named(rest.Where(w => !options.Contains(w)).Select(w => Place().IsMatch(w) ? w : "")) is { } which) said += ": " + which;
            if (named && one == Anything) said += $" ({Named(rest.Where(w => !options.Contains(w)).Take(1).Select(w => Place().IsMatch(w) ? w : "").Prepend(key))})";
            if (named && one == Downloads && Named(rest.Where(w => w.Contains("://")).Select(w => Uri.TryCreate(w, UriKind.Absolute, out var u) && Host().IsMatch(u.Host) ? u.Host : "").Distinct()) is { } where) said += $" ({where})";
            if (!does.Contains(said)) does.Add(said);
            if (its > risk) risk = its;
        }
        if (writes) { does.Add(Texts.T("writes in a file", "grava num arquivo")); if (risk < Risk.Changes) risk = Risk.Changes; }
        if (broken && text.Split('\n').Any(l => l.Length >= 60)) { strange.Add(Texts.T("a long line that the screen broke", "uma linha longa que a tela quebrou")); inside = true; }
        var some = does.Count == 0 ? "" : string.Join("; ", does.Take(4)) + (does.Count > 4 ? Texts.T($"; and {does.Count - 4} more things", $"; e mais {does.Count - 4} coisas") : "");
        if (some.Length > 0) some = Texts.T("It ", "Ele ") + some;
        if (strange.Count > 0 || inside)
        {
            var not = strange.Count > 0 ? Texts.T($"I do not know what {string.Join(", ", strange.Distinct().Take(3))} does", $"não sei dizer o que {string.Join(", ", strange.Distinct().Take(3))} faz")
                : Texts.T("it is written in a way that may have other commands inside, and I cannot explain it", "está escrito de um jeito que pode ter outros comandos dentro, e não sei explicar");
            (some, risk) = (some.Length == 0 ? char.ToUpperInvariant(not[0]) + not[1..] : $"{some}; {not}", risk == Risk.Destroys ? risk : Risk.Unknown);
        }
        return (some, risk, admin);
    }

    /// <summary>The first names, and how many more there are. One that cannot be shown counts as one more.</summary>
    private static string? Named(IEnumerable<string> names)
    {
        var all = names.ToList();
        var good = all.Where(n => n.Length > 0).Take(3).ToList();
        return good.Count == 0 ? null : string.Join(", ", good.Select(n => $"`{n}`")) + (all.Count > good.Count ? Texts.T($" and {all.Count - good.Count} more", $" e mais {all.Count - good.Count}") : "");
    }
    [GeneratedRegex(@"^[\w .@()+~/\\:*-]{1,60}$", RegexOptions.ECMAScript)] private static partial Regex Place();
    [GeneratedRegex(@"^[a-zA-Z0-9.-]{1,60}$")] private static partial Regex Host();

    /// <summary>What the code of the project itself is run with. A path to another place, a setting or another file would make it run something else.</summary>
    [GeneratedRegex(@"^(?:-[qvs]|-m:\d+|-v:\w+|-j\d*|--|--(?:nologo|no-build|no-restore|release|filter|verbose|quiet|silent)|(?!-|\+|/|~|[A-Za-z]:[/\\]|\.\.(?:/|$))(?!.*(?://|/\.\./))[^=\\]*)$")] private static partial Regex Usual();

    private static bool Looks(string key, List<string> rest, List<string> options)
    {
        // An address of another computer is called only by being looked at.
        if (Programs[key] != Prints && rest.Any(w => w.Replace('\\', '/').Contains("//"))) return false;
        if (!Safe.TryGetValue(key, out var safe)) return false;
        if (safe is not null && options.Any(o => !(key == "date" && o[0] == '+') && !Regex.IsMatch(o, $"^(?:{safe})$"))) return false;
        var words = rest.Where(w => !options.Contains(w)).ToList();
        return key switch
        {
            "sed" => options.Count == 1 && rest.Count > 1 && rest[0] == "-n" && Pages().IsMatch(rest[1]), // its scripts write and run
            "uniq" => words.Count < 2 && !words.Any(w => w.IndexOfAny(['*', '?', '[']) >= 0), // the second is where it writes
            "date" => words.Count == 0,
            "git fetch" => words.All(w => Plain().IsMatch(w)),
            _ => true,
        };
    }

    /// <summary>It is the name of a tool and what it was called with, and not a screen: what comes further on is only a part of that.</summary>
    private static bool Record(IReadOnlyList<string> lines) => lines.Count > 1 && Name().IsMatch(lines[0].Trim()) && Field().IsMatch(lines[1]);
    [GeneratedRegex(@"^\w+: ")] private static partial Regex Field();

    /// <summary>The command in the words of a question, whoever asks. Null when it is not about one.</summary>
    /// <param name="list">It is a list of another program, that marks the command with a $.</param>
    private static (string Text, bool Broken)? CommandIn(string text, bool list)
    {
        var lines = text.Split('\n').ToList();
        var first = lines[0].Trim();
        string Rest(int from, bool screen = true)
        {
            var rest = lines.Skip(from).ToList();
            // Only at the end: in the middle it is a part of the command.
            while (rest.Count > 0 && (rest[^1].Trim().Length == 0 || (screen ? Asked() : Extra()).IsMatch(rest[^1]))) rest.RemoveAt(rest.Count - 1);
            return string.Join('\n', rest).Trim();
        }
        if (first is "Bash" or "PowerShell" or "bash" or "shell" or "powershell" && lines.Count > 1 && lines[1].StartsWith("command: ")) { lines[1] = lines[1]["command: ".Length..]; return (Rest(1, false), false); }
        if (first is "Bash command" or "PowerShell command")
        {
            // Right below the title is what the agent says of it, and then the command.
            var about = lines.FindIndex(1, l => l.Trim().Length == 0);
            return (about > 1 && Rest(about) is { Length: > 0 } after ? after : Rest(1), true);
        }
        if (!list || Record(lines)) return null;
        if (first == "Requesting permission for:" || first.StartsWith("? Shell ")) return (Rest(1), true);
        if (lines.FindIndex(l => l.TrimStart().StartsWith("$ ")) is var dollar and >= 0) { lines[dollar] = lines[dollar].TrimStart()[2..]; return (Rest(dollar), true); }
        return null;
    }

    [GeneratedRegex(@"^[\w .@()+-]{1,60}$")] private static partial Regex FileName();
    [GeneratedRegex(@"^(?:file_path|notebook_path): (.+)$|Do you want to (?:create|overwrite|make this edit to|make these edits to|edit|insert) (.+?)\??$", RegexOptions.Multiline)] private static partial Regex File();
    [GeneratedRegex(@"^(?:Write|Edit|MultiEdit|NotebookEdit|(?:Create|Overwrite|Edit|Write)(?: \w+)? (?:file|notebook))\n|Would you like to make the following edits|Apply this change\?|^\s*→ (?:Edit|Write) |^\? (?:Edit|WriteFile) |Do you want to (?:create|overwrite|make this edit to|make these edits to|edit|insert) ", RegexOptions.Multiline)] private static partial Regex Edits();
    [GeneratedRegex(@"^url: https?://([a-zA-Z0-9.-]{1,60})(?=[/:?#\s]|$)", RegexOptions.Multiline)] private static partial Regex Site();
    [GeneratedRegex(@"^(?:Read|Grep|Glob|LS|NotebookRead|Read file|Search)\n")] private static partial Regex Reads();
    [GeneratedRegex(@"^(?:WebFetch|WebSearch|Fetch|Web Search)\n")] private static partial Regex Web();
    [GeneratedRegex(@"^mcp__(?<server>[\w-]+?)__(?<tool>[\w-]+)|MCP server “(?<server>[\w .-]+)” requests|^(?<server>[\w .-]+) - (?<tool>[\w-]+)\s?\(.*\(MCP\)", RegexOptions.Multiline)] private static partial Regex Server();
    [GeneratedRegex(@"^(?:get|list|read|search|find|fetch|show|view|count)(?:_|-|$|(?=[A-Z]))")] private static partial Regex Consults();
    [GeneratedRegex(@"(?:_|-|(?=[A-Z]))(?:and|or|create|update|set|write|mark|replace|run|exec|execute|add|edit|move|upload|apply)(?:_|-|$|(?=[A-Z]))", RegexOptions.IgnoreCase)] private static partial Regex Acts();
    [GeneratedRegex(@"(?:^|_|-)(?:delete|remove|drop|destroy|purge|trash|cancel|revoke)(?:_|-|$)|^(?:delete|remove)[A-Z]")] private static partial Regex Removes();
    [GeneratedRegex(@"(?:^|_|-)(?:send|reply|forward|publish|post|share|invite)(?:_|-|$)|^(?:send|reply|publish)[A-Z]")] private static partial Regex Speaks();

    /// <summary>What is asked, the advice and the risk of something that an agent wants to do. Null when it is not known.</summary>
    private static Meaning? Act(string text, bool list = false)
    {
        text = text.Replace("\r\n", "\n").Replace(Secrets.Broken.ToString(), "").Trim();
        var yes = Texts.T("approve, only for this time.", "aprovar, só esta vez.");
        var asked = Texts.T("approve only if it is what you asked for.", "aprovar só se for o que você pediu.");
        var unsure = Texts.T("if in doubt, deny, and ask the agent to explain it.", "na dúvida, negue e peça ao agente para explicar.");
        Meaning Of(string asks, string advice, string risk) => Approvals.Careful(text) is null ? new(asks, null, advice, risk)
            : new(asks, null, Texts.T("deny, if you did not ask to change the rules or the permissions of an agent.", "negar, se você não pediu para mudar regras ou permissões de um agente."), Texts.T("high: from then on an agent may be able to do more, or follow other rules.", "alto: dali em diante um agente pode passar a fazer mais, ou a seguir outras regras."));
        if (CommandIn(text, list) is var (command, broken) && Command(command, broken) is var (does, risk, admin))
        {
            var asks = Texts.T("to run a command on the computer. ", "rodar um comando no computador. ") + (admin ? Texts.T("As administrator. ", "Como administrador. ") : "") + does + ".";
            if (admin && risk < Risk.Destroys) return Of(asks, asked, Texts.T("high: as administrator it may change anything in the system.", "alto: como administrador, pode mudar qualquer coisa no sistema."));
            if (broken && risk <= Risk.Runs) return new(asks, null, asked, Texts.T("it seems low, but I read it from the screen, that breaks and joins lines. To be sure, ask for the original.", "parece baixo, mas eu li da tela, que quebra e junta linhas. Para ter certeza, peça o original."));
            return risk switch
            {
                Risk.Reads => new(asks, null, yes, Texts.T("low: it only looks, but the agent reads what it finds.", "baixo: só olha, mas o agente lê o que encontrar.")),
                Risk.Runs => Of(asks, Texts.T("approve, if the project is yours or you trust it.", "aprovar, se o projeto é seu ou de confiança."), Texts.T("medium: it does what the code of the project says.", "médio: faz o que o código do projeto mandar.")),
                Risk.Changes => Of(asks, asked, Texts.T("medium: it changes files of the computer.", "médio: muda arquivos do computador.")),
                Risk.Goes => Of(asks, asked, Texts.T("medium to high: it talks to the outside. What is sent or published may not be undone, and what comes may not be trusted.", "médio a alto: fala com o lado de fora. O que é enviado ou publicado pode não ter volta, e o que chega pode não ser confiável.")),
                Risk.Destroys => Of(asks, Texts.T("deny, unless you asked exactly for this.", "negar, a menos que você tenha pedido exatamente isso."), Texts.T("high: what is deleted, closed or overwritten may not come back.", "alto: o que for apagado, fechado ou sobrescrito pode não voltar.")),
                _ => Of(asks, unsure, Texts.T("I cannot tell. A command may do anything that you can do on this computer.", "não sei dizer. Um comando pode fazer tudo o que você pode neste computador.")),
            };
        }
        var named = Secrets.Hide(text) == text;
        if (Reads().IsMatch(text)) return Of(Texts.T("to read or search files.", "ler ou procurar arquivos."), yes, Texts.T("low: nothing changes, but the agent sees what is in them.", "baixo: nada muda, mas o agente vê o que há neles."));
        var top = string.Join('\n', text.Split('\n') is var all4 && Record(all4) ? all4.Take(1) : all4.Take(4));
        if (!top.StartsWith("mcp__") && Edits().IsMatch(text)) return Changing();
        if (Server().Match(top) is { Success: true } s)
        {
            var (server, tool) = (Agent.Short(Secrets.Hide(Approvals.Clean(s.Groups["server"].Value)), 40), s.Groups["tool"].Success ? s.Groups["tool"].Value : "");
            if (!named) server = Texts.T("that the original names", "que o original cita");
            var asks = tool.Length > 0 && named ? Texts.T($"to use the tool `{Agent.Short(tool, 50)}` of the service *{server}*.", $"usar a ferramenta `{Agent.Short(tool, 50)}` do serviço *{server}*.") : Texts.T($"the service *{server}* wants your yes for what is written above.", $"o serviço *{server}* quer o seu sim para o que está escrito acima.");
            if (Removes().IsMatch(tool)) return Of(asks, Texts.T("deny, unless you asked exactly for this.", "negar, a menos que você tenha pedido exatamente isso."), Texts.T("high: by its name, it deletes or cancels something.", "alto: pelo nome, apaga ou cancela algo."));
            if (Speaks().IsMatch(tool)) return Of(asks, asked, Texts.T("high: by its name, it sends or publishes something, and that may not be undone.", "alto: pelo nome, envia ou publica algo, e isso pode não ter volta."));
            if (tool.Length == 0) return Of(asks, asked, Texts.T("I cannot tell what it does there.", "não sei dizer o que ele faz lá.")) with { Known = false };
            if (Consults().IsMatch(tool) && !Acts().IsMatch(tool)) return Of(asks, yes, Texts.T("low, if it does what its name says: it only looks things up there.", "baixo, se fizer o que o nome diz: só consulta coisas lá."));
            return Of(asks, asked, Texts.T("I cannot tell if it only looks or also changes something there.", "não sei dizer se ela só consulta ou também muda algo lá."));
        }
        if (Web().IsMatch(text)) return Of(named && Site().Match(text) is { Success: true } site ? Texts.T($"to open a page of `{site.Groups[1].Value}`, on the internet.", $"abrir uma página de `{site.Groups[1].Value}`, na internet.") : Texts.T("to search or open a page of the internet.", "pesquisar ou abrir uma página da internet."), yes, Texts.T("low: the address and the search go out, and a page may have false instructions.", "baixo: o endereço e a busca saem daqui, e uma página pode ter instruções falsas."));
        return null;

        Meaning Changing()
        {
            var file = File().Matches(text) is { Count: 1 } all && all[0] is var f ? (f.Groups[1].Success ? f.Groups[1].Value : f.Groups[2].Value).Trim().Replace('\\', '/').Split('/')[^1] : "";
            file = named && FileName().IsMatch(file) ? Texts.T($"the file `{file}`", $"o arquivo `{file}`") : Texts.T("a file", "um arquivo");
            return Of(Texts.T($"to create or change {file}.", $"criar ou mudar {file}."), asked, Texts.T("medium: the content of before is replaced. With git, it can be undone.", "médio: o conteúdo de antes é trocado. Com git, dá para desfazer."));
        }
    }

    /// <summary>A permission, answered with yes or no.</summary>
    /// <param name="reach">The yeses that are not only for this time, in the words of the program: they say how far each one goes.</param>
    /// <param name="folder">The one that a question of trust is about.</param>
    internal static Meaning Permission(string text, bool canAllow, IReadOnlyList<string>? reach = null, bool trust = false, bool own = false, string? folder = null)
    {
        var lasting = canAllow ? reach ?? [] : [];
        var no = Texts.T("*Deny*: does not do it, and the agent goes on without it or stops.", "*Negar*: não faz, e o agente segue sem isso ou para.");
        var options = !canAllow ? null : string.Join('\n', [Texts.T("*1*. *Approve*: does it, only this time.", "*1*. *Aprovar*: faz, só desta vez."),
            .. lasting.Select((r, i) => $"*{i + 2}*. {Texts.T("*Always*: does it, and does not ask again for this", "*Sempre*: faz, e não pergunta de novo para isto")}: “{Worded(r)}”"), $"*{lasting.Count + 2}*. {no}"]);
        var said = trust ? Trusting(folder) : own ? new(Texts.T("Agent Tray itself wants your yes for what is written above, about what an agent may do.", "o próprio Agent Tray quer o seu sim para o que está escrito acima, sobre o que um agente pode fazer."), null,
                Texts.T("approve only if you know that agent, and want it to do that.", "aprovar só se você conhece esse agente e quer que ele faça isso."), Texts.T("it is worth from now on, until you change it.", "vale daqui em diante, até você mudar."), false)
            : Act(text) ?? new(Texts.T("I do not know this kind of request. What is known is only what is written above.", "não conheço este tipo de pedido. O que se sabe é só o que está escrito acima."), null,
                Texts.T("if in doubt, deny, and ask the agent to explain it.", "na dúvida, negue e peça ao agente para explicar."), Texts.T("I cannot tell.", "não sei dizer."), false);
        var advice = !canAllow ? Texts.T("see it on the computer before you say yes.", "ver no computador antes de dizer sim.")
            : said.Advice + (lasting.Count > 0 ? Texts.T(" Leave *always* for what you see every day.", " Deixe o *sempre* para o que você vê todo dia.") : "");
        return said with { Options = options, Advice = advice };
    }

    /// <summary>Words of a program, for a line of ours.</summary>
    private static string Worded(string text, int max = 300) => Agent.Short(Approvals.Apart(Secrets.Hide(Approvals.Clean(text))).ReplaceLineEndings(" "), max);

    private static Meaning Trusting(string? folder) => new((string.IsNullOrWhiteSpace(folder) ? Texts.T("if you trust the files of that folder.", "se você confia nos arquivos daquela pasta.") : Texts.T($"if you trust the files of the folder `{Worded(folder, 150)}`.", $"se você confia nos arquivos da pasta `{Worded(folder, 150)}`."))
            + Texts.T(" With a yes, the program works there and follows the settings and rules that are in it.", " Com o sim, o programa trabalha ali e segue as configurações e regras que estão nela."), null,
        Texts.T("yes if the folder is yours; no if it was downloaded or is of someone you do not know.", "sim se a pasta é sua; não se foi baixada ou é de alguém que você não conhece."),
        Texts.T("a folder of others may have settings that run commands.", "uma pasta de terceiros pode ter configurações que rodam comandos."));

    private static string Way(ScreenChoice c) => c.Way is null ? "" : " " + c.Way;
    [GeneratedRegex(@"^\s*This session belongs to another account\s*$")] private static partial Regex OtherAccount();
    [GeneratedRegex(@"^\s*Copy this session to \S+\?\s*$")] private static partial Regex CopySession();
    [GeneratedRegex(@"crossSessionInbound|permission mode class|\bFrom session:", RegexOptions.IgnoreCase)] private static partial Regex Held();
    [GeneratedRegex(@"\bimports?\b.*\b(?:CLAUDE|rules)\b|\bCLAUDE\.md file imports\b", RegexOptions.IgnoreCase)] private static partial Regex Imports();
    [GeneratedRegex(@"\bNew MCP servers? found\b|\bUse this MCP server\b", RegexOptions.IgnoreCase)] private static partial Regex NewServer();
    [GeneratedRegex(@"\bsign[ -]?in\b|\blog ?in\b|\blogin method\b|\bhow you want to use\b|\bauthenticat", RegexOptions.IgnoreCase)] private static partial Regex SignIn();
    [GeneratedRegex(@"\bcolou?r scheme\b|\btext style\b|\btheme\b", RegexOptions.IgnoreCase)] private static partial Regex Theme();
    [GeneratedRegex(@"^(?:Esc: )?(?:cancel|dismiss|close|exit|leave it|sair|skip|interrupt)$", RegexOptions.IgnoreCase)] private static partial Regex Leaving();
    [GeneratedRegex(@"\bbypass", RegexOptions.IgnoreCase)] private static partial Regex Bypass();
    [GeneratedRegex(@"\bPermission required\b|\bRequesting permission\b|\bWould you like to\b|\bDo you want to\b|\bAllow execution\b|\bApply this change\b", RegexOptions.IgnoreCase)] private static partial Regex Asking();
    [GeneratedRegex(@"\((?:Recommended|Recomendad[oa])\)", RegexOptions.IgnoreCase)] private static partial Regex Recommended();

    [GeneratedRegex(@"^(?:No\b|N[ãa]o\b|Reject|Deny|Decline|Cancel|Recusar|Never|Don.t|Back\b|Voltar\b|Continue without)", RegexOptions.IgnoreCase)] private static partial Regex Refuses();
    [GeneratedRegex(@"^(?:Yes(?:, (?:proceed|allow once|continue|I trust this folder))?(?: \(\w\))?$|Allow(?: once)?$|Accept$|Aceitar$|Sim(?:, permitir uma vez)?$|Yes, run\b.*|Deliver$)", RegexOptions.IgnoreCase)] private static partial Regex Once();

    /// <summary>A yes that is not about one time.</summary>
    [GeneratedRegex(@"^(?:Yes, allow external|Yes, I trust|Yes, proceed$|Use this MCP server$)", RegexOptions.IgnoreCase)] private static partial Regex Standing();

    /// <summary>What a known option does. Null when it is not known.</summary>
    internal static string? Does(ChoiceOption o, bool trust) => o.Label is var l && o.Hides ? null
        : l.StartsWith("Never", StringComparison.OrdinalIgnoreCase) ? Texts.T("Refuses now and always", "Recusa agora e sempre")
        : l.StartsWith("Back", StringComparison.OrdinalIgnoreCase) || l.StartsWith("Voltar") ? Texts.T("Decides nothing and goes back", "Não decide nada e volta")
        : l.StartsWith("Tell Claude") ? Texts.T("Asks for a change, without approving", "Pede mudança, sem aprovar")
        : Refuses().IsMatch(l) ? Texts.T("Refuses", "Recusa")
        : l.Contains("auto mode", StringComparison.OrdinalIgnoreCase) || l.Contains("auto-accept", StringComparison.OrdinalIgnoreCase) ? Texts.T("Accepts, and then it works without asking you most things", "Aceita, e daí ele trabalha sem perguntar a maioria das coisas")
        : l.Contains("manually approve", StringComparison.OrdinalIgnoreCase) ? Texts.T("Accepts, and it still asks you at each change", "Aceita, e ele ainda pergunta a cada mudança")
        : o.About.Length > 0 && l.Contains("lways") && !o.Lasts ? Texts.T("Shows what an \"always\" would cover", "Mostra o que um \"sempre\" cobriria")
        // How far it goes is in the words of the program, and nobody says yes to that without reading it.
        : o.Lasts ? Texts.T($"Accepts, and does not ask again for what this says: “{Worded(l)}”", $"Aceita, e não pergunta de novo para o que isto diz: “{Worded(l)}”")
        : Standing().IsMatch(l) && (trust || l != "Yes, proceed") ? Texts.T("Accepts", "Aceita")
        : Once().IsMatch(l) ? Texts.T("Accepts, only this time", "Aceita, só desta vez") : null;

    /// <summary>A question with a list.</summary>
    /// <param name="words">It may also be answered in words.</param>
    /// <param name="esc">What leaves it without choosing, and what the program says that it does. Null when nothing does.</param>
    /// <param name="folder">The one that a question of trust is about.</param>
    internal static Meaning Choice(ScreenChoice c, bool words, string? esc, string? folder = null)
    {
        // What is not known is in the words of the program, marked as such.
        string Options(Func<ChoiceOption, string?>? does = null) => string.Join('\n', c.Options.Select((o, i) => $"*{i + 1}*. {(does is null ? Does(o, c.Trust) : does(o)) ?? $"“{Worded(o.Label, 120)}”"}"
                + (o.Types && words ? Texts.T(" (write it)", " (escreva)") : o.Hides || o.Types ? Texts.T(" (only on the computer)", " (só no computador)") : "")))
            + (esc is null ? "" : Texts.T("\n*0*. Leaves it without choosing", "\n*0*. Sai sem escolher") + (Leaving().IsMatch(esc) ? "" : $" (“{Worded(esc, 80)}”)"));
        int At(Func<ChoiceOption, bool> which) => c.Options.FindIndex(o => which(o)) + 1;
        var number = At(o => Once().IsMatch(o.Label) && !o.Lasts && !o.Hides);
        var text = c.Text.Replace(Secrets.Broken.ToString(), "");
        // Grok writes what the agent says of it, and then the command.
        if (c is { Blind: false, Kind: ChoiceKind.Other } && c.Options.Any(o => o.Label.StartsWith("Never allow: ")) && text.IndexOf('\n') is > 0 and var below) text = "$ " + text[(below + 1)..];
        // The beginning says what it is. Further on may be what an agent wrote.
        var start = string.Join('\n', text.Split('\n').Where(l => l.Trim().Length > 0).Take(3));
        var top = start.Split('\n')[0];
        // A yes and a no are not ways to sign in, nor colors.
        var answers = c.Options.Any(o => Refuses().IsMatch(o.Label) || Once().IsMatch(o.Label));
        Meaning Doing(Meaning it)
        {
            var (asks, _, advice, risk, known) = it;
            if (c.Blind) risk = Texts.T("high: not even the program shows what would be written.", "alto: nem o programa mostra o que seria escrito.");
            return new(asks, Options(), !c.Whole ? Texts.T("see it on the computer: not all of it is here.", "ver no computador: nem tudo está aqui.") : advice + (number > 0 ? Texts.T($" The yes of only this time is *{number}*.", $" O sim de só esta vez é o *{number}*.") : ""), risk, known);
        }
        if (c.Trust) return Trusting(folder) with { Options = Options() };
        if (c.Kind == ChoiceKind.Plan) return new(Texts.T("the agent made a plan and wants your yes to begin. Nothing of it was done yet.", "o agente fez um plano e quer o seu sim para começar. Nada dele foi feito ainda."), Options(),
            (At(o => o.Label.Contains("manually approve", StringComparison.OrdinalIgnoreCase)) is > 0 and var calm ? Texts.T($"ask for the original to read all of it; if it is good, *{calm}*.", $"pedir o original para ler o plano inteiro; se estiver bom, *{calm}*.") : Texts.T("ask for the original, and read all of it before you accept.", "pedir o original e ler o plano inteiro antes de aceitar.")) + (words ? Texts.T(" To change it, write what to change.", " Para mudar, escreva o que mudar.") : ""),
            Texts.T("medium: after the yes it changes files as the plan says.", "médio: depois do sim, ele muda arquivos como o plano diz."));
        if (c.Kind == ChoiceKind.Ask)
        {
            var best = At(o => Recommended().IsMatch(o.Label));
            // The question and the options are words of the agent, which is told to write them for the owner: only the advice is missing.
            return new("", null, best > 0 ? Texts.T($"*{best}*, as the agent says. I do not know the subject.", $"*{best}*, como diz o agente. Não conheço o assunto.") : Texts.T("the agent did not say which is best, and I do not know.", "o agente não disse qual é a melhor, e eu não sei.") + (words ? Texts.T(" You may write a question to it instead.", " Você pode escrever uma pergunta a ele no lugar.") : ""), "", false);
        }
        // What is to be done comes first: around it an agent may have written anything.
        if (c.Kind != ChoiceKind.Keys && CommandIn(text, true) is not null && Act(text, true) is { } run) return Doing(run);
        if (Bypass().IsMatch(start)) return new(Texts.T("to let an agent work without asking you anything.", "deixar um agente trabalhar sem perguntar nada a você."), Options(), Texts.T("no, unless it is a computer only for this.", "não, a menos que seja um computador só para isso."), Texts.T("high: it may do anything that you can, without a question.", "alto: ele pode fazer tudo o que você pode, sem perguntar."));
        if (c.Kind != ChoiceKind.Keys || Held().IsMatch(start))
        {
            if (Held().IsMatch(text) && !Asking().IsMatch(start)) return new(Texts.T("another Claude session of yours, or an agent, sent a message to this one, and Claude Code held it until you say.", "outra sessão do Claude, ou um agente, mandou uma mensagem para esta, e o Claude Code a segurou até você dizer."),
                Options(o => o.Lasts || o.Label.Contains("always", StringComparison.OrdinalIgnoreCase) ? Texts.T("Delivers it, and the next ones without asking", "Entrega, e as próximas sem perguntar") : o.Label.Contains("deliver", StringComparison.OrdinalIgnoreCase) || o.Label.StartsWith("Yes") || o.Label.StartsWith("Allow") || o.Label.StartsWith("Approve") ? Texts.T("Delivers only this one", "Entrega só esta")
                    : Refuses().IsMatch(o.Label) ? Texts.T("Throws it away, and tells who sent it", "Descarta, e avisa quem mandou") : null),
                Texts.T("deliver only this one, if you know who sent it. The message is in the original.", "entregar só esta, se você conhece quem mandou. A mensagem está no original."), Texts.T("medium: this session may act on what the message says. It is not an order of yours.", "médio: esta sessão pode agir pelo que a mensagem diz. Ela não é uma ordem sua."), Held().IsMatch(start));
            if (OtherAccount().IsMatch(top) && At(o => o.Label == "Exit Claude Code") > 0) return new(Texts.T("this conversation began in another account of Claude than the one that is signed in now. It only goes on after you choose.", "esta conversa começou em outra conta do Claude, e não na que está ligada agora. Ela só continua depois que você escolher.") + Way(c),
                Options(o => o.Label.StartsWith("Exit") ? Texts.T("Closes this session", "Fecha esta sessão") : o.Label.StartsWith("Change login") ? Texts.T("Changes the account, and asks for a sign in", "Troca a conta, e pede login")
                    : o.Label.StartsWith("Copy to") ? Texts.T("Goes on in the account of now, and one more question comes to confirm", "Continua na conta de agora, e vem mais uma pergunta para confirmar") : o.Label.Contains("don't ask again") ? Texts.T("Goes on, and never asks this again", "Continua, e nunca mais pergunta isso")
                    : null),
                (At(o => o.Label.StartsWith("Copy to")) is > 0 and var copy ? Texts.T($"*{copy}*, if both accounts are yours.", $"*{copy}*, se as duas contas são suas.") : Texts.T("if in doubt, see it on the computer.", "na dúvida, veja no computador.")),
                Texts.T("low between accounts of yours. In one of other people, they may come to see the conversation.", "baixo entre contas suas. Numa conta de outras pessoas, elas podem passar a ver a conversa."));
            if (CopySession().IsMatch(top) && At(o => o.Label == "Go Back") > 0) return new(Texts.T("the second and last step of going on with this conversation in another account: to confirm the copy.", "o segundo e último passo para continuar esta conversa em outra conta: confirmar a cópia.") + Way(c),
                Options(o => o.Label == "Continue" ? Texts.T("Copies it, and the session goes on", "Copia, e a sessão continua") : o.Label == "Go Back" ? Texts.T("Goes back to the question before this one, which comes again", "Volta para a pergunta anterior, que chega de novo") : null),
                At(o => o.Label == "Continue") is > 0 and var on ? Texts.T($"*{on}*, if the account is yours.", $"*{on}*, se a conta é sua.") : Texts.T("if in doubt, see it on the computer.", "na dúvida, veja no computador."),
                Texts.T("low in an account of yours: the history, and the files that were read in it, go along.", "baixo numa conta sua: o histórico, e os arquivos lidos nele, vão junto."));
            if (Imports().IsMatch(top)) return new(Texts.T("to read instructions that are in files outside the folder of the project.", "ler instruções que estão em arquivos fora da pasta do projeto."), Options(), Texts.T("yes if the files that the original lists are yours; no if the project is of others.", "sim se os arquivos que o original lista são seus; não se o projeto é de terceiros."), Texts.T("medium: the agent follows what those files say.", "médio: o agente segue o que esses arquivos dizem."));
            if (NewServer().IsMatch(top)) return new(Texts.T("the project brings a server of tools (MCP), and the program wants to know if it may turn it on.", "o projeto traz um servidor de ferramentas (MCP), e o programa quer saber se pode ligá-lo."), Options(), Texts.T("use only this one, if you know it; if not, go on without it.", "usar só este, se você o conhece; se não, continuar sem ele."), Texts.T("medium to high: a server of tools runs programs on this computer.", "médio a alto: um servidor de ferramentas roda programas neste computador."));
            if ((Asking().IsMatch(text) || Server().IsMatch(text)) && Act(text, true) is { } what) return Doing(what);
            if (c.Previews) return new(Texts.T("to confirm an \"always\": what is listed above would not be asked again in this project.", "confirmar um \"sempre\": o que está listado acima não seria mais perguntado neste projeto."), Options(), Texts.T("only if the list is short and you see it every day; if not, go back and allow once.", "só se a lista é curta e você vê isso todo dia; se não, volte e permita uma vez."), Texts.T("medium: an * means any ending, also one that you did not see.", "médio: um * quer dizer qualquer final, também um que você não viu."), false);
            if (!answers && SignIn().IsMatch(start)) return new(Texts.T("how this program signs in to its account. It cannot work without that.", "como este programa entra na conta dele. Sem isso ele não trabalha."), Options(),
                At(o => o.Label.Contains("device code", StringComparison.OrdinalIgnoreCase)) is > 0 and var device ? Texts.T($"from the phone, *{device}*: it gives an address and a code. The other ways end in a page of the computer.", $"pelo celular, *{device}*: dá um endereço e um código. Os outros jeitos terminam numa página do computador.") : Texts.T("the account that you already use with this program. An API key is charged apart, by use.", "a conta que você já usa com este programa. Uma chave de API é cobrada à parte, por uso."),
                Texts.T("low, if you were expecting it. Never sign in from an address that you did not ask for.", "baixo, se você esperava por isso. Nunca entre por um endereço que você não pediu."));
            if (!answers && Theme().IsMatch(start)) return new(Texts.T("the colors of the program.", "as cores do programa."), Options(), Texts.T("any one: it changes only how it looks.", "qualquer uma: só muda a aparência."), Texts.T("none.", "nenhum."));
        }
        if (c.Kind == ChoiceKind.Keys)
        {
            var keys = Texts.T("Each number presses a key: the arrows only move, *Enter* confirms what is marked, *Esc* leaves.", "Cada número aperta uma tecla: as setas só andam, *Enter* confirma o que está marcado, *Esc* sai.");
            // What the keys walk on has to be seen.
            return (Server().IsMatch(text) ? Act(text) : null) is { } act ? act with { Options = keys, Known = false }
                : SignIn().IsMatch(start) ? new(Texts.T("it seems to be part of a sign in to an account.", "parece ser parte da entrada numa conta."), keys, Texts.T("go on only if you were expecting it.", "siga só se você esperava por isso."), Texts.T("low, if it was you who began it.", "baixo, se foi você que começou."), false)
                : new(Texts.T("I do not know this screen. It waits for a key.", "não conheço esta tela. Ela espera uma tecla."), keys, Texts.T("if in doubt, Esc, or see it on the computer.", "na dúvida, Esc, ou veja no computador."), Texts.T("I cannot tell.", "não sei dizer."), false);
        }
        return new(Texts.T("I do not know this question. What is known is only what is written above.", "não conheço esta pergunta. O que se sabe é só o que está escrito acima."), null, Texts.T("if in doubt, refuse it or leave it, and see it on the computer.", "na dúvida, recuse ou saia, e veja no computador."), Texts.T("I cannot tell.", "não sei dizer."), false);
    }

    /// <summary>One that cannot be answered from far.</summary>
    internal static string Screen() => new Meaning(Texts.T("I do not know this screen, and could not read it well enough to let you answer from here.", "não conheço esta tela, e não consegui ler bem o bastante para você responder daqui."), null, Texts.T("see it on the computer, or in the web panel.", "ver no computador, ou no painel web."), Texts.T("I cannot tell. Until then, that terminal waits.", "não sei dizer. Até lá, esse terminal fica esperando.")).ToString();

    [GeneratedRegex(@"\[sudo\]|\bsudo\b|\(current\) UNIX", RegexOptions.IgnoreCase)] private static partial Regex Sudo();
    [GeneratedRegex(@"passphrase|frase secreta", RegexOptions.IgnoreCase)] private static partial Regex OfKey();
    [GeneratedRegex(@"^\S+@\S+'s password", RegexOptions.IgnoreCase)] private static partial Regex Remote();
    [GeneratedRegex(@"api[ -]?key|token|chave", RegexOptions.IgnoreCase)] private static partial Regex Key();
    [GeneratedRegex(@"code|c[óo]digo|OTP|2FA|\bPIN\b", RegexOptions.IgnoreCase)] private static partial Regex Code();

    /// <summary>A password, a key or a code.</summary>
    internal static string Secret(string label)
    {
        var (asks, risk) = Sudo().IsMatch(label) ? (Texts.T("the password of this computer, to do something as administrator.", "a senha deste computador, para fazer algo como administrador."), Texts.T("high: with it, the command may change anything in the system.", "alto: com ela, o comando pode mudar qualquer coisa no sistema."))
            : Remote().IsMatch(label) ? (Texts.T("the password of another computer, to connect to it.", "a senha de outro computador, para conectar nele."), Texts.T("medium: who is in that terminal then works there as you.", "médio: quem está nesse terminal passa a trabalhar lá como você."))
            : OfKey().IsMatch(label) ? (Texts.T("the phrase that opens a key of yours, as one of SSH.", "a frase que abre uma chave sua, como uma de SSH."), Texts.T("medium: that terminal can then use the key.", "médio: esse terminal passa a poder usar a chave."))
            : Key().IsMatch(label) ? (Texts.T("a key of access to a service.", "uma chave de acesso a um serviço."), Texts.T("medium: the use is charged to who owns the key, and the program may keep it.", "médio: o uso é cobrado de quem é dono da chave, e o programa pode guardá-la."))
            : Code().IsMatch(label) ? (Texts.T("a code, as the one that a page shows at the end of a sign in.", "um código, como o que uma página mostra no fim de uma entrada."), Texts.T("high if it was not you who began: a code opens an account.", "alto se não foi você que começou: um código abre uma conta."))
            : (Texts.T("a password. I do not know of what.", "uma senha. Não sei de quê."), Texts.T("I cannot tell: any program can write these words on the screen.", "não sei dizer: qualquer programa pode escrever essas palavras na tela."));
        return new Meaning(asks, null, Texts.T("answer only if it was you, or something you asked for, that began it.", "responder só se foi você, ou algo que você pediu, que começou isso."), risk).ToString();
    }
}
