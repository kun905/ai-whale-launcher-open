# SPDX-License-Identifier: AGPL-3.0-only
"""Exercise the .NET worker against a matching local Sub2API checkout, no paid model or database."""
import http.client
import json
from pathlib import Path
import re
import subprocess
import sys
import tempfile

from codex_interop import HERE, ID, SESSION, check, compile_offline


def exercise(folder, project, port):
    worker = compile_offline(folder, port)
    (folder / "mock-confirm.txt").write_text("yes", "ascii")
    media = folder / "fixture.mp4"
    subprocess.run(["ffmpeg", "-nostdin", "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i",
                    "color=black:s=64x64:d=0.2", "-an", "-c:v", "mpeg4", str(media)], check=True)

    def enable(value):
        con = http.client.HTTPConnection("127.0.0.1", port, timeout=10)
        try:
            con.request("POST", "/api/v1/launcher/video", json.dumps({"enabled": value}),
                        {"Authorization": SESSION, "Content-Type": "application/json"})
            res = con.getresponse()
            check(res.status == 200 and json.loads(res.read())["data"]["enabled"] is value, "invalid grant")
        finally:
            con.close()

    def invoke(name, **kwargs):
        # A new helper process for each call exercises cold-start recovery.
        with subprocess.Popen([worker, "stdio"], cwd=project, stdin=subprocess.PIPE, stdout=subprocess.PIPE) as proc:
            def send(n, method, **params):
                payload = dict(jsonrpc="2.0", id=n, method=method, params=params)
                proc.stdin.write(json.dumps(payload, ensure_ascii=False).encode() + b"\n")
                proc.stdin.flush()
                line = proc.stdout.readline().decode()
                check(not any(secret in line for secret in ["awdev_", "awv1_", "hidden=fixture"]), "data leak")
                return json.loads(line)["result"]

            try:
                send(1, "initialize", protocolVersion="2025-06-18")
                result = send(2, "tools/call", name=name, arguments=kwargs)
                text = result["content"][0]["text"]
                check(not result.get("isError"), "worker error: " + text[:140])
                return json.loads(text)
            finally:
                proc.stdin.close()
                proc.wait(timeout=10)

    enable(True)
    check(invoke("estimate_video")["hold_balance"] == 2.10, "wrong hold")
    prompt = "海边，镜头平移。海风吹过纸牌上的 A&B。\n落日映照着 <小船>。"
    job = invoke("create_video", prompt=prompt)
    check(job["status"] == "confirming" and not job["task_id"], "lost receipt not persisted")
    (folder / "mock-confirm.txt").write_text("no", "ascii")
    again = invoke("create_video", prompt=prompt)
    check(again["request_id"] == job["request_id"], "repeat created another request")
    enable(False)
    restored = invoke("get_video_task", task_id=job["request_id"])
    check(restored["task_id"] == ID and restored["status"] == "saved" and restored["cost_balance"] == 1.71,
          "reconciliation failed after opting out")
    check(Path(restored["local_file"]).read_bytes() == media.read_bytes(), "media mismatch")
    check(len(invoke("list_video_tasks")["tasks"]) == 1, "unexpected task count")


def main():
    backend = Path(sys.argv[1]).resolve(strict=True)
    check((backend / "internal/handler/whale_launcher_video_test.go").is_file(), "matching video backend required")
    with tempfile.TemporaryDirectory(prefix="whale_video_wire_") as root:
        root = Path(root).resolve()
        folder, project = root / "offline", root / "project A"
        project.mkdir()
        folder.mkdir()
        overlay = root / "overlay.json"
        dest = backend / "internal/handler/launcher_local_wire_test.go"
        check(not dest.exists(), "overlay target already exists")
        overlay.write_text(json.dumps({"Replace": {str(dest): str(HERE / "transport_test.go")}}), "ascii")
        server = root / "wire.exe"
        subprocess.run(["go", "test", "-c", "-mod=readonly", "-tags=unit", "-overlay", str(overlay),
                        "-o", str(server), "./internal/handler"], cwd=backend, check=True, timeout=240)
        with subprocess.Popen([server, "-test.run=^TestLauncherVideoWire$", "-test.timeout=90s"], cwd=root,
                              stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT) as proc:
            try:
                match = re.fullmatch(rb"READY http://127\.0\.0\.1:(\d+)", proc.stdout.readline().strip())
                check(match is not None, "isolated backend failed to start")
                exercise(folder, project, int(match.group(1)))
                response, _ = proc.communicate(b"done\n", timeout=15)
                check(proc.returncode == 0 and b"PASS" in response, "wire test failed")
            finally:
                if proc.poll() is None:
                    proc.kill()
                    proc.wait(timeout=10)
    print("PASS .NET MCP / Go server: estimate, exact-body permit, lost response, cold starts, "
          "no second POST, read-only lookup after opt-out, MP4 and settled charge")


if __name__ == "__main__":
    main()
