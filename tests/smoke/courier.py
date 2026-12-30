"""Stands in for whatsapp-agent-courier in the live test: one group, one message, and it writes down what is sent."""
import json, os, pathlib, sys, time

box = pathlib.Path(os.environ["AGENT_TRAY_HOME"]) / "courier"
box.mkdir(exist_ok=True)
args = sys.argv[1:]
if "accounts" in args:
    print(json.dumps({"accounts": [{"id": "bot", "channel": "telegram", "label": "Bot", "state": "connected"}]}))
elif "conversations" in args:
    print(json.dumps({"conversations": [{"alias": "team", "label": "Team", "kind": "group", "account": "bot", "projects": ["shop"], "people": []}]}))
elif "listen" in args:
    while True:
        for f in sorted(box.glob("*.in")):
            print(f.read_text(encoding="utf-8").strip(), flush=True)
            f.unlink()
        time.sleep(0.5)
else:
    with (box / "sent.txt").open("a", encoding="utf-8") as f:
        f.write(json.dumps(args) + "\n")
