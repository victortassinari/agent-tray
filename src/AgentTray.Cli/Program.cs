using System.Text;
using AgentTray.Core;

const string help = """
    atray: talks to the running Agent Tray.

      atray list                                   agents and terminals, with their status
      atray open <folder> [--cli claude] [--name "My project"] [--group Work] [--model opus]
                 [--permission safe|auto|full] [--resume <session id>] [--hidden] [--startup]
                 [--account <claude-swap account>] [--host <SSH name; the folder is there>]
      atray show|hide|close <id>                   a terminal, by the id in `list`
      atray ask <agent> <text>                     queues a request (the text may come from standard input, with -)
      atray stop|new <agent>                       stops what it is doing; starts another conversation
      atray activity <agent>                       what it did lately
      atray quit                                   ends Agent Tray; hidden terminals are shown again
      atray browser <agent or group:Name> [--hide] opens the agent's own browser
    """;

Console.OutputEncoding = Encoding.UTF8;
if (args.Length == 0 || args[0] is "-h" or "--help" or "help") { Console.WriteLine(help); return 0; }

string? Option(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
string Needs(int i) => args.Length > i ? args[i] : throw new ArgumentException("Something is missing. See: atray help");

try
{
    var request = args[0] switch
    {
        "list" => new Request { Command = "state" },
        "open" => new Request
        {
            Command = "open", Flag = args.Contains("--hidden"),
            Session = new()
            {
                Folder = Option("--host") is null ? Path.GetFullPath(Needs(1)) : Needs(1), Host = Option("--host"), Account = Option("--account"), Cli = Option("--cli") ?? "claude", Name = Option("--name") ?? "", Group = Option("--group") ?? "", Model = Option("--model"),
                Permission = Option("--permission") ?? Permissions.Safe, SessionId = Option("--resume"), OpenAtStartup = args.Contains("--startup"),
            },
        },
        "show" or "hide" or "close" => new Request { Command = args[0], Id = Needs(1) },
        "ask" => new Request { Command = "ask", Id = Needs(1), Text = Needs(2) == "-" ? Console.In.ReadToEnd() : string.Join(' ', args.Skip(2)) },
        "stop" => new Request { Command = "stop", Id = Needs(1) },
        "new" => new Request { Command = "new-conversation", Id = Needs(1) },
        "activity" => new Request { Command = "agent", Id = Needs(1) },
        "quit" => new Request { Command = "quit" },
        "browser" => new Request { Command = "browser", Id = Needs(1), Flag = args.Contains("--hide") },
        _ => throw new ArgumentException($"Unknown command: {args[0]}. See: atray help"),
    };
    var r = await Channel.Send(request);
    if (!r.Ok) { Console.Error.WriteLine(r.Error); return 1; }
    if (args[0] == "list")
        foreach (var i in r.State!.Items) Console.WriteLine($"{i.Id,-14} {i.Kind,-9} {i.Cli,-9} {i.Status,-8} {(i.Group.Length > 0 ? i.Group : "-"),-16} {i.Name}  ({(i.Host is null ? "" : i.Host + ":")}{i.Folder}){(i.Account is null ? "" : $"  [{i.Account}]")}");
    else if (args[0] == "activity")
        foreach (var e in r.Activity!.TakeLast(30)) Console.WriteLine($"{e.At:dd/MM HH:mm:ss} {e.Kind,-5} {e.Text.ReplaceLineEndings(" ")}");
    else Console.WriteLine(r.Id ?? "ok");
    return 0;
}
catch (TimeoutException) { Console.Error.WriteLine("Agent Tray is not running."); return 2; }
catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { Console.Error.WriteLine(e.Message); return 1; }
