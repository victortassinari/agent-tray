using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentTray.Core;

/// <summary>What is changed in the files of the courier, which reads them again by itself. Only what is here may be changed: never a number, nor who the owner is.</summary>
internal static class CourierFiles
{
    private static readonly string[] Keys = ["minIntervalSeconds", "dailyLimit", "urgentReserve", "quietHours", "repeatMinutes", "expireHours", "maxLength", "keepDays", "react", "filterOwnerSecrets",
        "allowLinks", "backupNotice", "language", "replyWithVoice"];
    private static readonly JsonSerializerOptions Written = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal static string Data => Environment.GetEnvironmentVariable("COURIER_DIR") is { } set && set.Trim() is { Length: > 0 } fixedTo ? fixedTo
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".whatsapp-agent-courier");

    private static JsonObject Read(string file)
    {
        if (!File.Exists(file)) return [];
        try { return JsonNode.Parse(Store.ReadShared(file)) as JsonObject ?? throw new InvalidOperationException($"{file} cannot be read, and was not changed."); }
        catch (JsonException) { throw new InvalidOperationException($"{file} cannot be read, and was not changed."); }
    }

    /// <summary>The file keeps who may read it: one of these has the numbers of people.</summary>
    private static void Write(string file, JsonObject what)
    {
        var mode = OperatingSystem.IsWindows() ? default : File.Exists(file) ? File.GetUnixFileMode(file) : UnixFileMode.UserRead | UnixFileMode.UserWrite;
        Store.WriteText(file, what.ToJsonString(Written) + "\n", mode);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, mode);
    }

    internal static JsonObject Settings(string data)
    {
        var all = Read(Path.Combine(data, "config.json"));
        var r = new JsonObject();
        foreach (var k in Keys) if (all.TryGetPropertyValue(k, out var v)) r[k] = v?.DeepClone();
        return r;
    }

    internal static void Change(string data, string patch)
    {
        var what = JsonNode.Parse(patch) as JsonObject ?? throw new ArgumentException("settings");
        if (what.Select(x => x.Key).Except(Keys).FirstOrDefault() is { } odd) throw new ArgumentException($"This is not changed from here: {odd}");
        var file = Path.Combine(data, "config.json");
        var all = Read(file);
        foreach (var (k, v) in what) all[k] = v?.DeepClone();
        Write(file, all);
    }

    /// <summary>The project of a conversation, its name, or what someone in it may do. The owner stays the owner.</summary>
    internal static void Person(string data, string conversation, string patch)
    {
        var what = JsonNode.Parse(patch) as JsonObject ?? throw new ArgumentException("person");
        string? Get(string n) => what[n]?.GetValue<string>().Trim() is { Length: > 0 } v ? v : null;
        var file = Path.Combine(data, "contacts.json");
        var all = Read(file);
        if (all["conversations"]?[conversation] is not JsonObject its) throw new ArgumentException($"There is no conversation {conversation} in the courier.");
        if (Get("project") is { } project) its["project"] = project.Any(c => char.IsControl(c)) || project.Length > 80 ? throw new ArgumentException("This is not the name of a project.") : project;
        if (Get("permission") is { } p)
        {
            if (p is not ("read" or "execute")) throw new ArgumentException("The permission is read or execute.");
            var who = Get("person") is { } alias && its["participants"] is JsonArray people ? people.OfType<JsonObject>().FirstOrDefault(x => (string?)x["alias"] == alias) ?? throw new ArgumentException($"There is nobody called {alias} there.")
                : (string?)its["type"] == "person" ? its : throw new ArgumentException("Whose permission?");
            if ((string?)who["role"] == "owner") throw new ArgumentException("The owner may do everything, always.");
            who["permission"] = p;
        }
        Write(file, all);
    }
}

public sealed partial class Hub
{
    private const string CourierSource = "https://github.com/victortassinari/whatsapp-agent-courier.git";
    private static string UsualCourier => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "whatsapp-agent-courier");

    private async Task<Response> CourierControl(Request r)
    {
        var courier = new Courier(_settings.CourierFolder, _store);
        if (r.Command != "courier" && !courier.Installed && !(r is { Command: "courier-terminal", Text: "install" })) throw new InvalidOperationException("The courier folder is not set. See the settings.");
        switch (r.Command)
        {
            case "courier": return new() { Data = JsonSerializer.SerializeToElement(await CourierNow(courier), WireJson.Default.JsonObject) };
            case "courier-run": return new() { Text = await CourierDoes(courier, r.Text ?? "", r.Id) };
            case "courier-send":
                if (string.IsNullOrWhiteSpace(r.Text)) throw new ArgumentException("The message is empty.");
                return new() { Text = await courier.Hand("Agent Tray", r.Id, null, r.Text, now: true) switch
                {
                    Handover.Sent => Texts.T("Sent.", "Enviada."), Handover.Later => Texts.T("In the queue of the courier.", "Na fila do courier."), _ => throw new InvalidOperationException(Texts.T("The courier refused this text.", "O courier recusou este texto.")),
                } };
            case "courier-settings": CourierFiles.Change(CourierFiles.Data, r.Text ?? ""); return new();
            case "courier-person": CourierFiles.Person(CourierFiles.Data, r.Id ?? "", r.Text ?? ""); return new();
            case "courier-terminal": return await CourierShell(courier, r.Text ?? "");
            default: throw new ArgumentException($"Unknown command: {r.Command}");
        }
    }

    private async Task<JsonObject> CourierNow(Courier courier)
    {
        var all = new JsonObject { ["installed"] = courier.Installed, ["folder"] = courier.Folder, ["canInstall"] = Desktop.Current.OpensHidden, ["found"] = courier.Installed || !File.Exists(Path.Combine(UsualCourier, "client", "courier.py")) ? null : UsualCourier };
        if (!courier.Installed) return all;
        var asked = new[] { "status", "conversations", "dropped" }.Select(what => (What: what, Answer: courier.Json(what == "status" ? [what] : [what, "--json"]))).ToList();
        foreach (var (what, answer) in asked)
            try { var j = await answer; all[what] = what == "status" ? j : j?[what]?.DeepClone(); }
            catch (InvalidOperationException e) { all["problem"] = e.Message; }
        try { all["settings"] = CourierFiles.Settings(CourierFiles.Data); } catch (InvalidOperationException e) { all["problem"] = e.Message; }
        return all;
    }

    private async Task<string> CourierDoes(Courier courier, string what, string? about)
    {
        switch (what)
        {
            case "start": await courier.Turn(true); return Texts.T("The courier is starting.", "O courier está ligando.");
            case "stop": return await courier.Node(["--stop"], TimeSpan.FromMinutes(2));
            case "doctor": return await courier.Node(["--doctor"], TimeSpan.FromMinutes(2));
            case "use": return await courier.Node(["--use", Plain(about)], TimeSpan.FromMinutes(1));
            case "add-members": return await courier.Node(["--add-members", Plain(about)], TimeSpan.FromMinutes(2));
            default: throw new ArgumentException($"Unknown command: {what}");
        }
        static string Plain(string? alias) => alias is { Length: > 0 and < 60 } && alias.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') && alias[0] != '-' ? alias : throw new ArgumentException("This is not an alias.");
    }

    /// <summary>What asks for a number, a code or a token is between the person and the courier: it runs in a terminal, and nothing of it passes through here.</summary>
    private async Task<Response> CourierShell(Courier courier, string what)
    {
        if (!Desktop.Current.OpensHidden) throw new InvalidOperationException(Texts.T($"Here this is done in a terminal of yours, in {courier.Folder}: npm run {(what == "install" ? "setup" : what)}", $"Aqui isto se faz num terminal seu, em {courier.Folder}: npm run {(what == "install" ? "setup" : what)}"));
        var (folder, run, name) = what switch
        {
            "setup" or "telegram" or "pair" or "groups" => (courier.Folder, $"npm run {what}", $"Courier: {what}"),
            "update" => (courier.Folder, "git pull --ff-only && npm ci && node src/start.mjs courier --stop; rm -f \"${COURIER_DIR:-$HOME/.whatsapp-agent-courier}/stopped-by-owner\"", "Courier: update"),
            "install" => (Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), $"[ -d {Remote.Quote(UsualCourier)} ] || git clone {CourierSource} {Remote.Quote(UsualCourier)}; cd {Remote.Quote(UsualCourier)} && npm ci && npm run setup", "Courier: setup"),
            _ => throw new ArgumentException($"Unknown command: {what}"),
        };
        if (what == "install" && !courier.Installed)
        {
            foreach (var needed in new[] { "git", "npm", "python3" }) if (Programs.Find(needed) is null) throw new InvalidOperationException(Texts.T($"{needed} is needed first, and was not found in PATH.", $"Antes é preciso instalar {needed}, que não está no PATH."));
            lock (_lock) { _settings.CourierFolder = UsualCourier; Store.Write(SettingsFile, _settings, FileJson.Default.Settings); }
        }
        var s = new SavedSession { Id = Store.NewId(), Name = name, Cli = Cli.Shell, Folder = folder, Permission = Permissions.Full, Run = run };
        lock (_lock) { _saved.Add(s); _launched[s.Id] = DateTime.UtcNow; SaveSaved(); }
        await OpenTerminal(s, true);
        return new() { Id = s.Id };
    }
}

public sealed partial class Courier
{
    internal async Task<JsonNode?> Json(params string[] args)
    {
        var r = await Run(Client(args), TimeSpan.FromSeconds(25));
        if (r.Code != 0) throw new InvalidOperationException(Agent.Short(r.Error + r.Output, 300));
        try { return JsonNode.Parse(r.Output); } catch (JsonException) { throw new InvalidOperationException("The courier answered something that is not understood. Update it: npm run update"); }
    }

    private ProcessStartInfo NodeStart(string[] args)
    {
        var s = Agent.StartInfo(new(Programs.Find("node") ?? throw new InvalidOperationException("Node was not found in PATH."), [Path.Combine(folder, "src", "start.mjs"), "courier", .. args], null), folder);
        return s;
    }

    /// <summary>A command of the courier itself. What it says is the answer, also when it says that something is missing.</summary>
    internal async Task<string> Node(string[] args, TimeSpan time)
    {
        var r = await Run(NodeStart(args), time);
        return (r.Output + "\n" + r.Error).Trim() is { Length: > 0 } said ? said : "ok";
    }

    /// <summary>Starts it on its own, so that it stays when Agent Tray ends.</summary>
    internal async Task Turn(bool on)
    {
        if (!on) return;
        if (Directory.Exists(CourierFiles.Data)) File.Delete(Path.Combine(CourierFiles.Data, "stopped-by-owner"));
        // Any question to it makes its client start it, in the way that is right for each system.
        var r = await Run(Client("--agent", "Agent Tray", "--project", "start", "listen", "--once", "--timeout", "1"), TimeSpan.FromMinutes(1));
        if (r.Code is not (0 or 1)) throw new InvalidOperationException(Agent.Short(r.Error + r.Output, 300));
    }
}
