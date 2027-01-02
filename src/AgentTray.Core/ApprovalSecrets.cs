using System.Security.Cryptography;

namespace AgentTray.Core;

/// <summary>
/// A password, a key or a code that a program asks for, answered from the phone. The question takes a key that is good for it alone; the courier closes the answer with it before
/// writing anything, and it is opened only here, typed in that field and forgotten. No agent gets it, and nothing of it is written down or said back.
/// </summary>
internal sealed partial class Approvals
{
    /// <summary>Project that signs it, text, and the key that closes the answer. It throws when it did not go out.</summary>
    internal Func<string, string, string, Task<Handover>>? SendSealed { get; init; }
    internal Func<LiveSession, (int Column, string Above, string Line)?> Caret { get; init; } = _ => null;
    /// <summary>Terminal, the field it has to be, and what to type.</summary>
    internal Func<LiveSession, string, string, Filled> Fill { get; init; } = (_, _, _) => Filled.No;

    private sealed class Field
    {
        public required LiveSession Session { get; init; }
        public required string Print { get; init; }
        public DateTime Next { get; set; }
        public string? Id { get; set; }
        public Seal? Seal { get; set; }
        public int Times { get; set; }
    }

    private readonly Dictionary<int, Field> _fields = [];
    private const int LongestSecret = 4000;

    /// <summary>Called at each round with the terminals that may show one, and what is on them. Never together with <see cref="Watch"/>, which leaves these alone.</summary>
    internal async Task Fields(IReadOnlyList<(LiveSession Session, string Screen)> seen)
    {
        if (Where() is null || SendSealed is null) { lock (_lock) foreach (var pid in _fields.Keys.ToList()) Forget(pid); return; }
        lock (_lock) foreach (var pid in _fields.Keys.Where(p => !seen.Any(x => x.Session.Pid == p)).ToList()) Forget(pid);
        using var spoken = Texts.Spoken(Speaks());
        foreach (var (l, screen) in seen)
        {
            if (screen.Length == 0) continue; // it could not be read now
            var found = SecretField.May(l.Cli, screen) ? SecretField.Read(l.Cli, screen, Caret(l)) : null;
            Field? f;
            lock (_lock)
            {
                f = _fields.GetValueOrDefault(l.Pid);
                if (found is null || f is not null && (f.Print != found.Print || f.Session.Started != l.Started)) { Forget(l.Pid); f = null; }
                if (found is null) continue;
                if (f is null) _fields[l.Pid] = f = new() { Session = l, Print = found.Print, Next = DateTime.UtcNow + Grace };
                if (f.Id is not null || DateTime.UtcNow < f.Next || f.Times >= 5) continue;
                (f.Id, f.Seal) = (NewName(), new());
                f.Times++;
            }
            var who = Agent.Short(Apart(Secrets.Hide(Clean(NameOf(l)))).ReplaceLineEndings(" "), 80);
            var what = Block(Agent.Short(Apart(Secrets.Hide(Clean(found.Label))), 200));
            var head = Texts.T($"🔑 *{who}* waits for a password, a key or a code:", $"🔑 *{who}* espera uma senha, uma chave ou um código:") + "\n" + what;
            var project = $"{Texts.T("request", "pedido")} {f.Id}";
            try
            {
                var how = await SendSealed(project, head + "\n" + Explain.Secret(found.Label) + "\n\n" + Texts.T(
                    $"*Quote this message* with only the value, or answer *{f.Id} value*: without one of these it may reach an agent. It is typed in that program and kept nowhere: not in a record, and no agent reads it. Mind the capital letter that the phone puts by itself. Answer only if you expected this. To leave it, quote it with *no*.",
                    $"*Cite esta mensagem* só com o valor, ou responda *{f.Id} valor*: sem isso, ele pode parar num agente. Ele é digitado nesse programa e não fica guardado: nem em registro, nem na conversa de um agente. Cuidado com a maiúscula que o celular põe sozinho. Responda só se você esperava este pedido. Para deixar, cite com *não*."), f.Seal.Public);
                if (how == Handover.Refused) await OnlyHere(f, project, head + "\n" + Explain.Secret(found.Label) + "\n");
            }
            catch (CourierUnsealed) { await OnlyHere(f, project, head + "\n" + Explain.Secret(found.Label) + "\n", Texts.T("The courier has to be updated for you to answer from here.", "Para responder daqui, o courier precisa ser atualizado.")); }
            catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
            {
                store.Log($"a field of a terminal: {e.Message}");
                lock (_lock) { f.Seal?.Dispose(); (f.Id, f.Seal, f.Next) = (null, null, DateTime.UtcNow.AddMinutes(1)); }
            }
        }
    }

    /// <summary>It cannot be answered in that conversation: at least it is said, once.</summary>
    private async Task OnlyHere(Field f, string project, string head, string? why = null)
    {
        lock (_lock) { f.Seal?.Dispose(); f.Seal = null; }
        try { await Send(project, null, $"{head}\n{why ?? Texts.T("This conversation has other people, or it cannot be known that it has not, so it is not asked for here. Choose one where only you are, or type it on the computer.", "Esta conversa tem outras pessoas, ou não dá para saber que não tem, então não peço aqui. Escolha uma em que só você esteja, ou digite no computador.")}", false); }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { store.Log($"a field of a terminal: {e.Message}"); }
    }

    /// <summary>Under the lock.</summary>
    private void Forget(int pid) { if (_fields.Remove(pid, out var f)) f.Seal?.Dispose(); }

    /// <summary>By terminal, the last value typed in it: only its length and a print that says nothing without a key that is only in memory.</summary>
    private readonly Dictionary<int, (DateTime At, int Length, byte[] Print)> _typed = [];
    private readonly byte[] _printKey = RandomNumberGenerator.GetBytes(32);
    private byte[] PrintOf(ReadOnlySpan<char> text) => HMACSHA256.HashData(_printKey, System.Runtime.InteropServices.MemoryMarshal.AsBytes(text));
    private static string Joined(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c) && c is not ('│' or '┃' or '|')));

    /// <summary>Some programs show what was written in them: nothing of a screen that is not known goes out for a while, nor later if the value is there.</summary>
    private bool JustTyped(LiveSession l, string screen)
    {
        (DateTime At, int Length, byte[] Print) last;
        lock (_lock) if (!_typed.TryGetValue(l.Pid, out last)) return false;
        if (DateTime.UtcNow - last.At < TimeSpan.FromMinutes(10)) return true;
        var all = Joined(screen);
        for (var i = 0; i + last.Length <= all.Length; i++) if (PrintOf(all.AsSpan(i, last.Length)).AsSpan().SequenceEqual(last.Print)) return true;
        return false;
    }

    private bool AsksSecret(LiveSession l) { lock (_lock) return _fields.ContainsKey(l.Pid); }

    private static readonly string[] Leaves = ["cancelar", "cancela", "cancel", "deixa", "deixar", "sair"];

    /// <summary>The answer to one of these. It is never for an agent, whoever wrote it and whatever became of the question.</summary>
    internal void Sealed(Incoming m)
    {
        if (m.Sealed is null || Where() is not { } w || m.Conversation != w.Conversation || m.Account != w.Account || m.Authority is null || m.Forwarded) return;
        using var spoken = Texts.Spoken(Speaks());
        lock (_lock)
        {
            if (_seen.Contains(m.Message.Id)) return;
            _seen.Enqueue(m.Message.Id);
            if (_seen.Count > 200) _seen.Dequeue();
        }
        _ = Task.Run(async () =>
        {
            try
            {
                var said = Typed(m);
                // It does not quote the message, that should go away. It has the name of the request, so that what quotes it is closed too.
                await Send(Asked(m) is { } id ? $"{Texts.T("request", "pedido")} {id}" : Texts.T("approvals", "aprovacoes"), null, said + "\n" + (m.Erased ? Texts.T("I already deleted your message from the conversation.", "Já apaguei a sua mensagem da conversa.")
                    : Texts.T("🗑️ If it had the value, delete your message now: hold it, *Delete*, *Delete for everyone*.", "🗑️ Se ela tinha o valor, apague agora a sua mensagem: segure nela, *Apagar*, *Apagar para todos*.")), true);
            }
            catch (Exception e) { store.Log($"an answer to a field: {e.GetType().Name}"); } // not its words
        });
    }

    private static string? Asked(Incoming m) => m.For == Signature && Quoted().Match(m.Project ?? "") is { Success: true } p ? p.Groups["id"].Value : null;

    /// <summary>What to say about it, without any of it.</summary>
    private string Typed(Incoming m)
    {
        if (m.Authority != "owner") return Texts.T("Only the owner answers this. Nothing was typed.", "Só o dono responde isso. Nada foi digitado.");
        var id = Asked(m);
        Field? f;
        lock (_lock) f = id is null ? null : _fields.Values.FirstOrDefault(x => x.Id == id);
        string Closed() => Texts.T("The program does not wait for this anymore. Nothing was typed.", "O programa não espera mais por isso. Nada foi digitado.");
        if (f?.Seal?.Open(m.Sealed!) is not var (text, alone)) return Closed();
        var value = Called().Match(text) is { Success: true } c && c.Value.Contains(id!, StringComparison.OrdinalIgnoreCase) ? text[c.Length..] : text;
        value = value.Trim();
        var who = Agent.Short(Apart(Secrets.Hide(Clean(NameOf(f.Session)))).ReplaceLineEndings(" "), 80);
        if (value.Length == 0) return Texts.T("There was no text in it. Nothing was typed: write the value.", "Não havia texto nela. Nada foi digitado: escreva o valor.");
        if (value.Length > LongestSecret || value.Any(char.IsControl)) return Texts.T("It is too long or has more than one line. Nothing was typed.", "É longo demais ou tem mais de uma linha. Nada foi digitado.");
        var word = Plain(value);
        if (No.Contains(word) || Leaves.Contains(word)) return Texts.T("Left as it is: nothing was typed, and the program still waits.", "Deixei como está: nada foi digitado, e o programa continua esperando.");
        // It may be for something else that waits, and no agent gets it either.
        if (Yes.Contains(word) || alone) return Texts.T($"I did not use it, nor gave it to an agent: it does not say what it is for. If it is the value, quote the request, or begin with *{id}*. If not, send it again quoting what it answers.", $"Não usei, nem passei a um agente: ela não diz para que é. Se é o valor, cite o pedido, ou comece com *{id}*. Se não é, mande de novo citando o que ela responde.");
        lock (_lock)
        {
            if (!_fields.TryGetValue(f.Session.Pid, out var now) || now != f || f.Seal is null) return Closed(); // one answer, even if two arrive together
            f.Seal.Dispose();
            (f.Seal, f.Id, f.Next) = (null, null, DateTime.UtcNow.AddSeconds(8)); // the same field again is a wrong one: it asks again, with another key
        }
        lock (_lock) _typed[f.Session.Pid] = (DateTime.UtcNow, Joined(value).Length, PrintOf(Joined(value)));
        switch (Fill(f.Session, f.Print, value))
        {
            case Filled.No: return Closed();
            case Filled.Left: return Texts.T($"⚠️ {who}: I typed it, but not the Enter, or it could not be confirmed: the program may have given up. Look at that terminal, and erase the value if it shows.", $"⚠️ {who}: digitei, mas sem o Enter, ou não deu para confirmar: o programa pode ter desistido. Olhe esse terminal, e apague o valor se ele aparecer.");
        }
        store.Log($"a field of a terminal: typed, {id}");
        return Texts.T($"✅ {who}: typed in the program.", $"✅ {who}: digitei no programa.");
    }
}
