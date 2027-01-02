"""Live test on macOS and Linux: opens real terminals, hides and shows them, pretends that the computer restarted and checks that each terminal
comes back to its own conversation. Usage: smoke.py <folder with the programs> <folder for the results>"""
import json, os, urllib.error, urllib.request, pathlib, shutil, signal, subprocess, sys, tempfile, time

app, out = pathlib.Path(sys.argv[1]).resolve(), pathlib.Path(sys.argv[2]).resolve()
mac = sys.platform == "darwin"
out.mkdir(parents=True, exist_ok=True)
base = pathlib.Path(tempfile.mkdtemp(prefix="agent-tray-", dir=os.environ.get("RUNNER_TEMP"))).resolve()
home, shop, programs = base / "data", base / "my shop", base / "bin"
for d in (home, shop, programs):
    d.mkdir()
(base / "courier" / "client").mkdir(parents=True)
shutil.copy(pathlib.Path(__file__).with_name("courier.py"), base / "courier" / "client" / "courier.py")
subprocess.run(["cc", "-o", programs / "claude", pathlib.Path(__file__).with_name("claude.c")], check=True)
(home / "settings.json").write_text(json.dumps({"agentsFolder": str(base / "agents"), "courierFolder": str(base / "courier"), "restoreHidden": False, "language": "en"}))
# The program asks the shell of the person for PATH, so the stand-in goes where that is read.
os.environ.update(AGENT_TRAY_HOME=str(home), PATH=f"{programs}:{os.environ['PATH']}")


def atray(*args, ok=True):
    r = subprocess.run([app / "atray", *args, "--json"], capture_output=True, text=True, timeout=120)
    print("atray", *args, "->", r.stdout.strip()[:300], r.stderr.strip()[:300], flush=True)
    answer = json.loads(r.stdout)
    assert answer["ok"] or not ok, answer
    return answer


def terminals():
    return {i["id"]: i for i in atray("list")["state"]["items"]}


def until(what, test, seconds=60):
    end = time.time() + seconds
    while time.time() < end:
        if (r := test()):
            return r
        time.sleep(1.5)
    raise SystemExit(f"FAILED: {what}")


def picture(name):
    subprocess.run(["screencapture", "-x", out / f"{name}.png"] if mac else ["import", "-window", "root", out / f"{name}.png"], check=False)


def running():
    text = subprocess.run(["ps", "-axo", "pid=,args="], capture_output=True, text=True).stdout
    return {int(l.split(None, 1)[0]): l.split(None, 1)[1] for l in text.splitlines() if str(programs / "claude") in l and ".agent-tray.sh" not in l}


def conversations():
    r = json.loads((home / "open.json").read_text()) if (home / "open.json").exists() else {"sessions": []}
    return {s["name"]: s.get("sessionId") for s in r["sessions"]}


def panel():
    """The web panel of the package: it opens only with its code, and only for its own page."""
    web = atray("web", "--no-open")["web"]
    at = f"http://127.0.0.1:{web['port']}"

    def post(path, body, key=None, origin=at):
        q = urllib.request.Request(at + path, json.dumps(body).encode(), {"Content-Type": "application/json", "Origin": origin, **({"Authorization": f"Bearer {key}"} if key else {})})
        try:
            with urllib.request.urlopen(q, timeout=20) as a:
                return a.status, json.loads(a.read())
        except urllib.error.HTTPError as e:
            return e.code, None
    with urllib.request.urlopen(at, timeout=20) as a:
        assert "/boot.js" in a.read().decode()
    assert post("/api/do", {"command": "state"})[0] == 401
    key = post("/api/login", {"command": "", "text": web["code"], "id": "smoke"})[1]["text"]
    assert post("/api/login", {"command": "", "text": web["code"]})[0] == 401, "a code is good once"
    assert post("/api/do", {"command": "state"}, key, "http://evil.example")[0] == 403
    assert len(post("/api/do", {"command": "state"}, key)[1]["state"]["items"]) >= 2
    # The code was asked for by the person, in a terminal of theirs: this browser may change what only they change.
    seen = post("/api/do", {"command": "accounts", "trust": {"name": "Work", "accounts": ["@work.example"], "off": True}}, key)[1]["accounts"]
    assert seen["may"] and seen["groups"][0]["off"], seen
    assert atray("accounts", "work", "--on")["ok"] and not atray("accounts")["accounts"]["groups"][0].get("off")
    atray("accounts", "Work", "--remove")
    if not mac:
        listening = subprocess.run(["ss", "-ltnH", f"sport = :{web['port']}"], capture_output=True, text=True).stdout
        assert "127.0.0.1" in listening and "0.0.0.0:" + str(web["port"]) not in listening and "[::]" not in listening.split()[3], listening
        shell = atray("open", str(shop), "--name", "plain", "--cli", "shell")["id"]
        until("a plain shell opens", lambda: shell in terminals())
        # An agent may type in this shell, so what runs in it is not the person.
        said = base / "said.json"
        server = next(pathlib.Path(f"/tmp/tmux-{os.getuid()}").glob("agent-tray-*")).name
        subprocess.run(["tmux", "-L", server, "send-keys", "-t", shell, f"'{app / 'atray'}' accounts Evil @evil.example --json > '{said}' 2>&1", "Enter"], check=True)
        until("the shell is refused", lambda: said.exists() and "Only the owner" in said.read_text(), 30)
        assert not atray("accounts")["accounts"]["groups"]
        atray("close", shell)
    atray("web", "revoke", "all")
    until("who was taken away does not come back", lambda: post("/api/do", {"command": "state"}, key)[0] == 401, 20)


try:
    atray("start")
    ids = {n: atray("open", str(shop), "--name", n, "--visible")["id"] for n in ("first", "second")}
    until("both terminals run", lambda: len(running()) == 2)
    until("their windows are visible", lambda: all(terminals()[i].get("visible") for i in ids.values()))
    picture("1 terminals")
    before = until("the conversations are written down", lambda: (c := conversations()) and len(c) == 2 and all(c.values()) and c)
    atray("hide", ids["first"])
    until("the first is hidden", lambda: not terminals()[ids["first"]].get("visible"))
    assert len(running()) == 2, "hiding ended the program"
    picture("2 one hidden")
    atray("show", ids["first"])
    until("the first is back", lambda: terminals()[ids["first"]].get("visible"))

    atray("route", "bot", "team", "terminal:" + ids["second"])
    text = "is it \"ready\"? ção; $HOME `x` " + "long " * 60
    (home / "courier").mkdir(exist_ok=True)
    (home / "courier" / "1.tmp").write_text(json.dumps({"id": "m1", "authority": "owner", "conversation": "team", "text": text, "for": None}, ensure_ascii=False), encoding="utf-8")
    (home / "courier" / "1.tmp").rename(home / "courier" / "1.in")
    typed = pathlib.Path.home() / ".claude" / f"typed-{before['second']}.txt"
    line = until("the message is typed in its terminal", lambda: typed.exists() and typed.read_text(encoding="utf-8"))
    assert text.replace('"', '\\"') in line and line.count("\n") == 1, line
    atray("reply", line.split(" reply ")[1][:6], "it is")
    assert json.loads((home / "courier" / "sent.txt").read_text())[-1] == "it is"
    atray("route", "bot", "team", "--remove")

    until("it is free again", lambda: terminals()[ids["second"]]["status"] == "idle")
    task = atray("send", ids["second"], "--name", "The task of now", "first line\nsecond line")["id"]
    assert terminals()[ids["second"]]["name"] == "The task of now", terminals()[ids["second"]]
    atray("edit", ids["second"], "--name", "second")
    until("the task is typed", lambda: "first line\\nsecond line" in typed.read_text(encoding="utf-8"))
    until("the task ends", lambda: atray("result", task)["task"]["state"] == "done")
    assert "error" in atray("send", ids["second"], "", ok=False)

    subprocess.Popen([app / "AgentTray.Window"], stdout=(out / "window.log").open("w"), stderr=subprocess.STDOUT)
    time.sleep(12)
    picture("3 window")

    print("--- the computer goes off", flush=True)
    subprocess.run(["pkill", "-9", "-f", str(app / "AgentTray")])
    for pid in running():
        os.kill(pid, signal.SIGKILL)
    if mac:
        subprocess.run(["pkill", "-9", "-x", "Terminal"])
    else:
        subprocess.run(["pkill", "-9", "-f", "tmux -L agent-tray-"])
    until("everything ended", lambda: not running())
    snapshot = json.loads((home / "open.json").read_text())
    snapshot["boot"] -= 90_000
    (home / "open.json").write_text(json.dumps(snapshot))

    atray("start")
    back = until("both terminals are back", lambda: len(r := running()) == 2 and r, 90)
    print(before, back, flush=True)
    for name, conversation in before.items():
        assert any(f"--resume {conversation}" in a for a in back.values()), f"{name} did not come back to its conversation"
    time.sleep(4)
    picture("4 back")
    panel()
    for i in ids.values():
        atray("close", i)
    try:
        until("they close", lambda: not running())
        # Just after a restart, what ends is opened again, in rounds of 20 seconds; but not what a person closed.
        time.sleep(25)
        assert not running(), "what was closed by hand came back"
    finally:
        print(subprocess.run("ps -axo pid=,tty=,args= | grep -E 'claude|agent-tray' | grep -v grep", shell=True, capture_output=True, text=True).stdout, flush=True)
        if mac:
            print(subprocess.run(["osascript", "-e", 'tell application "Terminal" to get {id, name, visible} of windows'], capture_output=True, text=True), flush=True)
    atray("quit")
    print("PASSED", flush=True)
finally:
    if (home / "agent-tray.log").exists():
        shutil.copy(home / "agent-tray.log", out / "agent-tray.log")
        print((home / "agent-tray.log").read_text())
    subprocess.run(["pkill", "-9", "-f", str(app / "AgentTray")])
