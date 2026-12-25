# SPDX-License-Identifier: AGPL-3.0-only
"""Exercise the M7.2 Windows MCP binary through real pipes in an empty profile."""
import argparse
import json
import os
from pathlib import Path
import subprocess
import tempfile
import threading


ROOT = Path(__file__).resolve().parents[2]
BASELINE = json.loads((ROOT / "docs/M7.0/tools.json").read_text("utf-8"))
CATALOG = json.loads((ROOT / "resources/image-tools.json").read_text("utf-8"))
VERSION = "2025-11-25"
CANARY = "whale-private-test-034c"
MAX_OUT = 56 * 1024
PROMPT = "月光下的鲸鱼🐋 " + CANARY
IMAGE = "img_" + "z0" * 16
JOB = "job_" + "b2" * 16


def check(ok, label):
    if not ok:
        raise RuntimeError(label)


def encode(value):
    return json.dumps(value, ensure_ascii=False, separators=(",", ":")).encode("utf-8")


def unique_fields(pairs):
    check(len(pairs) == len(dict(pairs)), "Duplicate response field")
    return dict(pairs)


def request(seq, method, **params):
    return encode(dict(jsonrpc="2.0", id=seq, method=method, params=params))


def exercise(proc, full):
    count = 0

    def exchange(raw, seq, label, malformed=False):
        nonlocal count
        proc.stdin.write(raw + b"\n")
        proc.stdin.flush()
        line = proc.stdout.readline(MAX_OUT + 3)
        check(line.endswith(b"\n") and len(line) <= MAX_OUT, label + ": frame")
        reply = json.loads(line.decode("utf-8"), object_pairs_hook=unique_fields)
        check(CANARY not in json.dumps(reply), label + ": private input echoed")
        check(reply.get("jsonrpc") == "2.0" and "id" in reply, label + ": envelope")
        check(reply["id"] == seq or (malformed and reply["id"] is None), label + ": response ID")
        check(("result" in reply) != ("error" in reply), label + ": result/error")
        count += 1
        return reply

    def rpc(method, **params):
        seq = count + 1
        return exchange(request(seq, method, **params), seq, method)

    if full:
        check(rpc("tools/list")["error"]["code"] == -32002, "Catalog before handshake")
    init = dict(protocolVersion=VERSION if full else "unsupported", capabilities={},
                clientInfo={"name": "whale-local-test", "version": "1.0"})
    hello = rpc("initialize", **init)["result"]
    check(hello["protocolVersion"] == VERSION and "tools" in hello["capabilities"], "Handshake")
    check(hello["serverInfo"]["name"] == "ai_whale_image" and hello["serverInfo"]["version"],
          "Server identity")
    if full:
        early = rpc("tools/call", name="generate_image", arguments=dict(prompt=PROMPT))
        check(early["error"]["code"] == -32002, "Tool before initialized notification")
    proc.stdin.write(encode(dict(jsonrpc="2.0", method="notifications/initialized")) + b"\n")
    proc.stdin.write(encode(dict(jsonrpc="2.0", method="notifications/cancelled",
                                 params=dict(requestId=0))) + b"\n")
    ping = request("探针🐋", "ping")
    check(exchange(ping, "探针🐋", "ping")["result"] == {}, "Ping")
    actual = rpc("tools/list")["result"]
    check(actual == CATALOG, "Embedded tool manifest differs from the launcher")
    import copy
    compatible = copy.deepcopy(actual["tools"])
    for tool in compatible[:2]:
        prop = tool["inputSchema"]["properties"]["model"]
        check(prop["enum"] == ["gpt-image-2.6-sunburst", "gpt-image-2.6-flare", "gpt-image-2.5-sunburst",
                              "gpt-image-2.5-flare", "gpt-image-2"], "Unexpected image models")
        prop.pop("description")
        prop["enum"] = [prop["enum"][n] for n in (4, 2, 3)]
    check([(t["name"], t["inputSchema"]) for t in compatible] ==
          [(t["name"], t["inputSchema"]) for t in BASELINE["tools"]], "M7.0 tool inputs changed")
    check(actual["tools"][2]["annotations"]["openWorldHint"] is False, "Task lookup is local")
    if not full:
        return count
    check(rpc("initialize", **init)["error"]["code"] == -32600, "Repeated handshake")
    check(rpc("tools/call", name="unknown", arguments={})["error"]["code"] == -32602,
          "Unregistered tool")

    for name, arguments in [
        ("generate_image", dict(prompt=PROMPT)),
        ("generate_image", dict(prompt="🐋" * 4000, model="gpt-image-2", size="auto")),
        ("edit_image", dict(prompt=PROMPT, reference_id=IMAGE, model="gpt-image-2.5-sunburst",
                            size="1536x1024")),
        ("generate_image", dict(prompt=PROMPT, model="gpt-image-2.5-flare", size="1024x1536")),
        ("generate_image", dict(prompt=PROMPT, model="gpt-image-2.6-sunburst")),
        ("edit_image", dict(prompt=PROMPT, reference_id=IMAGE, model="gpt-image-2.6-flare")),
        ("get_image_task", dict(task_id=JOB)),
    ]:
        result = rpc("tools/call", name=name, arguments=arguments)["result"]
        check(result.get("isError") is True, name + ": unexpected success")
        content = result["content"]
        check(len(content) == 1 and content[0]["type"] == "text", name + ": unexpected content")
        info = result["structuredContent"]
        check(json.loads(content[0]["text"]) == info, name + ": inconsistent error")
        check(info["status"] == "failed" and info["code"] == "IMAGE_NOT_CONNECTED"
              and isinstance(info["message"], str) and info["message"].strip(), name + ": offline guard")

    invalid = [("generate_image", args) for args in [
        {}, [], {"prompt": False}, {"prompt": " \n\t"}, {"prompt": "🐋" * 4001},
        dict(prompt=PROMPT, model="other"), dict(prompt=PROMPT, size="9999x9999"),
        dict(prompt=PROMPT, endpoint="https://example.invalid"), dict(prompt=PROMPT, group_id=14),
        dict(prompt=PROMPT, api_key=CANARY), dict(prompt=PROMPT, output_path="../test"),
    ]]
    invalid += [("edit_image", dict(prompt=PROMPT, reference_id=ref))
                for ref in ("../bad.png", "https://example.invalid", JOB, IMAGE[:-1], IMAGE.upper())]
    invalid += [("edit_image", dict(prompt=PROMPT)), ("get_image_task", dict(task_id=IMAGE)),
                ("get_image_task", dict(task_id=JOB + "\n")), ("get_image_task", dict(task_id=JOB, n=2))]
    for i, (name, arguments) in enumerate(invalid):
        reply = rpc("tools/call", name=name, arguments=arguments)
        result = reply.get("result", {})
        check(reply.get("error", {}).get("code") == -32602 or
              (result.get("isError") is True and "IMAGE_NOT_CONNECTED" not in json.dumps(result)),
              f"{name}: invalid input {i} reached the adapter")

    check(rpc("unknown/method")["error"]["code"] == -32601, "Unknown method")
    boundary = request(99, "ping").ljust(64 * 1024, b" ") + b"\r"
    check(exchange(boundary, 99, "CRLF")["result"] == {}, "Exact frame limit")
    call = request(99, "tools/call", name="generate_image", arguments=dict(prompt=CANARY))
    for label, raw in [
        ("syntax", call[:-1]), ("invalid UTF-8", call.replace(b"private", b"\xff")),
        ("duplicate argument", call.replace(b'"prompt":', b'"prompt":"first","prompt":')),
        ("escaped duplicate", call.replace(b'"prompt":', br'"pr\u006fmpt":"first","prompt":')),
        ("duplicate method", call.replace(b'"method":', b'"method":"ping","method":')),
        ("oversized frame", call.ljust(64 * 1024 + 1, b" ")),
        ("drain oversized frame", call.ljust(128 * 1024, b" ")),
    ]:
        reply = exchange(raw, 99, label, malformed=True)
        check(reply.get("error", {}).get("code") in (-32700, -32600, -32602), label + ": not rejected")
        check(rpc("ping")["result"] == {}, label + ": pipe did not recover")
    return count


def run(helper, full):
    with tempfile.TemporaryDirectory(prefix="whale-stdio-") as tmp:
        env = {k: os.environ[k] for k in ("SystemRoot", "WINDIR", "SystemDrive") if k in os.environ}
        env.update({k: tmp for k in ("TEMP", "TMP", "USERPROFILE", "HOME", "CODEX_HOME",
                                     "LOCALAPPDATA", "APPDATA")})
        if full:
            for arguments in ([], ["provider-token"], ["stdio", CANARY]):
                invalid = subprocess.run([str(helper), *arguments], cwd=tmp, env=env, input=b"",
                                         capture_output=True, timeout=6)
                check(invalid.returncode == 2 and not invalid.stdout and not invalid.stderr,
                      "Unexpected invocation accepted or leaked input")
        with subprocess.Popen([str(helper), "stdio"], cwd=tmp, env=env, stdin=subprocess.PIPE,
                              stdout=subprocess.PIPE, stderr=subprocess.PIPE) as proc:
            deadline = threading.Timer(15, proc.kill)
            deadline.start()
            try:
                count = exercise(proc, full)
                proc.stdin.close()
                check(proc.wait(timeout=5) == 0, "Nonzero exit after EOF")
                check(not proc.stdout.read(1), "Unexpected stdout after last reply")
                check(CANARY.encode() not in proc.stderr.read(), "Private input in stderr")
                check(not any(Path(tmp).iterdir()), "Unexpected profile writes")
                return count
            finally:
                deadline.cancel()
                if proc.poll() is None:
                    proc.kill()


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--helper", type=Path, required=True)
    binary = parser.parse_args().helper.resolve(strict=True)
    total = run(binary, True) + run(binary, False)
    print(f"PASS stdio: {total} replies, 2 sessions, isolated profile")
