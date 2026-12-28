# SPDX-License-Identifier: AGPL-3.0-only
"""Drive the installed Codex app-server against isolated, local HTTP and stdio fixtures."""
import argparse
import base64
import http.server
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import threading
import time

from fixture import ROOT, TOOLS

SERVER = "ai_whale_image"
TEST_KEY = "whale-local-test"
PROMPT = "生成一张纸雕小鲸鱼海报"
FIXTURE = Path(__file__).resolve().with_name("fixture.py")


def check(ok, reason):
    if not ok:
        raise RuntimeError(reason)


def png_bytes(path):
    check(0 < path.stat().st_size <= 12 * 1024**2, "PNG outside test bounds")
    data = path.read_bytes()
    check(data.startswith(b"\x89PNG\r\n\x1a\n"), "Expected PNG fixture")
    return data


def check_image(result, folder, expected, preview):
    check(not result.get("isError"), "MCP error")
    check(len(json.dumps(result, ensure_ascii=False).encode()) <= 56 * 1024, "History budget exceeded")
    content = result["content"]
    details = json.loads(content[0]["text"])
    check(details.get("status") == "completed", "Task not complete")
    if result.get("structuredContent") is not None:
        check(details == result["structuredContent"], "Conflicting result formats")
    path = Path(details["path"]).resolve()
    check(path.parent == folder and path.name == details["reference_id"] + ".png", "Unexpected path")
    check(path.read_bytes() == expected, "Saved bytes differ")
    check(len(content) == 2 and content[1]["type"] == "image" and content[1]["mimeType"] == "image/png",
          "No preview")
    check(base64.b64decode(content[1]["data"], validate=True) == preview, "Preview differs")
    return details


class Gateway(http.server.BaseHTTPRequestHandler):
    """Script a tool call and a final Markdown response. No model or billable upstream."""
    def log_message(self, *args):
        pass

    def do_POST(self):
        if self.path != "/v1/responses" or self.headers.get("Authorization") != "Bearer " + TEST_KEY:
            self.send_error(403)
            return
        state = self.server
        length = int(self.headers["Content-Length"])
        body = json.loads(self.rfile.read(length))
        state.requests += 1
        output = next((item for item in body["input"]
                       if item.get("type") == "function_call_output" and item.get("call_id") == "call_fixture"), None)
        if state.requests == 1:
            tools = body["tools"]
            state.visible = any(t.get("name") == "mcp__" + SERVER and
                                {f["name"] for f in t.get("tools", [])} == TOOLS.keys() for t in tools)
            item = dict(type="function_call", id="fc_fixture", call_id="call_fixture",
                        namespace="mcp__" + SERVER, name="generate_image",
                        arguments=json.dumps(dict(prompt=PROMPT), ensure_ascii=False), status="completed")
        elif state.requests == 2 and output:
            # Derive the link solely from what Codex actually sent to the model.
            payload = output["output"]
            if isinstance(payload, list):
                payload = "\n".join(block.get("text", "") for block in payload)
            result = next((json.loads(line) for line in payload.splitlines()
                           if line.startswith('{"status":')), {})
            state.sent_image = "data:image/" in json.dumps(body["input"])
            path = result.get("path")
            state.markdown = "![小鲸鱼](<" + path + ">)" if path else "ERROR"
            item = dict(type="message", id="msg_fixture", role="assistant", status="completed",
                        content=[dict(type="output_text", text=state.markdown, annotations=[])])
        else:
            self.send_error(400)
            return
        self.respond(item)

    def respond(self, item):
        state = self.server
        res = dict(id="resp_" + str(state.requests), object="response", created_at=int(time.time()),
                   model="gpt-5.4", status="completed", output=[item],
                   usage=dict(input_tokens=1, output_tokens=1, total_tokens=2))
        start = dict(item, status="in_progress")
        if item["type"] == "function_call":
            start["arguments"] = ""
            delta = dict(type="response.function_call_arguments.delta", output_index=0,
                         item_id=item["id"], delta=item["arguments"])
        else:
            start["content"] = []
            delta = dict(type="response.output_text.delta", output_index=0,
                         item_id=item["id"], content_index=0, delta=state.markdown)
        events = [dict(type="response.created", response=dict(res, output=[], status="in_progress")),
                  dict(type="response.output_item.added", output_index=0, item=start), delta,
                  dict(type="response.output_item.done", output_index=0, item=item),
                  dict(type="response.completed", response=res)]
        self.send_response(200)
        self.send_header("Content-Type", "text/event-stream")
        self.end_headers()
        for i, event in enumerate(events):
            event["sequence_number"] = i
            self.wfile.write(("event: " + event["type"] + "\ndata: " + json.dumps(event) + "\n\n").encode())


class Codex:
    def __init__(self, cli, folder, port, extra_servers="", approval_server=SERVER, image_helper=None):
        self.approval_server = approval_server
        self.events = []
        self.seq = 0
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
command={json.dumps(str(image_helper) if image_helper else sys.executable)}
args={json.dumps(["stdio"] if image_helper else ["-I", str(FIXTURE), str(folder)])}
required=true
tool_timeout_sec=12
{extra_servers}
''', encoding="utf-8")
        version = subprocess.check_output([cli, "--version"], env=env, cwd=folder,
                                          stderr=subprocess.DEVNULL, timeout=10)
        print(version.decode().strip(), flush=True)
        self.proc = subprocess.Popen([cli, "app-server", "--listen", "stdio://"], cwd=folder.parent, env=env,
                                     stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
        self.guard = threading.Timer(50, self.proc.kill)
        self.guard.start()

    def close(self):
        self.guard.cancel()
        self.proc.stdin.close()
        try:
            self.proc.wait(timeout=5)
        except subprocess.TimeoutExpired:
            self.proc.kill()
            self.proc.wait()
        self.proc.stdout.close()

    def send(self, msg):
        self.proc.stdin.write((json.dumps(msg) + "\n").encode())
        self.proc.stdin.flush()

    def receive(self):
        raw = self.proc.stdout.readline()
        check(raw, "app-server exited or timed out")
        msg = json.loads(raw)
        if "method" in msg:
            if "id" in msg:
                check(msg["method"] == "mcpServer/elicitation/request"
                      and msg["params"]["serverName"] == getattr(self, "approval_server", SERVER)
                      and msg["params"]["mode"] == "form", "Unexpected request: " + msg["method"])
                self.asked = True
                self.send(dict(id=msg["id"], result=dict(action=self.decision, content={}, _meta=None)))
                return {}
            self.events.append(msg)
        return msg

    def call(self, method, **params):
        self.seq += 1
        self.send(dict(id=self.seq, method=method, params=params))
        while True:
            msg = self.receive()
            if msg.get("id") == self.seq:
                check("result" in msg, "RPC failed: " + method + " " + str(msg.get("error", {}).get("code")))
                return msg["result"]


def preview_fixtures(folder):
    compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    exe = folder / "Preview.exe"
    subprocess.run([compiler, "/nologo", "/r:System.Drawing.dll", "/out:" + str(exe),
                    FIXTURE.with_name("Preview.cs")], cwd=folder, check=True, timeout=20)
    subprocess.run([exe, "original.png", "edited.png"], cwd=folder, check=True, timeout=20)
    previews = [png_bytes(folder / (name + ".preview")) for name in ("original.png", "edited.png")]
    check(max(map(len, previews)) <= 36 * 1024, "Large preview")
    print("Bounded PNG previews (bytes):", *(len(p) for p in previews))
    return previews


def run(cli, folder, original, edited, gateway, decline):
    gateway.requests = 0
    gateway.markdown = None
    original, edited = png_bytes(original), png_bytes(edited)
    (folder / "original.png").write_bytes(original)
    (folder / "edited.png").write_bytes(edited)
    preview, edit_preview = preview_fixtures(folder)
    client = Codex(cli, folder, gateway.server_port)
    client.asked = False
    client.decision = "decline" if decline else "accept"
    try:
        init = client.call("initialize", clientInfo=dict(name="whale_m70", title="Whale offline", version="0.1"),
                           capabilities=dict(experimentalApi=True))
        check(Path(init["codexHome"]).resolve() == folder, "Wrong CODEX_HOME")
        client.send(dict(method="initialized", params={}))
        tid = client.call("thread/start", cwd=str(folder), modelProvider="whale1", model="gpt-5.4",
                          sandbox="read-only", approvalPolicy="on-request", ephemeral=False)["thread"]["id"]
        inventory = client.call("mcpServerStatus/list", threadId=tid)["data"]
        found = next((s for s in inventory if s["name"] == SERVER), None)
        check(found and set(found["tools"]) == TOOLS.keys(), "Image tools not registered")
        print("PASS isolated thread, discovery:", sorted(found["tools"]), flush=True)

        def tool(name, **args):
            return client.call("mcpServer/tool/call", threadId=tid, server=SERVER, tool=name, arguments=args)

        client.events.clear()
        client.call("turn/start", threadId=tid, input=[dict(type="text", text=PROMPT, text_elements=[])])
        while not any(e["method"] == "turn/completed" for e in client.events):
            client.receive()
        completed = [e["params"]["item"] for e in client.events if e["method"] == "item/completed"]
        check(gateway.visible, "No image namespace visible to provider")
        check(client.asked, "Expected fixture approval")
        item = next((i for i in completed if i["type"] == "mcpToolCall"), None)
        if decline:
            check(item and item["status"] == "failed" and not list(folder.glob("img_*.png")),
                  "Declined invocation unexpectedly succeeded")
            print("PASS approval declined, no generated file")
            return
        check(item and item["status"] == "completed" and item["server"] == SERVER, "No completed MCP call")
        details = check_image(item["result"], folder, original, preview)
        check(gateway.requests == 2 and gateway.markdown == "![小鲸鱼](<" + details["path"] + ">)",
              "No image link in tool result")
        check(any(i.get("text") == gateway.markdown for i in completed), "Markdown missing")
        print("PASS approved MCP call, full file, preview, Markdown. Image in provider input:", gateway.sent_image)

        history = client.call("thread/read", threadId=tid, includeTurns=True)["thread"]["turns"]
        items = [i for turn in history for i in turn["items"]]
        saved = next(i for i in items if i["type"] == "mcpToolCall")
        check_image(saved["result"], folder, original, preview)
        check(any(i.get("text") == gateway.markdown for i in items), "Link not retained")
        print("PASS thread/read retained preview and Markdown")

        job = tool("edit_image", prompt="太阳改成月亮", reference_id=details["reference_id"])["structuredContent"]
        check(job["status"] == "pending", "Missing pending result")
        time.sleep(job["retry_after_seconds"])
        first = check_image(tool("get_image_task", task_id=job["task_id"]), folder, edited, edit_preview)
        second = check_image(tool("get_image_task", task_id=job["task_id"]), folder, edited, edit_preview)
        check(first == second and first["path"] != details["path"], "Unexpected result reuse")
        check(len(list(folder.glob("img_*.png"))) == 2, "Unexpected output count")
        print("PASS edit, poll twice, stable file")
        for name, params in [
            ("get_image_task", dict(task_id="job_" + "0" * 32)),
            ("edit_image", dict(prompt=PROMPT, reference_id="img_" + "0" * 32)),
            ("edit_image", dict(prompt=PROMPT, reference_id="../source.png")),
            ("generate_image", dict(prompt="  ")),
            ("generate_image", dict(prompt=PROMPT, model="not-an-image-model")),
            ("generate_image", dict(prompt=PROMPT, endpoint="https://example.invalid")),
        ]:
            check(tool(name, **params)["isError"], "Unexpected input accepted: " + name)
        check(len(list(folder.glob("img_*.png"))) == 2, "Invalid input created an output")
        print("PASS six rejected inputs, no extra files")
    finally:
        client.close()


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("codex", type=Path)
    parser.add_argument("--decline", action="store_true", help="Simulate refusing the fixture approval")
    parser.add_argument("--original", type=Path, default=ROOT / "docs/M7.0/sun.png")
    parser.add_argument("--edited", type=Path, default=ROOT / "docs/M7.0/moon.png")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="AI Whale M70 ") as temp:
        with http.server.HTTPServer(("127.0.0.1", 0), Gateway) as server:
            threading.Thread(target=server.serve_forever, daemon=True).start()
            try:
                run(args.codex.resolve(), Path(temp).resolve(), args.original, args.edited, server, args.decline)
            finally:
                server.shutdown()
                # Windows can retain the thread's working directory while a child exits.
                time.sleep(2)
