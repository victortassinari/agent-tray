# Security

Report problems through **Security, Report a vulnerability** on GitHub, not in a public issue.

What to know before using it:

- An agent runs with your user. `permission` is enforced by its CLI, not by Agent Tray.
- An agent can write in its own folder. What it asks for in `agent.json` beyond what you granted [waits for you](docs/creating-agents.md#what-you-granted). Its rules, skills and
  MCP file have no such check, and neither has a new agent folder that a program writes by hand: it is granted as it is first seen.
- Whoever can write to an agent on WhatsApp can ask it for things. Keep the group small and the permission below `full`.
- A customer service agent runs without tools, and the run is stopped if one shows up. It still runs on your computer, with your subscription, and
  whoever writes to it may get it to repeat its own rules.
- Codex and opencode always read the personal instructions of the computer, if there are any. Agent Tray refuses to put them to talk to others then.
- A message routed to a terminal counts as typed by you, with the permission of that terminal. In a group, that goes for everybody with `execute`.
- An agent cannot open or command, through Agent Tray, a terminal that may do more than itself. It is a check on the command line, not an isolation: a CLI
  that may run any command runs as you.
- What a terminal answers goes to the agent that gave it the task, and may carry instructions from a page or file that it read.
- With approvals by message on, whoever controls your WhatsApp or Telegram can approve what your agents ask for. Hiding secrets in the requests goes by their
  usual shapes, and can miss one. A request with a hidden part, or that did not arrive whole, cannot be approved by message.
- Whoever gets into the [web panel](docs/web-panel.md#how-it-is-protected) does what you do, `root` included. It listens only on the computer itself: reach it by SSH or a private network, and never publish it.
- Browser profiles, conversations and history are stored on your disk without extra encryption.
- A browser with a control port can be used by any program on the computer while it is open.
- The programs are not signed.
