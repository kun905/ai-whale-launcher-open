# SPDX-License-Identifier: AGPL-3.0-only
"""M7.2 only. Check the native, disconnected MCP helper in a real Codex app-server."""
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

# Reuse the offline Responses server and app-server RPC client, not the Python MCP.
sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "m70"))
from probe import Codex, Gateway, PROMPT, SERVER, TEST_KEY, check
sys.path.pop(0)

# The M7.0 fixture predates newer models. stdio.py separately checks backwards
# compatibility. The app-server must expose the exact current native catalog.
CATALOG = Path(__file__).resolve().parents[2] / "resources/image-tools.json"
TOOLS = {t["name"]: t["inputSchema"] for t in json.loads(CATALOG.read_text("utf-8"))["tools"]}


class NativeClient(Codex):
    def __init__(self, cli, helper, folder, port):
        self.events = []
        self.seq = 0
        self.asked = False
        self.decision = "decline"
        env = {k: v for k, v in os.environ.items() if k.upper() in (
            "WINDIR", "SYSTEMROOT", "SYSTEMDRIVE", "COMSPEC", "PATH", "PATHEXT")}
        env.update({k: str(folder) for k in ("CODEX_HOME", "HOME", "USERPROFILE", "APPDATA",
                                            "LOCALAPPDATA", "TEMP", "TMP")})
        env.update(LOCAL_FIXTURE_TOKEN=TEST_KEY, HTTP_PROXY="http://127.0.0.1:1",
                   HTTPS_PROXY="http://127.0.0.1:1", NO_PROXY="127.0.0.1,localhost")
        (folder / "config.toml").write_text(f'''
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
command={json.dumps(str(helper), ensure_ascii=False)}
args=["stdio"]
''', encoding="utf-8")
        self.proc = subprocess.Popen([cli, "app-server", "--listen", "stdio://"], cwd=folder, env=env,
                                     stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
        self.guard = threading.Timer(50, self.proc.kill)
        self.guard.start()


def check_disconnected(result):
    check(result.get("isError") is True, "Expected a tool error")
    blocks = result["content"]
    check(len(blocks) == 1 and blocks[0]["type"] == "text", "Unexpected error content")
    data = json.loads(blocks[0]["text"])
    check(data == result["structuredContent"], "Mismatched error formats")
    check(set(data) == {"status", "code", "message"} and data["status"] == "failed" and
          data["code"] == "IMAGE_NOT_CONNECTED" and data["message"], "Unexpected disconnected response")
    check(all(s not in blocks[0]["text"] for s in (PROMPT, TEST_KEY, "img_", "job_")), "Echoed private input")


def outputs(folder):
    # A new Codex profile includes its own PNG icons for the bundled system skills.
    return {p.relative_to(folder): (p.stat().st_size, p.stat().st_mtime_ns)
            for p in folder.rglob("*") if p.suffix.lower() in {".png", ".jpg", ".jpeg", ".webp", ".dpapi"}}


def run(cli, helper, folder, gateway, decision):
    gateway.requests = 0
    gateway.visible = False
    client = NativeClient(cli, helper, folder, gateway.server_port)
    client.decision = decision
    try:
        init = client.call("initialize", clientInfo=dict(name="whale_m72", title="Whale offline", version="0.1"),
                           capabilities=dict(experimentalApi=True))
        check(Path(init["codexHome"]).resolve() == folder, "Wrong CODEX_HOME")
        client.send(dict(method="initialized", params={}))
        tid = client.call("thread/start", cwd=str(folder), modelProvider="whale1", model="gpt-5.4",
                          sandbox="read-only", approvalPolicy="on-request", ephemeral=True)["thread"]["id"]
        servers = client.call("mcpServerStatus/list", threadId=tid)["data"]
        found = next((s for s in servers if s["name"] == SERVER), None)
        check(found and set(found["tools"]) == TOOLS.keys(), "Unexpected MCP inventory")
        for name, schema in TOOLS.items():
            check(found["tools"][name]["inputSchema"] == schema, "Schema drift: " + name)
        baseline = outputs(folder)
        check(all(p.match("skills/.system/*/assets/*.png") for p in baseline), "Unexpected startup files")

        client.events.clear()
        client.call("turn/start", threadId=tid, input=[dict(type="text", text=PROMPT, text_elements=[])])
        while not any(e["method"] == "turn/completed" for e in client.events):
            client.receive()
        calls = [e["params"]["item"] for e in client.events if e["method"] == "item/completed"
                 and e["params"]["item"]["type"] == "mcpToolCall"]
        check(gateway.visible and gateway.requests == 2, "Expected one local tool call and one follow-up")
        check(client.asked and len(calls) == 1 and calls[0]["server"] == SERVER and
              calls[0]["tool"] == "generate_image", "Missing approval or unexpected tool call")
        item = calls[0]
        if decision == "decline":
            check(item["status"] == "failed" and not item.get("result") and
                  "IMAGE_NOT_CONNECTED" not in json.dumps(item), "Declined call returned a tool result")
        else:
            check("IMAGE_NOT_CONNECTED" in json.dumps(item), "Approved call missed disconnected error")
            for name, args in [
                ("generate_image", dict(prompt=PROMPT)),
                ("edit_image", dict(prompt=PROMPT, reference_id="img_" + "a" * 32)),
                ("get_image_task", dict(task_id="job_" + "b" * 32)),
            ]:
                check_disconnected(client.call("mcpServer/tool/call", threadId=tid, server=SERVER,
                                               tool=name, arguments=args))
            print("PASS native discovery, schemas, three disconnected tools", flush=True)
    finally:
        client.close()
    check(outputs(folder) == baseline, "Unexpected output in isolated profile")
    print("PASS approval " + decision + ", no generated image or credential file", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--codex", type=Path, required=True)
    parser.add_argument("--helper", type=Path, required=True)
    args = parser.parse_args()
    cli, helper = args.codex.resolve(strict=True), args.helper.resolve(strict=True)
    with tempfile.TemporaryDirectory(prefix="AI Whale M72 ") as temp:
        with http.server.HTTPServer(("127.0.0.1", 0), Gateway) as server:
            threading.Thread(target=server.serve_forever, daemon=True).start()
            try:
                for choice in ("decline", "accept"):
                    profile = Path(temp).resolve() / choice
                    profile.mkdir()
                    run(cli, helper, profile, server, choice)
            finally:
                server.shutdown()
                time.sleep(2)  # Release Windows child-process handles before removing the temporary profiles.
