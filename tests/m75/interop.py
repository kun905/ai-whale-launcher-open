# SPDX-License-Identifier: AGPL-3.0-only
"""Cross-language fixture with isolated credentials and loopback services.
The Go overlay and .NET driver are temporary. Cargo caches a separate M75Loopback
target. No endpoint override, fixture session or test root is compiled into the release.
"""
import argparse
import base64
import contextlib
from decimal import Decimal
import hashlib
import http.client
import http.server
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import threading
import time

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path.insert(0, str(HERE.parent / "m70"))
from probe import Codex, SERVER, TEST_KEY, TOOLS, check
sys.path.pop(0)


@contextlib.contextmanager
def scratch():
    # Codex child processes on Windows can briefly retain a directory handle
    # after the stdio peer exits. Retry only teardown, never a request.
    tmp = tempfile.TemporaryDirectory(prefix="Whale M75 ")
    try:
        yield tmp.name
    finally:
        # Revoke only this fixture's temporary grant, including on assertion
        # failure. Let the launcher-owned host finish before removing its EXE.
        root = Path(tmp.name)
        grant = root / "device" / "image-access.dpapi"
        if grant.is_file() and not markers_closed(root, "host"):
            grant.unlink()
        wait_for(lambda: markers_closed(root, "host"), "Temporary host did not exit", timeout=12)
        for attempt in range(12):
            try:
                tmp.cleanup()
                break
            except PermissionError as exc:
                if getattr(exc, "winerror", None) != 32 or attempt == 11:
                    raise
                time.sleep(.5)

def replace(text, before, after):
    check(text.count(before) == 1, "Unexpected build input, review fixture")
    return text.replace(before, after)


def compile_gateway(folder, go, backend, postgres=False):
    dest = folder / "gateway.test.exe"
    overlay = folder / "overlay.json"
    names = ["gateway_test.go"]
    if postgres:
        names.append("postgres_test.go")
    overlay.write_text(json.dumps({"Replace": {
        str(backend / "internal/handler" / ("m75_" + name)): str(HERE / name) for name in names
    }}), encoding="utf-8")
    subprocess.run([go, "test", "-tags", "unit", "-overlay=" + str(overlay), "-c",
                    "-o", dest, "./internal/handler"], cwd=backend, timeout=240, check=True,
                   env=dict(os.environ, GOPROXY="off", GOWORK="off"))
    return dest


def compile_clients(folder, port, postgres=False):
    check(1024 <= port <= 65535, "Invalid ephemeral port")
    # Copy only the standalone MCP target; leave the original target untouched.
    src = ROOT / "native"
    project = folder / "native"
    target = project / "src/image_mcp"
    shutil.copytree(src / "src/image_mcp", target)
    (folder / "resources").mkdir()
    shutil.copyfile(ROOT / "resources/image-tools.json", folder / "resources/image-tools.json")
    shutil.copyfile(src / "Cargo.lock", project / "Cargo.lock")
    manifest = replace((src / "Cargo.toml").read_text(), 'name = "WhaleImageMcp"', 'name = "M75Loopback"')
    (project / "Cargo.toml").write_text(manifest, encoding="utf-8")
    (project / "src/main.rs").write_text("fn main() {}", encoding="utf-8")
    # Never access the Windows user's real KnownFolder. This build is pinned to
    # the fresh fixture directory and one immutable loopback TCP port.
    path = target / "access.rs"
    text = path.read_text(encoding="utf-8")
    text = "\n".join(line for line in text.splitlines()
                     if not line.startswith(("use windows::Win32::System::Com::CoTaskMemFree;",
                                             "use windows::Win32::UI::Shell::")))
    start = text.index("fn app_root() -> Result<PathBuf, ()> {")
    end = text.index("\n}", start) + 2
    path.write_text(text[:start] + 'fn app_root() -> Result<PathBuf, ()> { Ok(PathBuf::from(r#"'
                    + str(folder / "device") + '"#)) }' + text[end:], encoding="utf-8")
    path = target / "transport.rs"
    text = replace(path.read_text(encoding="utf-8"), 'const HOST: &str = "sub.aigcwhale.top";',
                   'const HOST: &str = "127.0.0.1";')
    text = replace(text, "Origin::Gateway => (HOST, 443, WINHTTP_FLAG_SECURE)",
                   f'Origin::Gateway => (HOST, {port}, WINHTTP_OPEN_REQUEST_FLAGS(0))')
    path.write_text(text, encoding="utf-8")
    # Only the copied stdio branch holds this exclusive Windows handle. Wait
    # for it to close before allowing the independent worker to receive bytes.
    path = target / "main.rs"
    entry = "let mut server = Server::new(sub2api::Backend::installed());"
    marker = '''use std::os::windows::fs::OpenOptionsExt;
    let _stdio_probe = std::fs::OpenOptions::new().write(true).create(true).truncate(true)
        .share_mode(0).open(std::path::Path::new(r#"''' + str(folder) + '''"#)
        .join(format!("stdio-{}.lock", std::process::id()))).unwrap();
    '''
    text = replace(path.read_text(encoding="utf-8"), entry, marker + entry)
    host = "return match local_host::serve() {"
    path.write_text(replace(text, host, marker.replace("stdio-", "host-") + host), encoding="utf-8")
    build = src / "target"
    subprocess.run(["cargo", "build", "--offline", "--release", "--locked", "--quiet",
                    "--bin", "M75Loopback", "--target-dir", build], cwd=project, timeout=360, check=True)
    helper = build / "release/M75Loopback.exe"
    # The .NET fixture also has a fixed dummy destination. No proxy credentials.
    common = replace((ROOT / "src/Common.cs").read_text(encoding="utf-8"),
                     'const string Site="https://sub.aigcwhale.top"', f'const string Site="http://127.0.0.1:{port}"')
    common = replace(common, "request.UserAgent=UserAgent;", "request.Proxy=null;request.UserAgent=UserAgent;")
    (folder / "Common.cs").write_text(common, encoding="utf-8")
    framework = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319"
    dlls = ["Tomlyn", "Newtonsoft.Json", "Microsoft.Web.WebView2.WinForms", "Microsoft.Web.WebView2.Core"]
    for dll in dlls:
        shutil.copyfile(ROOT / "build/app" / (dll + ".dll"), folder / (dll + ".dll"))
    sources = sorted(p for p in (ROOT / "src").glob("*.cs")
                     if p.name not in {"Common.cs", "Helper.cs", "UpdateWorker.cs", "PortableUpdate.cs"})
    fixture = HERE / "Driver.cs"
    if postgres:
        text = replace(fixture.read_text(encoding="utf-8"), '''var session="awdev_"+new string('b',64);''',
                       '''if(args[0]=="revoke")return PostgresDevice.Revoke();
                var session=PostgresDevice.Session();''')
        fixture = folder / "Driver.cs"
        fixture.write_text(text, encoding="utf-8")
        sources.append(HERE / "PostgresDevice.cs")
    refs = ["System.Security", "System.Web.Extensions", "System.Drawing", "System.Windows.Forms",
            "System.IO.Compression", "System.Xml.Linq"] + dlls
    subprocess.run([framework / "csc.exe", "/nologo", "/target:exe", "/platform:x64", "/codepage:65001",
                    "/main:AIWhale.InteropFixture", "/out:fixture.exe", "/resource:" + str(helper) + ",imageMcp",
                    "/r:" + str(framework / "netstandard.dll"), *["/r:" + n + ".dll" for n in refs],
                    "Common.cs", fixture, *sources], cwd=folder, timeout=45, check=True)


def private_env(folder):
    env = {k:v for k,v in os.environ.items() if k.upper() in {
        "SYSTEMROOT", "SYSTEMDRIVE", "WINDIR", "COMSPEC", "PATH", "PATHEXT"}}
    env.update({k:str(folder / "codex") for k in ("CODEX_HOME", "HOME", "USERPROFILE", "APPDATA",
                                                "LOCALAPPDATA", "TEMP", "TMP")})
    env.update(LOCAL_FIXTURE_TOKEN=TEST_KEY, HTTP_PROXY="http://127.0.0.1:1",
               HTTPS_PROXY="http://127.0.0.1:1", NO_PROXY="127.0.0.1,localhost")
    return env


@contextlib.contextmanager
def gateway(folder, exe, pg_password=None):
    bridge = (folder / "bridge.flag").is_file()
    timeout = 1350 if bridge else 210
    name = "TestM75Gateway"
    env = dict(private_env(folder), M75_HOME=str(folder))
    if pg_password is not None:
        check(not bridge and os.environ.get("WHALE_TEST_LOOPBACK") == "1" and pg_password.strip(),
              "PostgreSQL requires an isolated loopback cluster without an upstream bridge")
        name, timeout = "TestM75PostgresGateway", 340
        env.update(WHALE_TEST_LOOPBACK="1", PGPASSWORD=pg_password)
    with subprocess.Popen([exe, f"-test.run=^{name}$", f"-test.timeout={timeout}s"], cwd=folder,
                          env=env) as proc:
        try:
            ready = folder / "port.txt"
            for _ in range(2200 if pg_password else 200):
                if ready.is_file() or proc.poll() is not None:
                    break
                time.sleep(.05)
            check(ready.is_file(), "Local Go server failed to start")
            yield int(ready.read_text("ascii"))
        finally:
            (folder / "stop").touch()
            try:
                proc.wait(20 if pg_password else 8)
            except subprocess.TimeoutExpired:
                proc.kill()
    check(proc.returncode == 0, "Gateway fixture failed")


def stats(port):
    with contextlib.closing(http.client.HTTPConnection("127.0.0.1", port, timeout=4)) as conn:
        conn.request("GET", "/m75/stats")
        res = conn.getresponse()
        check(res.status == 200, "Local gateway stats error")
        return json.loads(res.read(4096))


def driver(folder, *args):
    subprocess.run([folder / "fixture.exe", *args], cwd=folder, env=private_env(folder), timeout=20, check=True)


PROMPT = "生成一张纸雕小鲸鱼海报"
MODELS = ["gpt-image-2.6-sunburst", "gpt-image-2.5-sunburst", "gpt-image-2.6-flare"]


class Responses(http.server.BaseHTTPRequestHandler):
    """Deterministic model substitute. Later actions use only real tool output."""
    def log_message(self, *args):
        pass

    def do_POST(self):
        if self.path != "/v1/responses" or self.headers.get("Authorization") != "Bearer " + TEST_KEY:
            self.send_error(403)
            return
        state = self.server
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        state.steps += 1
        state.inventory |= any(t.get("name") == "mcp__" + SERVER and
                               {f["name"] for f in t.get("tools", [])} == TOOLS.keys()
                               for t in body["tools"])
        output = next((i["output"] for i in reversed(body["input"])
                       if i.get("type") == "function_call_output" and
                       i.get("call_id") == f"call_{state.round}_{state.steps-1}"), None)
        if state.steps == 1:
            name, args = state.action
        elif output is not None and state.steps <= 6:
            payload = output if isinstance(output, str) else "\n".join(b.get("text","") for b in output)
            detail = next((json.loads(line) for line in payload.splitlines() if line.startswith('{"status":')), {})
            if detail.get("status") == "pending" and not state.defer:
                pause(detail)
                name, args = "get_image_task", {"task_id":detail["task_id"]}
            else:
                name = None
                state.caption = "declined"
                if detail.get("status") == "completed":
                    state.caption = "![鲸鱼](<" + detail["path"] + ">)"
                elif detail.get("status") == "pending":
                    state.caption = "已受理，稍后查询原任务。"
                elif detail.get("code"):
                    state.caption = detail["code"]
        else:
            self.send_error(400)
            return
        if name:
            item = dict(type="function_call", id=f"fc_{state.round}_{state.steps}", call_id=f"call_{state.round}_{state.steps}",
                        namespace="mcp__" + SERVER, name=name,
                        arguments=json.dumps(args, ensure_ascii=False), status="completed")
            start = dict(item, arguments="", status="in_progress")
            delta = dict(type="response.function_call_arguments.delta", item_id=item["id"],
                         delta=item["arguments"], output_index=0)
        else:
            item = dict(type="message", id=f"msg_m75_{state.round}", role="assistant", status="completed",
                        content=[dict(type="output_text", text=state.caption, annotations=[])])
            start = dict(item, content=[], status="in_progress")
            delta = dict(type="response.output_text.delta", item_id=item["id"], delta=state.caption,
                         output_index=0, content_index=0)
        res = dict(id=f"resp_{state.round}_{state.steps}", object="response", created_at=int(time.time()),
                   model="gpt-5.4", status="completed", output=[item],
                   usage=dict(input_tokens=1, output_tokens=1, total_tokens=2))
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


def pause(job):
    seconds = job["retry_after_seconds"]
    check(0 < seconds <= 15, "Invalid polling delay")
    time.sleep(seconds + .1)


def wait_for(condition, message, timeout=15):
    deadline = time.monotonic() + timeout
    while not condition():
        check(time.monotonic() < deadline, message)
        time.sleep(.1)


def markers_closed(folder, kind):
    markers = list(folder.glob(kind + "-*.lock"))
    if kind == "stdio":
        check(markers, "Missing MCP process markers")
    try:
        for marker in markers:
            with marker.open("rb"):
                pass
    except PermissionError:
        return False
    return True


class Session(Codex):
    def __init__(self, cli, folder, timeout=70):
        self.events = []
        self.seq = 0
        self.asked = False
        self.decision = "accept"
        self.proc = subprocess.Popen([cli, "app-server", "--listen", "stdio://"], cwd=folder,
                                     env=private_env(folder), stdin=subprocess.PIPE,
                                     stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
        self.guard = threading.Timer(timeout, self.proc.kill)
        self.guard.start()

    def connect(self, folder):
        init = self.call("initialize", clientInfo=dict(name="whale_m75", title="Whale test", version="0.1"),
                         capabilities=dict(experimentalApi=True))
        check(Path(init["codexHome"]).resolve() == folder / "codex", "Unexpected Codex profile")
        self.send(dict(method="initialized", params={}))

    def start(self, project):
        tid = self.call("thread/start", cwd=str(project), modelProvider="whale1", model="gpt-5.4",
                        sandbox="read-only", approvalPolicy="on-request", ephemeral=False)["thread"]["id"]
        data = self.call("mcpServerStatus/list", threadId=tid)["data"]
        check(any(s["name"] == SERVER and set(s["tools"]) == TOOLS.keys() for s in data),
              "Client did not discover the 3 registered tools")
        return tid

    def turn(self, tid, site, decision, action=None, defer=False):
        site.steps, site.caption, site.inventory = 0, "", False
        site.round = getattr(site, "round", 0) + 1
        site.action = action or ("generate_image", {"prompt": PROMPT})
        site.defer = defer
        self.asked, self.decision = False, decision
        self.events.clear()
        text = site.action[1].get("prompt", "查询并展示刚才的图片")
        self.call("turn/start", threadId=tid, input=[dict(type="text", text=text, text_elements=[])])
        while not any(e["method"] == "turn/completed" for e in self.events):
            self.receive()
        check(site.inventory and (self.asked or site.action[0] == "get_image_task"), "Missing discovery or approval")
        return [e["params"]["item"] for e in self.events if e["method"] == "item/completed"]

    def tool(self, tid, name, **kwargs):
        return self.call("mcpServer/tool/call", threadId=tid, server=SERVER, tool=name, arguments=kwargs)

    def history(self, tid):
        turns = self.call("thread/read", threadId=tid, includeTurns=True)["thread"]["turns"]
        return [i for t in turns for i in t.get("items", [])]


def details(result):
    data = json.loads(result["content"][0]["text"])
    check(data == result.get("structuredContent", data), "Tool result formats diverged")
    return data


def check_stdio_reconnect(folder, port):
    import _winapi
    device = folder / "device"
    helpers = list((device / "ImageMcp").glob("v*/WhaleImageMcp.exe"))
    check(len(helpers) == 1 and helpers[0].resolve().is_relative_to(device), "Expected one local fixture helper")
    lookup = dict(name="get_image_task", arguments=dict(task_id="job_" + "a" * 32))
    before = stats(port)
    exe, project = str(helpers[0]), str(folder / "project A")
    for locked, command, cwd in (
        ("device.dpapi", exe, project),
        ("image-access.dpapi", exe, project),
        (None, exe, project),
        (None, exe, "\\\\?\\" + project),
        (None, "\\\\?\\" + exe, project),
        (None, exe.lower(), project),
    ):
        with contextlib.ExitStack() as lock:
            if locked:
                # Deny sharing before startup. Never read or change the test device file.
                handle = _winapi.CreateFile(str(device / locked), _winapi.GENERIC_READ,
                                            0, 0, _winapi.OPEN_EXISTING, 0, 0)
                lock.callback(_winapi.CloseHandle, handle)
            with subprocess.Popen([command, "stdio"], cwd=cwd, env=private_env(folder),
                                  stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL) as proc:
                def rpc(seq, method, **params):
                    msg = dict(jsonrpc="2.0", method=method, params=params)
                    if seq is not None:
                        msg["id"] = seq
                    proc.stdin.write((json.dumps(msg) + "\n").encode())
                    proc.stdin.flush()
                    if seq is not None:
                        reply = json.loads(proc.stdout.readline(65536))
                        check(reply.get("id") == seq and "result" in reply, "Unexpected stdio response")
                        return reply["result"]

                guard = threading.Timer(12, proc.kill)
                guard.start()
                try:
                    rpc(1, "initialize", protocolVersion="2025-11-25", capabilities={},
                        clientInfo=dict(name="m75_reconnect", version="1"))
                    rpc(None, "notifications/initialized")
                    if locked:
                        check(details(rpc(2, "tools/call", **lookup)).get("code") == "IMAGE_NOT_CONNECTED",
                              "Locked " + locked + " should prevent initial binding")
                        lock.close()
                    check(details(rpc(3, "tools/call", **lookup)).get("code") == "IMAGE_TASK_NOT_FOUND",
                          "Same stdio did not recover" if locked else "Restarted stdio did not connect")
                    proc.stdin.close()
                    check(proc.wait(timeout=4) == 0, "Reconnect probe failed to exit")
                finally:
                    guard.cancel()
                    if proc.poll() is None:
                        proc.kill()
    after = stats(port)
    check(after == before and after["tokens"] == after["posts"] == after["submits"] == 0,
          "Local reconnect probe contacted the gateway")
    print("PASS both locks recovered in the same stdio, normal and alternate Windows paths reconnected without submission",
          flush=True)


def completed(result, folder, expected):
    info = details(result)
    check(info["status"] == "completed", "Tool did not complete: " + info.get("code", info["status"]))
    path = Path(info["path"]).resolve()
    check(path.is_relative_to(folder / "device/ImageTasks") and path.name == info["reference_id"] + ".png"
          and path.read_bytes() == expected, "Wrong output or output location")
    blocks = result["content"]
    check(len(blocks) == 2 and blocks[1]["type"] == "image" and blocks[1]["mimeType"] == "image/png",
          "Preview missing")
    preview = base64.b64decode(blocks[1]["data"], validate=True)
    check(preview.startswith(b"\x89PNG\r\n\x1a\n") and len(preview) <= 36*1024 and
          len(json.dumps(result, ensure_ascii=False).encode()) <= 56*1024, "Invalid preview budget")
    return info


def recover(host, tid, job):
    for _ in range(4):
        pause(job)
        result = host.tool(tid, "get_image_task", task_id=job["task_id"])
        job = details(result)
        if job["status"] != "pending":
            return result
    raise RuntimeError("Local worker exceeded polling budget")


def check_unknown(result, job):
    data = details(result)
    check(data["status"] == "unknown" and data.get("code") == "IMAGE_RESULT_UNKNOWN"
          and data.get("task_id") == job["task_id"] and "retry_after_seconds" not in data
          and "path" not in data and "reference_id" not in data,
          "Lost response must stay unknown without further polling or resubmission")


def configure(folder, site, port, fixed_model=None):
    config = folder / "codex/config.toml"
    config.write_text(f'''model_provider="whale1"
model="gpt-5.4"
[analytics]
enabled=false
[model_providers.whale1]
name="AI Whale"
base_url="http://127.0.0.1:{site.server_port}/v1"
wire_api="responses"
supports_websockets=false
env_key="LOCAL_FIXTURE_TOKEN"
request_max_retries=0
stream_max_retries=0
''', encoding="utf-8")
    check(stats(port)["allocations"] == 0, "Unexpected pre-existing authorization")
    if fixed_model:
        driver(folder, "enable", fixed_model)
    else:
        driver(folder, "default")
    check(stats(port)["allocations"] == 1, "Wrong device key count")
    print("PASS .NET device opt-in, Go HTTP status, DPAPI grant and verified image registration", flush=True)
    return config


def check_synthetic_charges(state, expected):
    # Disposable test wallet starts at 2.00. The fixed test amount is unrelated
    # to provider prices, billing rules or the customer's real wallet.
    fees = state["synthetic"]
    total = Decimal("0.01") * expected
    check(not fees["failed"] and fees["rows"] == fees["matched"] == fees["duplicates_ignored"] == expected
          and Decimal(fees["balance"]) == Decimal("2.00") - total
          and Decimal(fees["image_usage"]) == total and Decimal(fees["chat_usage"]) == 0,
          f"PostgreSQL synthetic charge mismatch after {expected} completions: {fees}")


def exercise(cli, folder, site, port, postgres=False):
    original = (folder / "first.png").read_bytes()
    edited = (folder / "second.png").read_bytes()
    a, b = folder / "project A", folder / "project B"
    config = configure(folder, site, port)
    check_stdio_reconnect(folder, port)
    if postgres:
        state = stats(port)
        check(state["linked"] and state["enabled"] and state["live"] and state["claims"] == 0,
              "Dedicated image key was not bound to the approved device and image group")
        check_synthetic_charges(state, 0)
        print("PASS PostgreSQL device 8 excluded, device 9 paired once, chat group 6 and image group 14", flush=True)
    with contextlib.closing(Session(cli, folder)) as host:
        host.connect(folder)
        rejected = host.turn(host.start(a), site, "decline")
        check(any(i["type"] == "mcpToolCall" and i["status"] == "failed" for i in rejected)
              and stats(port)["tokens"] == stats(port)["submits"] == 0, "Rejected request was executed")
        print("PASS declined approval obtained no short-lived token, no image submission", flush=True)
        tid = host.start(a)
        items = host.turn(tid, site, "accept")
        caption = site.caption
        first = history_check(items, folder, original, caption)
        check(history_check(host.history(tid), folder, original, caption) == first, "History mismatch")
        print("PASS turn approval, direct delivery, local status, preview, Markdown, thread/read", flush=True)
        other = host.start(b)
        foreign = host.tool(other, "get_image_task", task_id=first["task_id"])
        check(details(foreign).get("code") == "IMAGE_TASK_NOT_FOUND", "Foreign job visible")
        foreign_edit = host.tool(other, "edit_image", prompt="跨目录隔离", reference_id=first["reference_id"])
        check(foreign_edit["isError"] and stats(port)["submits"] == 1, "Foreign reference accepted")
        print("PASS project B cannot query project A or submit its reference", flush=True)
        args = dict(prompt="将太阳改成月亮", reference_id=first["reference_id"], model=MODELS[1])
        job = details(host.tool(tid, "edit_image", **args))
        check(job["status"] == "pending", "Missing local edit task")
        wait_for(lambda: stats(port)["edits"] == 1, "Background edit did not reach the upstream")
        again = details(host.tool(tid, "edit_image", **args))
        pending = details(host.tool(tid, "get_image_task", task_id=job["task_id"]))
        check(again["task_id"] == pending["task_id"] == job["task_id"]
              and again["status"] == pending["status"] == "pending" and stats(port)["posts"] == 2,
              "Repeated edit created another task or reposted")
        if postgres:
            # The edit is still blocked. A declined turn, the HTTP replay and
            # the pending duplicate did not incur an additional charge.
            check_synthetic_charges(stats(port), 1)
        check(not markers_closed(folder, "stdio"), "MCP process marker did not track the active session")
        check((Path(first["path"]).resolve().parent / (job["task_id"] + ".active")).exists(),
              "No active job lease before app-server shutdown")
        print("PASS duplicate in-flight edit returned the same local task with a single POST", flush=True)
    # No MCP session or get_image_task call may be needed to publish the file.
    wait_for(lambda: markers_closed(folder, "stdio"), "A stdio MCP process remained after app-server exit")
    check(not markers_closed(folder, "host"), "The launcher host did not survive app-server exit")
    first_path = Path(first["path"]).resolve()

    def new_images():
        return [p for p in first_path.parent.glob("img_*.png") if p != first_path]

    check(not new_images(), "Image available before the upstream replied")
    check((first_path.parent / (job["task_id"] + ".active")).exists(),
          "Edit worker lost its job lease on app-server shutdown")
    (folder / "release-edit").touch(exist_ok=False)
    wait_for(lambda: len(new_images()) == 1, "Detached worker did not save the image after app-server exit")
    second_path, = new_images()
    check(second_path.read_bytes() == edited, "Detached worker saved wrong bytes")
    print("PASS background worker saved the edit after app-server and stdio MCP exit", flush=True)
    with contextlib.closing(Session(cli, folder)) as host:
        host.connect(folder)
        check(history_check(host.history(tid), folder, original, caption) == first, "Restart lost history")
        resumed = host.start(a)
        before = stats(port)
        if postgres:
            check_synthetic_charges(before, 2)
        second = completed(recover(host, resumed, job), folder, edited)
        check(Path(second["path"]).resolve() == second_path and second["task_id"] == job["task_id"]
              and before["posts"] == 2, "Restart did not return the original edit")
        check(completed(host.tool(resumed, "get_image_task", task_id=second["task_id"]), folder, edited)
              == second and stats(port) == before, "Local read contacted the gateway")
        print("PASS restart retained history and returned the saved image without gateway requests", flush=True)
        driver(folder, "model", MODELS[2])
        stale = host.tool(resumed, "generate_image", prompt="禁止旧进程提交")
        check(stale["isError"] and stats(port)["submits"] == 2, "Old helper adopted another grant")
    with contextlib.closing(Session(cli, folder)) as host:
        host.connect(folder)
        tid2 = host.start(a)
        params = dict(prompt="在月亮旁边加一滴水", reference_id=second["reference_id"])
        job = details(host.tool(tid2, "edit_image", **params))
        check(job["status"] == "pending", "Missing edit confirmation")
        third = completed(recover(host, tid2, job), folder, edited)
        check(len({i["path"] for i in (first, second, third)}) == 3 and
              Path(first["path"]).read_bytes() == original, "Original overwritten")
        if postgres:
            check_synthetic_charges(stats(port), 3)
        (folder / "disconnect.flag").touch(exist_ok=False)
        lost_args = dict(prompt="测试上游完成后断开连接")
        lost = details(host.tool(tid2, "generate_image", **lost_args))
        check(lost["status"] == "pending", "Missing local task for dropped response")
        check_unknown(recover(host, tid2, lost), lost)
        check_unknown(host.tool(tid2, "generate_image", **lost_args), lost)
        before = stats(port)
        check(before["posts"] == 4 and before["lost"] == 1, "Expected one lost response without retry")
        if postgres:
            check_synthetic_charges(before, 4)
    with contextlib.closing(Session(cli, folder)) as host:
        host.connect(folder)
        restarted = host.start(a)
        check_unknown(host.tool(restarted, "get_image_task", task_id=lost["task_id"]), lost)
        check_unknown(host.tool(restarted, "generate_image", **lost_args), lost)
        check(stats(port) == before and len(new_images()) == 2, "Dropped request was retried after restart")
        print("PASS lost TCP response stays unknown across restart, no retry or remote lookup", flush=True)
        driver(folder, "disable")
        wait_for(lambda: markers_closed(folder, "host"), "Disabled launcher host did not exit")
        stopped = host.tool(restarted, "generate_image", prompt="关闭后禁止提交")
        check(stopped["isError"], "Disabled helper still active")
        check("mcp_servers.ai_whale_image" not in config.read_text(encoding="utf-8"),
              "Registration not removed")
    summary = stats(port)
    check(summary["submits"] == summary["posts"] == 4 and summary["edits"] == summary["matched_refs"] == 2
          and summary["models"] == [*MODELS, MODELS[2]] and summary["allocations"] == summary["lost"] == 1
          and summary["polls"] == summary["rejected_refs"] == 0, "Unexpected gateway counters")
    if "synthetic" not in summary:
        check(summary["link_reads"] == summary["link_settlements"] == 1, "Hosted result must settle once")
        print("PASS URL-only second edit, one local fetch, one deferred receipt, no new POST")
    print("PASS fixed and explicit models, reauthorization, continuous editing, cache and disable")
    if postgres:
        check(summary["live"] and not summary["enabled"] and summary["old_ticket_rejected"]
              and summary["replay_blocked"] and summary["claims"] == summary["posts"],
              "Expected four persistent claims, one blocked replay and an invalidated image ticket")
        driver(folder, "revoke")
        summary = stats(port)
        check(summary["revoked"] and not summary["live"] and not summary["enabled"]
              and summary["claims"] == 4 and summary["allocations"] == 1,
              "Revoking the device must disable both keys without deleting ledger entries")
        check_synthetic_charges(summary, 4)
        print("PASS synthetic PostgreSQL charges: 4 x 0.01 including lost response, 4 billing replays ignored,"
              " test balance 2.00 -> 1.96, image usage 0.04, chat usage 0.00", flush=True)
        print("PASS PostgreSQL replay blocked, image opt-out preserved chat, logout revoked both keys", flush=True)
    print("Replay counters (no real billing):", json.dumps(summary, sort_keys=True))


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--codex", required=True, type=Path)
    parser.add_argument("--go", type=Path, default=shutil.which("go"))
    parser.add_argument("--backend", type=Path, default=ROOT.parent / "sub2api-launcher-m71/backend")
    parser.add_argument("--full", action="store_true", help="Use the two local full-size M7.0 outputs")
    parser.add_argument("--postgres", action="store_true",
                        help="Use a disposable test database on 127.0.0.1:57483 with synthetic users")
    args = parser.parse_args()
    # Remove the password before any build, Codex or launcher process is
    # started. Pass it only to the dedicated, loopback-only Go test.
    pg_password = os.environ.pop("PGPASSWORD", "") if args.postgres else None
    if args.postgres and (os.environ.get("WHALE_TEST_LOOPBACK") != "1" or not pg_password.strip()):
        parser.error("--postgres requires WHALE_TEST_LOOPBACK=1 and a nonempty temporary PGPASSWORD")
    with scratch() as temp:
        folder = Path(temp).resolve()
        for directory in ("device", "codex", "project A", "project B"):
            (folder / directory).mkdir()
        for dest, stem in [("first", "sun"), ("second", "moon")]:
            path = ROOT / "docs/M7.0" / (stem + ".png")
            if args.full:
                path = ROOT / "artifacts/M7.0/thumbs" / path.name
            shutil.copyfile(path, folder / (dest + ".png"))
            print("Replay", dest, path.stat().st_size, "bytes", hashlib.sha256(path.read_bytes()).hexdigest()[:16])
        server = compile_gateway(folder, args.go.resolve(), args.backend.resolve(), postgres=args.postgres)
        with gateway(folder, server, pg_password) as port, http.server.HTTPServer(("127.0.0.1", 0), Responses) as site:
            compile_clients(folder, port, postgres=args.postgres)
            threading.Thread(target=site.serve_forever, daemon=True).start()
            try:
                exercise(args.codex.resolve(), folder, site, port, postgres=args.postgres)
            finally:
                site.shutdown()


def history_check(items, folder, expected, caption):
    raw = json.dumps(items)
    check(not any(word in raw for word in ("awdev_", "awi1_", "imgtask_", "jobs.dpapi",
                                           "/m75/first.png")), "Private data in thread")
    check(any(i.get("text") == caption and caption.startswith("![鲸鱼]") for i in items),
          "Missing final Markdown, tool status: " + (caption if caption.isidentifier() else "unknown"))
    calls = [i for i in items if i["type"] == "mcpToolCall"]
    check(len(calls) >= 2 and calls[0]["tool"] == "generate_image" and
          details(calls[0]["result"])["status"] == "pending" and
          all(i["tool"] == "get_image_task" for i in calls[1:]), "Missing local task or status query")
    info = completed(calls[-1]["result"], folder, expected)
    check(info["task_id"] == details(calls[0]["result"])["task_id"]
          and caption == "![鲸鱼](<" + info["path"] + ">)", "Unrelated task or link")
    return info


if __name__ == "__main__":
    main()
