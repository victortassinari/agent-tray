using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>
/// What the owner asks of Agent Tray itself from the phone, without a model: /panel, /screen and /stop. What shows the computer is only for the owner, and only
/// in the conversation of the approvals, that they chose because nobody else reads it.
/// </summary>
internal sealed partial class Orders(Store store)
{
    internal required Func<ApprovalConfig?> Where { get; init; }
    internal required Func<List<ItemView>> Items { get; init; }
    /// <summary>The requests that wait for the owner: the name of each one and who asks.</summary>
    internal Func<List<(string Id, string Who)>> Requests { get; init; } = () => [];
    /// <summary>What the screen of a terminal shows now. Empty when it cannot be read.</summary>
    internal Func<string, string> Screen { get; init; } = _ => "";
    /// <summary>Stops an agent, or the turn of a terminal, and says what came of it.</summary>
    internal required Func<ItemView, string, Task<string>> Stop { get; init; }
    /// <summary>The terminal that answers a conversation, given as account and alias.</summary>
    internal Func<string, string, string?> TerminalAt { get; init; } = (_, _) => null;
    /// <summary>Answers a message, in the conversation it came from.</summary>
    internal required Func<Incoming, string, Task> Reply { get; init; }

    private const int Lines = 30, MostLines = 80, Part = 1100;
    private readonly Lock _lock = new();
    private readonly Queue<string> _seen = new();

    [GeneratedRegex(@"^/(?<name>[a-z]+)(?:\s+(?<rest>.*))?$", RegexOptions.IgnoreCase | RegexOptions.Singleline)] private static partial Regex Command();
    [GeneratedRegex(@"^(?<name>.+?)\s+(?<lines>\d{1,3})$")] private static partial Regex WithLines();

    private static string? Known(string name) => name.ToLowerInvariant() switch { "painel" or "panel" => "panel", "tela" or "screen" => "screen", "parar" or "stop" => "stop", "status" => "status", _ => null };

    /// <summary>True when it was an order for Agent Tray, and no agent gets it. One it does not know goes on as any message.</summary>
    internal bool Take(Incoming m)
    {
        if (m.Authority is not ("owner" or "execute") || Command().Match(m.Words.Trim()) is not { Success: true } said || Known(said.Groups["name"].Value) is not { } order) return false;
        var rest = said.Groups["rest"].Value.Trim();
        var terminal = rest.Length == 0 ? TerminalAt(m.Account, m.Conversation) : null;
        // Without a name, these are of the agent of the conversation, which takes them by itself.
        if (order is "stop" or "status" && rest.Length == 0 && terminal is null) return false;
        if (order == "status" && rest.Length > 0) return false;
        // An order to an agent of someone who is not the owner is only a message.
        if (order is "panel" or "screen" or "stop" && terminal is null && m.Authority != "owner") return false;
        lock (_lock)
        {
            // The listener of the account and the one of an agent may both hear it.
            if (_seen.Contains(m.Message.Id)) return true;
            _seen.Enqueue(m.Message.Id);
            if (_seen.Count > 200) _seen.Dequeue();
        }
        _ = Task.Run(async () =>
        {
            try { foreach (var part in await Do(m, order, rest, terminal)) await Reply(m, part); }
            catch (Exception e) { store.Log($"order /{order}: {e.Message}"); }
        });
        return true;
    }

    private async Task<List<string>> Do(Incoming m, string order, string rest, string? terminal)
    {
        if (terminal is not null)
        {
            if (Items().FirstOrDefault(i => i.Kind == "terminal" && i.Id == terminal) is not { } its) return [Closed];
            if (order == "status") return [$"{Sign(its)} {Say(its)}"];
            if (m.Authority != "owner") return [Texts.T("Only the owner stops this terminal.", "Só o dono para este terminal.")];
            return [await Stop(its, $"{m.Account}/{m.Conversation}")];
        }
        if (Where() is not { Conversation.Length: > 0 } where) return [Texts.T("First choose the conversation of the approvals, in Settings: this is only for there, because it shows what is on the computer.",
            "Antes escolha a conversa das aprovações, em Configurações: isto só vale lá, porque mostra o que está no computador.")];
        if (m.Account != where.Account || m.Conversation != where.Conversation) return [Texts.T("This works only in the conversation of the approvals, because it shows what is on the computer.",
            "Isto só vale na conversa das aprovações, porque mostra o que está no computador.")];
        var items = Items();
        if (order == "panel") return Courier.Split(Panel(items, Requests(), DateTimeOffset.Now), Part);
        var lines = Lines;
        if (order == "screen" && Find(items, rest).Count != 1 && WithLines().Match(rest) is { Success: true } n) (rest, lines) = (n.Groups["name"].Value, Math.Clamp(int.Parse(n.Groups["lines"].Value), 1, MostLines));
        var found = Find(order == "screen" ? [.. items.Where(i => i.Kind == "terminal")] : items, rest);
        if (found.Count == 0) return [Texts.T($"I found nobody with that name. See the names with /panel.", $"Não achei ninguém com esse nome. Veja os nomes com /painel.")];
        if (found.Count > 1) return [Clean(Texts.T("More than one has that name. Write the id: ", "Mais de um tem esse nome. Escreva o id: ") + string.Join(", ", found.Take(10).Select(i => $"{i.Name} ({i.Id})")))];
        return order == "stop" ? [await Stop(found[0], $"{m.Account}/{m.Conversation}")] : Shown(found[0], lines);
    }

    private static string Closed => Texts.T("💤 That terminal is closed.", "💤 Esse terminal está fechado.");
    private static string Clean(string text) => Approvals.Apart(Secrets.Hide(Approvals.Clean(text)));

    /// <summary>By the id, the whole name, or a part of it when it is of only one.</summary>
    internal static List<ItemView> Find(List<ItemView> items, string name)
    {
        if (name.Length == 0) return [];
        var key = Store.Slug(name);
        foreach (var way in new Func<ItemView, bool>[] { i => i.Id == name, i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase), i => Store.Slug(i.Name) == key, i => Store.Slug(i.Name).Contains(key) })
            if (items.Where(way).ToList() is { Count: > 0 } found)
                // Among several with the same name, the one that is open.
                return found.Count > 1 && found.Where(i => i.Status is not ("closed" or "off")).ToList() is [var open] ? [open] : found;
        return [];
    }

    private static string Sign(ItemView i) => i.Status switch { "working" => "⚙️", "waiting" => "✋", "error" => "⚠️", "asleep" => "🌙", "closed" or "off" => "💤", _ => "🟢" };

    private static string Say(ItemView i) => i.Status switch
    {
        "working" => Texts.T("working", "trabalhando") + For(i.Since),
        "waiting" => Texts.T("stopped at a question", "parado numa pergunta") + For(i.Since),
        "error" => Texts.T("has a problem: see it on the computer", "com problema: veja no computador"),
        "asleep" => Texts.T("hibernating, opens by itself", "hibernando, abre sozinho"),
        "closed" => Texts.T("closed", "fechado"),
        "off" => Texts.T("turned off", "desligado"),
        _ => Texts.T("free", "livre"),
    };

    private static string For(DateTimeOffset? since)
    {
        if (since is not { } t || DateTimeOffset.Now - t is not { TotalMinutes: >= 1 } been) return "";
        var time = been.TotalHours < 1 ? $"{(int)been.TotalMinutes} min" : been.TotalDays < 1 ? $"{(int)been.TotalHours} h {been.Minutes:00}" : Texts.T($"{(int)been.TotalDays} d", $"{(int)been.TotalDays} d");
        return Texts.T($" for {time}", $" há {time}");
    }

    /// <summary>Who needs the owner comes first, then who works. What is closed is only counted.</summary>
    internal static string Panel(List<ItemView> items, List<(string Id, string Who)> requests, DateTimeOffset now)
    {
        var text = new List<string> { $"📋 *{Texts.T("Panel", "Painel")}* {now:HH:mm}" };
        if (requests.Count > 0)
        {
            text.Add(Texts.T("\n*Waiting for you*", "\n*Esperando você*"));
            text.AddRange(requests.Select(r => $"✋ {Agent.Short(r.Who, 60)}: *{r.Id}*"));
        }
        static int Order(ItemView i) => i.Status switch { "error" => 0, "waiting" => 1, "working" => 2, "idle" => 3, _ => 4 };
        foreach (var (kind, title) in new[] { ("terminal", Texts.T("Terminals", "Terminais")), ("agent", Texts.T("Agents", "Agentes")) })
        {
            var all = items.Where(i => i.Kind == kind).ToList();
            var shown = all.Where(i => i.Status is not ("closed" or "off")).OrderBy(Order).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
            if (all.Count == 0) continue;
            text.Add($"\n*{title}*");
            text.AddRange(shown.Select(i => $"{Sign(i)} {Agent.Short(i.Name, 60)}: {Say(i)}{(i.Queued > 0 && i.Status != "idle" ? Texts.T($", {i.Queued} in line", $", {i.Queued} na fila") : "")}"));
            if (all.Count - shown.Count is > 0 and var rest) text.Add(Texts.T($"💤 and {rest} closed or turned off", $"💤 e mais {rest} fechados ou desligados"));
        }
        if (text.Count == 1) text.Add(Texts.T("Nothing is open.", "Nada está aberto."));
        return Clean(string.Join('\n', text));
    }

    private List<string> Shown(ItemView i, int lines)
    {
        if (i.Status is "closed" or "asleep") return [$"{Sign(i)} {Clean(i.Name)}: {Say(i)}"];
        if (Screen(i.Id) is not { Length: > 0 } screen) return [Texts.T("Its screen cannot be read here.", "A tela dele não pode ser lida aqui.")];
        var text = Clean(Joined(screen, lines)).Trim('\n');
        if (text.Trim().Length == 0) return [Texts.T("Its screen is empty.", "A tela dele está vazia.")];
        var parts = Courier.Split(text, Part);
        return [.. parts.Select((p, n) => (n == 0 ? $"🖥️ *{Clean(i.Name)}*: {Say(i)}\n" : "") + Approvals.Block(p))];
    }

    /// <summary>The end of the screen. A line that goes to the edge goes on in the next one: a password cut in two would not be seen as one.</summary>
    internal static string Joined(string screen, int lines)
    {
        var all = screen.ReplaceLineEndings("\n").Split('\n').Select(l => Secrets.Unmarked(l.TrimEnd())).ToList();
        var width = all.Max(l => l.Length);
        // Hidden before the cut, since the first line shown may be the end of a password.
        var text = Secrets.Hide(string.Concat(all.Select(l => l + (l.Length >= width - 2 && l.Length > 20 ? Secrets.Broken : '\n'))));
        return string.Join('\n', text.Split('\n').Where(l => l.Trim().Length > 0 && !l.Trim().All(c => c is '─' or '━' or '╌' or '▔')).TakeLast(lines));
    }
}
