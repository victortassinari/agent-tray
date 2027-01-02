namespace AgentTray.Core;

public sealed partial class Hub
{
    private readonly WebAccess _web;
    private readonly WebProgram _panel;

    /// <summary>What the web panel may ask for. Ending Agent Tray would end the panel with it, and the rest is not of a person.</summary>
    public static bool FromWeb(string command) => command is "state" or "show" or "hide" or "hide-all" or "close" or "open" or "save" or "forget" or "send" or "task" or "peek" or "view" or "messages" or "message"
        or "models" or "quotas" or "stats" or "ask" or "scheduled" or "schedule" or "unschedule" or "routine" or "stop" or "new-conversation" or "agent" or "create-agent" or "save-agent" or "conversations" or "route" or "browser"
        or "close-browser" or "settings" or "accounts" or "startup" or "recent" or "web" or "web-code" or "web-revoke" or "courier" or "courier-run" or "courier-send" or "courier-settings" or "courier-person" or "courier-terminal";

    private WebView Panel(string? code = null)
    {
        lock (_lock) return new() { Running = _panel.Running, Port = _panel.Running ? _panel.Port : _settings.WebPort, Code = code, Devices = _web.Devices(), Hosts = [.. _settings.WebHosts] };
    }

    private async Task<Response> Web(Request r)
    {
        switch (r.Command)
        {
            case "web": return new() { Web = Panel() };
            case "web-start": await _panel.Start(_settings.WebPort, Fixed); return new() { Web = Panel(_web.NewCode(r.Flag, r.Owner)) };
            case "web-code": return new() { Web = Panel(_web.NewCode(own: r.Owner)) };
            case "web-login":
                if (_web.Login(r.Text ?? "", r.Id ?? "") is { } key) { _store.Log($"web panel: a browser signed in ({Agent.Short(r.Id ?? "", 60)})"); return new() { Text = key }; }
                _store.LogOnce("web panel", new UnauthorizedAccessException("a code that is not good was refused"));
                throw new UnauthorizedAccessException(Texts.T("This code is not valid any more. Ask for another one.", "Este código não vale mais. Peça outro."));
            case "web-check": return new() { Ok = _web.Check(r.Text ?? ""), Web = new() { Hosts = [.. _settings.WebHosts] } };
            case "web-revoke": return new() { Text = _web.Revoke(r.Id ?? "").ToString() };
            default: throw new ArgumentException($"Unknown command: {r.Command}");
        }
    }

    /// <summary>Who always comes by the same port, as a proxy does, cannot be sent to another program that took it: then it is better not to start.</summary>
    private bool Fixed => _settings.WebPanel || _settings.WebHosts.Count > 0;

    /// <summary>What opens the computer whole. It is not given to a process that is already gone, as one that an agent leaves behind to hide who it is.</summary>
    internal static bool Opens(string command) => command is "view" or "web" or "courier" || command.StartsWith("web-") || command.StartsWith("courier-");

    /// <summary>After the settings changed, or at the start.</summary>
    private void FollowPanel()
    {
        if (!_settings.WebPanel) { if (_panel.Running) _panel.Stop(); return; }
        _ = Task.Run(async () => { try { await _panel.Start(_settings.WebPort, Fixed); } catch (Exception e) { _store.LogOnce("web panel", e); } });
    }

    /// <summary>The name that a proxy gives to this computer: letters, numbers, dots and hyphens.</summary>
    public static bool IsHostName(string h) => h.Length is > 0 and < 254 && h.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-') && char.IsAsciiLetterOrDigit(h[0]);
}
