# The web panel, and computers without a screen

The panel is Agent Tray in a browser: the agents, the terminals themselves, the messages, what was spent and the settings. It is the whole window of a
server that has no screen, and it is there on Windows and macOS too.

![Two terminals side by side in the panel](images/panel-terminals.png)

## A server, from zero

You need a computer with Linux (Ubuntu, Debian, Fedora, openSUSE or Arch) that you enter by SSH. As `root` or as another user, each with its own Agent Tray.

1. In your computer, open Agent Tray, **Computers**, type the SSH name (from `~/.ssh/config`, or `user@address`) and connect.
2. If that computer is not ready, press **Prepare this computer**. A terminal opens where `ssh` itself asks what it needs, your key goes there if you say yes,
   and Agent Tray is installed there, with `tmux` and ICU when they are missing.
3. The panel of the server opens in a window of your computer. If the connection falls it comes back by itself, and what runs there never stops.

In a terminal it is the same: `atray connect <SSH name> --setup` once, and then `atray connect <SSH name>`, which opens it in your browser until Ctrl+C.

![What is open in the server](images/panel-home.png)

## In the same computer

`atray web` starts the panel and opens it in the browser, already signed in. `atray web on` makes it start together with Agent Tray.

## What you can do in it

- **Terminals.** The real ones, with colors, mouse and keys, in tabs or side by side. Closing a tab only stops looking. On a phone there is a row with
  Esc, Tab, Ctrl and the arrows. On Linux you can also open a plain shell. On Windows the panel shows the console as it is there, with its size.
- **Agents.** Create, ask, stop, give [routines](routines.md), and change rules, model and permission.
- **Messages.** Install [whatsapp-agent-courier](https://github.com/victortassinari/whatsapp-agent-courier), start and stop it, see its accounts, choose who
  answers each conversation and what each person may ask for, quiet hours and limits. What asks for a number, a code or a token runs in a terminal: it is
  between you and the courier, and does not pass through the panel.
- **Usage and settings**, as in the window, with the [accounts of Claude that share conversations](reference.md#conversations-in-another-account).

## From a phone, or without Agent Tray in the other side

The panel only listens on the computer where it runs (`127.0.0.1`), and there is no option to change that. To get to it from a phone, use a private network
that gives it a name and HTTPS, such as [Tailscale Serve](https://tailscale.com/docs/features/tailscale-serve):

```bash
atray web on
tailscale serve --bg 7391
atray web allow my-server.my-network.ts.net
atray web --no-open      # type its code in the phone
```

Do not publish it to the internet (Tailscale Funnel, an open port, a public tunnel). Whoever gets in has a shell in that computer.

## How it is protected

Who uses the panel does what you do: in a server where Agent Tray runs as `root`, that is everything.

| | |
| --- | --- |
| Network | only `127.0.0.1`; the way from outside is SSH, or a proxy that you put there |
| Entrance | a code of 100 bits, good once and for ten minutes, given only to who is already in the computer. It goes after the `#` of the address, which no browser sends to a server |
| Key | each browser gets one of 256 bits. Only its digest is written, it ends after 30 days without use, and `atray web revoke` takes it away at once |
| By SSH | the key is only of that tab, is forgotten when the connection falls, and ends in less than an hour without use. The local port is another one each time |
| Other pages | the key is in a header, never in a cookie. Requests and sockets need the exact origin, and only known names are answered, which stops DNS rebinding |
| The page | nothing from outside, a strict content policy, and everything that it shows is text |
| Agents | one with less than `full` permission gets no code, does not see the terminals that may do more, and does not control the courier |
| Port taken | with the panel on, it does not change to another port: a proxy would send you to who took it |

What it does not do:

- It is not a wall against a program that already runs as your user. To keep an agent apart for real, run it as another user.
- In a computer shared with other people, whoever takes the port while the panel is off can show a page in its place to a browser that remembers it. Keep it on (`atray web on`),
  or come by `atray connect`.

`AGENT_TRAY_SSH` chooses another `ssh` program.

## How it is built

`src/AgentTray.Web` is a program of its own (ASP.NET Core, about 55 MB of memory), which the resident starts and which ends with it. It has no state: it
passes requests to the resident by the same local pipe as `atray`, from a list of what a panel may ask, and the page hears what changes by a socket.
A terminal on Linux is another client of the private tmux, by a pseudo terminal; on Windows, it is a mirror of the console. The pages have no build step:
plain modules and [xterm.js](https://xtermjs.org), all inside the program. The desktop window of another computer shows this same page, by a tunnel of SSH.
