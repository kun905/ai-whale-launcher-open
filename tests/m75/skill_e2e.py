# SPDX-License-Identifier: AGPL-3.0-only
"""Local launcher to Codex to sub2api. Default to a completely offline dry run.
The only paid path is the separately authorized --live-pair command. Up to two
fixed requests, no retries. A new paid run requires a new unused result directory.
"""
import argparse
import contextlib
import hashlib
import http.server
import json
from pathlib import Path
import shutil
import subprocess
import sys
import threading

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
from interop import (ROOT, Session, Responses, gateway, compile_clients, compile_gateway,
                     configure, driver, check, stats, details, completed, pause, scratch, wait_for, markers_closed)
sys.path.pop(0)

MODEL = "gpt-image-2"
SIZE = "1024x1024"
PROMPTS = (
    "为 AI Whale 创作一幅正方形无字纸雕艺术海报。俯视略带侧面角度，一头圆润的深蓝色座头鲸从层层卷起的青绿色海浪中跃起，"
    "鲸鱼头朝右上方，腹部象牙白，有细密的纵向纹理，左下露出漂亮的尾鳍，鲸鳍上点缀几枚细小的金色星斑。"
    "天空为暖杏粉渐变纸，左上方有一轮清晰完整的橘红色圆形太阳。两朵手工折纸云和飞溅的白色水花。"
    "用真实多层手切厚纸、可见纸纤维、精致柔和层间投影，构成有深度的纸艺橱窗。画面饱满，边缘留呼吸感，明亮日景。"
    "只画插画，无字母、文字、品牌标记、边框或水印。",
    "严格以这张参考图为基础编辑，保持同一头鲸鱼的造型、朝向、体态、金色斑点、海浪层次和构图位置。"
    "只把日景变成夜景。把左上角的橘色圆太阳替换成同位置清晰的淡金色弯月，深靛蓝夜空中散落稀疏的金色星星，"
    "海面出现少许月光的青蓝色倒影。保持多层手切纸纤维、精巧纸雕阴影和正方形构图。不要太阳，不要文字。"
)

def bridge(folder, index, args, previous, port):
    stem = ("first", "second")[index]
    request = folder / (stem + ".request.json")
    wait_for(request.is_file, "Worker did not reach the local upstream")
    message = json.loads(request.read_text("utf-8"))
    state = stats(port)
    check(state["posts"] == state["submits"] == index + 1 and state["edits"] == index
          and state["polls"] == 0, "Unexpected requests before local handoff")
    # This test adapter has no arbitrary prompt, image, model or destination.
    check(message == dict(model=MODEL, prompt=PROMPTS[index], size=SIZE),
          "Unexpected request at local upstream boundary")
    reference = folder / "reference.png"
    if index:
        check(reference.read_bytes() == previous, "Edit source was not the generated asset")
    if args.live_pair:
        out = args.out / stem
        out.mkdir()
        prompt = out / "prompt.txt"
        prompt.write_text(PROMPTS[index], encoding="utf-8")
        skill = Path.home() / ".codex/skills/aigcwhale-imagegen/scripts/run.ps1"
        command = [args.pwsh, "-NoProfile", "-NonInteractive", "-File", skill,
                   "edit" if index else "generate", "--model", MODEL,
                   "--size", SIZE, "--prompt-file", prompt, "--out-dir", out, "--timeout", "480"]
        if index:
            command.extend(["--image", reference])
        (out / "attempted").touch(exist_ok=False)
        print("Calling personal AIGCWhale skill once:", stem, MODEL, flush=True)
        reply = subprocess.run(command, cwd=ROOT, capture_output=True, timeout=526)
        if reply.returncode:
            # The skill redacts errors; never log the transport response or child environment.
            metadata = reply.stderr.decode("utf-8", errors="replace")
            import re
            codes = re.findall(r"HTTP[ :]+[1-5]\d\d", metadata)
            raise RuntimeError(f"Skill failed {codes[:1]}; verify billing, no automatic retry")
        manifests = list(out.glob("*.json"))
        check(len(manifests) == 1, "Missing skill manifest, no retry")
        manifest = json.loads(manifests[0].read_text("utf-8"))
        check(manifest["model"] == MODEL and manifest["reference_count"] == index
              and len(manifest["images"]) == 1, "Unexpected tool response")
        item = manifest["images"][0]
        path = Path(item["path"]).resolve()
        check(path.parent == out.resolve(), "Unexpected provider output path")
        data = path.read_bytes()
        print("Skill result", item["width"], "x", item["height"], len(data), "bytes",
              hashlib.sha256(data).hexdigest()[:16], flush=True)
    else:
        data = (ROOT / "docs/M7.0" / ("moon.png" if index else "sun.png")).read_bytes()
    check(0 < len(data) <= 12*1024**2 and data.startswith(b"\x89PNG\r\n\x1a\n"), "Unexpected PNG result")
    tmp = folder / (stem + ".part")
    tmp.write_bytes(data)
    tmp.rename(folder / (stem + ".png"))
    return data


def exercise(folder, args, site, port):
    configure(folder, site, port, fixed_model=MODEL)
    outputs = []
    images = []
    captions = []
    with contextlib.closing(Session(args.codex, folder, 1250)) as host:
        host.connect(folder)
        tid = host.start(folder / "project A")
        for index, prompt in enumerate(PROMPTS):
            name = "edit_image" if index else "generate_image"
            payload = {"prompt":prompt, "size":SIZE}
            if index:
                payload["reference_id"] = outputs[0]["reference_id"]
            events = host.turn(tid, site, "accept", (name, payload), defer=True)
            calls = [event for event in events if event["type"] == "mcpToolCall"]
            check(len(calls) == 1 and calls[0]["tool"] == name and calls[0]["status"] == "completed",
                  "Did not receive a single approved job")
            job = details(calls[0]["result"])
            check(job["status"] == "pending", "Missing local task")
            print("PASS approved", name, "returned the local task before upstream completion", flush=True)
            data = bridge(folder, index, args, images[-1] if index else None, port)
            images.append(data)
            pause(job)
            events = host.turn(tid, site, "accept", ("get_image_task", {"task_id":job["task_id"]}))
            calls = [event for event in events if event["type"] == "mcpToolCall"]
            check(calls and all(i["tool"] == "get_image_task" for i in calls), "Unexpected extra submission")
            output = completed(calls[-1]["result"], folder, data)
            check(output["task_id"] == job["task_id"] and site.caption == "![鲸鱼](<" + output["path"] + ">)"
                  and any(i.get("text") == site.caption for i in events), "Display mismatch")
            outputs.append(output)
            captions.append(site.caption)
            print("PASS actual returned bytes, bounded preview and Markdown for", name, flush=True)
        check(outputs[0]["path"] != outputs[1]["path"] and
              Path(outputs[0]["path"]).read_bytes() == images[0], "Reference overwritten")
    with contextlib.closing(Session(args.codex, folder)) as host:
        host.connect(folder)
        history = host.history(tid)
        check(all(any(e.get("text") == caption for e in history) for caption in captions), "Restart lost Markdown")
        previews = [e["result"] for e in history if e["type"] == "mcpToolCall"
                    and e["tool"] == "get_image_task" and details(e["result"])["status"]=="completed"]
        check(len(previews) == 2, "Restart lost previews")
        for idx, result in enumerate(previews):
            check(completed(result, folder, images[idx]) == outputs[idx], "Restart changed tool result")
        print("PASS fresh app-server reads both images, previews and display links", flush=True)
    driver(folder, "disable")
    wait_for(lambda: markers_closed(folder, "host"), "Disabled launcher host did not exit")
    summary = stats(port)
    check(summary["allocations"] == 1 and summary["models"] == [MODEL, MODEL] and
          summary["submits"] == summary["posts"] == 2 and summary["edits"] == summary["matched_refs"] == 1 and
          summary["rejected_refs"] == summary["polls"] == summary["lost"] == 0,
          "Unexpected counters")
    print("Local gateway counters (not a billing receipt):", json.dumps(summary, sort_keys=True))


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--codex", required=True, type=Path)
    parser.add_argument("--go", type=Path, default=shutil.which("go"))
    parser.add_argument("--pwsh", type=Path, default=shutil.which("pwsh"))
    parser.add_argument("--live-pair", action="store_true", help="Two paid AIGCWhale calls, only with permission")
    parser.add_argument("--out", type=Path)
    args = parser.parse_args()
    args.codex = args.codex.resolve()
    if args.live_pair:
        check(args.out and args.out.resolve().parent == (ROOT / "artifacts/M7.5").resolve(),
              "Use a fresh child of artifacts/M7.5 for the authorized run")
        args.out = args.out.resolve()
        args.out.mkdir(exist_ok=False)
    print("Mode:", "authorized personal skill" if args.live_pair else "offline, saved images", flush=True)
    with scratch() as temp:
        folder = Path(temp).resolve()
        for name in ("codex", "device", "project A"):
            (folder / name).mkdir()
        (folder / "bridge.flag").touch()
        server = compile_gateway(folder, args.go.resolve(), ROOT.parent / "sub2api-launcher-m71/backend")
        with gateway(folder, server) as port, http.server.HTTPServer(("127.0.0.1", 0), Responses) as site:
            compile_clients(folder, port)
            threading.Thread(target=site.serve_forever, daemon=True).start()
            try:
                exercise(folder, args, site, port)
            finally:
                site.shutdown()


if __name__ == "__main__":
    main()
