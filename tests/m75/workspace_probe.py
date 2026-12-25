# SPDX-License-Identifier: AGPL-3.0-only
"""Offline Codex cwd probe. No device session, image generation or external service."""
import argparse
import http.server
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import threading
import time
import uuid


sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "m70"))
from probe import Codex, Gateway, SERVER, TEST_KEY, TOOLS, check
from fixture import CATALOG, reply
sys.path.pop(0)


def workspace(folder):
    # Report only labels for paths created by the test, never arbitrary paths.
    for label in ("project A", "project B", "profile", "host"):
        if Path.cwd().resolve() == folder / label:
            return label
    return "other"


def serve(folder):
    """Read-only MCP double. Record the child cwd before any tool invocation."""
    initial = workspace(folder)
    process = uuid.uuid4().hex
    for line in sys.stdin.buffer:
        message = json.loads(line)
        if "id" not in message:
            continue
        out = dict(jsonrpc="2.0", id=message["id"])
        method = message["method"]
        params = message.get("params", {})
        if method == "initialize":
            out["result"] = dict(protocolVersion=params["protocolVersion"], capabilities={"tools": {}},
                                 serverInfo=dict(name=SERVER, version="0.0.1"))
        elif method == "ping":
            out["result"] = {}
        elif method == "tools/list":
            out["result"] = CATALOG
        elif method == "tools/call" and params["name"] == "generate_image":
            out["result"] = reply(dict(status="observed", initial=initial, current=workspace(folder),
                                       process=process))
        else:
            out["error"] = dict(code=-32601, message="Method not found")
        print(json.dumps(out), flush=True)


class Probe(Codex):
    def __init__(self, cli, folder, port):
        self.events = []
        self.seq = 0
        self.asked = False
        self.decision = "accept"
        home = folder / "profile"
        env = {k: v for k, v in os.environ.items() if k.upper() in (
            "WINDIR", "SYSTEMROOT", "SYSTEMDRIVE", "COMSPEC", "PATH", "PATHEXT")}
        env.update({k: str(home) for k in ("CODEX_HOME", "HOME", "USERPROFILE", "APPDATA",
                                         "LOCALAPPDATA", "TEMP", "TMP")})
        env.update(LOCAL_FIXTURE_TOKEN=TEST_KEY, HTTP_PROXY="http://127.0.0.1:1",
                   HTTPS_PROXY="http://127.0.0.1:1", NO_PROXY="127.0.0.1,localhost")
        # Like the launcher, deliberately leave mcp_servers.*.cwd unset.
        args = ["-I", "-B", str(Path(__file__).resolve()), "--stdio", str(folder)]
        (home / "config.toml").write_text(f'''
model_provider="whale1"
model="gpt-5.4"
[analytics]
enabled=false
[model_providers.whale1]
name="AI Whale"
base_url="http://127.0.0.1:{port}/v1"
wire_api="responses"
supports_websockets=false
env_key="LOCAL_FIXTURE_TOKEN"
request_max_retries=0
stream_max_retries=0
[mcp_servers.{SERVER}]
command={json.dumps(sys.executable, ensure_ascii=False)}
args={json.dumps(args, ensure_ascii=False)}
''', encoding="utf-8")
        host = folder / "host"
        version = subprocess.check_output([cli, "--version"], env=env, cwd=host,
                                          stderr=subprocess.DEVNULL, timeout=10)
        print(version.decode().strip(), flush=True)
        self.proc = subprocess.Popen([cli, "app-server", "--listen", "stdio://"], cwd=host, env=env,
                                     stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
        self.guard = threading.Timer(60, self.proc.kill)
        self.guard.start()

    def start(self, project):
        thread = self.call("thread/start", cwd=str(project), modelProvider="whale1", model="gpt-5.4",
                           sandbox="read-only", approvalPolicy="on-request", ephemeral=True)["thread"]
        check(Path(thread["cwd"]).resolve() == project, "Unexpected thread cwd")
        tools = self.call("mcpServerStatus/list", threadId=thread["id"])["data"]
        found = next((s for s in tools if s["name"] == SERVER), None)
        check(found and set(found["tools"]) == TOOLS.keys(), "Missing MCP test fixture")
        return thread["id"]

    def direct(self, tid):
        return self.call("mcpServer/tool/call", threadId=tid, server=SERVER, tool="generate_image",
                         arguments={"prompt": "offline cwd probe"})

    def turn(self, tid, gateway, new_cwd=None):
        self.events.clear()
        self.asked = False
        gateway.visible = False
        gateway.requests = 0
        options = {"cwd": str(new_cwd)} if new_cwd else {}
        self.call("turn/start", threadId=tid, input=[dict(type="text", text="offline cwd probe", text_elements=[])],
                  **options)
        while not any(e["method"] == "turn/completed" and e["params"]["threadId"] == tid for e in self.events):
            self.receive()
        calls = [e["params"]["item"] for e in self.events if e["method"] == "item/completed"
                 and e["params"]["threadId"] == tid and e["params"]["item"]["type"] == "mcpToolCall"]
        check(gateway.visible and gateway.requests == 2 and self.asked, "Missing local approval flow")
        check(len(calls) == 1 and calls[0]["server"] == SERVER and calls[0]["status"] == "completed",
              "Expected exactly one approved tool invocation")
        return calls[0]["result"]


def run(cli, folder, gateway):
    for name in ("profile", "host", "project A", "project B"):
        (folder / name).mkdir()
    client = Probe(cli, folder, gateway.server_port)
    processes = {}
    correct = True
    try:
        init = client.call("initialize", clientInfo=dict(name="whale_m75", title="Whale offline", version="0.1"),
                           capabilities=dict(experimentalApi=True))
        check(Path(init["codexHome"]).resolve() == folder / "profile", "Wrong CODEX_HOME")
        client.send(dict(method="initialized", params={}))
        # Keep A and B open. A third thread moves from project A to B mid-session.
        threads = {t: client.start(folder / ("project " + p)) for t, p in zip("ABC", "ABA")}
        check(len(set(threads.values())) == 3, "Expected three distinct threads")
        for name, kind, expected in (
            ("A", "turn", "A"), ("B", "turn", "B"),
            ("C", "direct", "A"), ("C", "move", "B"), ("C", "direct", "B"),
            ("A", "direct", "A"), ("B", "direct", "B"),
        ):
            tid = threads[name]
            target = folder / ("project " + expected)
            if kind == "direct":
                result = client.direct(tid)
            else:
                result = client.turn(tid, gateway, target if kind == "move" else None)
            actual = client.call("thread/read", threadId=tid, includeTurns=False)["thread"]["cwd"]
            check(Path(actual).resolve() == target, "The active thread cwd did not match the requested project")
            info = json.loads(result["content"][0]["text"])
            check(info["status"] == "observed", "Missing cwd response")
            child = processes.setdefault(info["process"], len(processes) + 1)
            print(f"thread={name} via={kind} child={child} startup={info['initial']} call={info['current']}",
                  flush=True)
            correct &= info["initial"] == info["current"] == "project " + expected
    finally:
        client.close()
    check(correct, "The MCP process cwd does not follow each thread's project")
    print("PASS two projects, three threads, approved turns, direct RPC and cwd changes in one app-server", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--stdio", type=Path, help=argparse.SUPPRESS)
    mode.add_argument("--codex", type=Path, help="Path to the installed Codex CLI")
    args = parser.parse_args()
    if args.stdio:
        serve(args.stdio.resolve(strict=True))
    else:
        with tempfile.TemporaryDirectory(prefix="AI Whale M75 cwd ") as temp:
            with http.server.HTTPServer(("127.0.0.1", 0), Gateway) as gateway:
                threading.Thread(target=gateway.serve_forever, daemon=True).start()
                try:
                    run(args.codex.resolve(strict=True), Path(temp).resolve(), gateway)
                finally:
                    gateway.shutdown()
                    time.sleep(2)  # Allow Windows child process handles to close.
