using System.Text.RegularExpressions;

namespace AgentTray.Core;

/// <summary>What the program wrote in a question, for when the owner asks for it: the message has only what it means. In memory, and already without what looks like a password.</summary>
internal sealed partial class Approvals
{
    private const int Originals = 50;
    private readonly List<(string Id, string Text)> _originals = [];
    /// <summary>The language that the owner speaks in the conversation where they approve: true for Portuguese. Null when it is not known.</summary>
    internal Func<bool?> Speaks { get; init; } = () => null;

    [GeneratedRegex(@"^(?:(?<id>[bcdfghjkmnpqrstvwxz]{3}[2-9])\W+)?(?:(?:ver|veja|mostra|mostrar|mostre|manda|mande|quero(?: ver)?|show|see|send)\s+)?(?:(?:me|o|the)\s+)*(?:texto\s+)?original(?:\s+text)?(?:\s+(?:(?:do|of)\s+)?(?:(?:pedido|request)\s+)?(?<id>[bcdfghjkmnpqrstvwxz]{3}[2-9]))?$")] private static partial Regex Wants();

    private static string Original(string id) => Texts.T($"\nThe text of the program: *original {id}*.", $"\nO texto do programa: *original {id}*.");
    private static (string, string) Ask(string id) => (Texts.T("📄 Original text", "📄 Texto original"), $"original {id}");

    private void Keep(Approval a, string text)
    {
        lock (_lock)
        {
            _originals.RemoveAll(o => o.Id == a.Id);
            _originals.Add((a.Id, text));
            if (_originals.Count > Originals) _originals.RemoveAt(0);
        }
    }

    /// <summary>A question with its list, as the program wrote it.</summary>
    private static string Whole(ScreenChoice c) => Apart(Secrets.Hide(Clean($"{c.Text}\n\n{string.Join('\n', c.Options.Select((o, i) => $"{i + 1}. {o.Label}{(o.About.Length > 0 ? ": " + o.About : "")}"))}"))).Trim();

    /// <summary>The owner asked for the words of the program. Seeing them decides nothing: the question goes on waiting.</summary>
    private bool Shows(Incoming m, string plain, string? quoted, bool here)
    {
        if (Wants().Match(plain) is not { Success: true } said || (said.Groups["id"].Success ? said.Groups["id"].Value : quoted) is not { } id) return false;
        string? text;
        lock (_lock)
        {
            text = _originals.Find(o => o.Id == id).Text;
            // Of one that had it all from the beginning, the word may be an answer.
            if (text is null && (_open.ContainsKey(id) || !_used.Contains(id))) return false;
            if (_seen.Contains(m.Message.Id)) return true;
            _seen.Enqueue(m.Message.Id);
            if (_seen.Count > 200) _seen.Dequeue();
        }
        if (m.Authority is null) return true;
        _ = Task.Run(async () =>
        {
            try
            {
                if (m.Authority != "owner") await Back(m, here, Texts.T("Only the owner sees this.", "Só o dono vê isso."));
                else if (!here) await Back(m, here, Texts.T("There may be other people here. Ask for it in the conversation where you approve.", "Aqui pode haver outras pessoas. Peça na conversa em que você aprova."));
                else if (text is null) await Back(m, here, Texts.T("I do not have that text anymore. See it on the computer.", "Não tenho mais esse texto. Veja no computador."));
                else await Show(id, text);
            }
            catch (Exception e) { store.Log($"approval {id}: the original did not go out: {e.Message}"); }
        });
        return true;
    }

    private async Task Show(string id, string text)
    {
        var project = $"{Texts.T("request", "pedido")} {id}";
        if (text.Length > Longest)
        {
            if (await InFile(id, text, true) is { } begins) text = begins;
            else { await Hides(id, project); return; }
        }
        var parts = Courier.Split(text.Length > 0 ? text : "…", Part);
        for (var i = 0; i < parts.Count; i++)
        {
            var head = Texts.T($"📄 What the program wrote ({id})", $"📄 O que o programa escreveu ({id})") + (parts.Count > 1 ? $" {i + 1}/{parts.Count}" : "") + ":\n";
            bool open;
            lock (_lock) open = _open.ContainsKey(id);
            var foot = i < parts.Count - 1 ? "" : open ? Texts.T("\nThe question still waits, with the same answers as before.", "\nA pergunta continua esperando, com as mesmas respostas de antes.") : Texts.T("\nThis question is no longer open.", "\nEssa pergunta não está mais aberta.");
            if (await Send(project, null, head + Block(parts[i]) + foot, true) != Handover.Refused) continue;
            await Hides(id, project);
            return;
        }
    }

    /// <summary>It cannot be shown there, so from there nobody says yes to it anymore.</summary>
    private async Task Hides(string id, string project)
    {
        lock (_lock)
            if (_open.GetValueOrDefault(id) is { } a)
            {
                (a.CanAllow, a.Words) = (false, null);
                foreach (var k in a.Options.Keys.Where(k => k > 0).ToList()) a.Options.Remove(k);
            }
        await Send(project, null, Texts.T($"The text cannot be shown here: it seems to have a password or personal data, or is too long. To say yes, see it on the computer. To say no: *deny {id}*, or *{id} 0* for a question with a list.",
            $"O texto não pode aparecer aqui: parece ter senha ou dado pessoal, ou é longo demais. Para dizer sim, veja no computador. Para dizer não: *negar {id}*, ou *{id} 0* numa pergunta com lista."), true);
    }
}
