# SPDX-License-Identifier: AGPL-3.0-only
"""Offline stdio MCP test double. No HTTP, credentials, provider calls or arbitrary input paths."""
import base64
import json
import re
import sys
import uuid
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
CATALOG = json.loads((ROOT / "docs/M7.0/tools.json").read_text("utf-8"))
TOOLS = {tool["name"]: tool["inputSchema"] for tool in CATALOG["tools"]}


def validate(name, args):
    schema = TOOLS.get(name)
    if not schema or not isinstance(args, dict):
        return False
    if not set(schema["required"]) <= args.keys() <= schema["properties"].keys():
        return False
    for field, value in args.items():
        prop = schema["properties"][field]
        if not isinstance(value, str) or not value.strip() or len(value) > prop.get("maxLength", 4000):
            return False
        if "enum" in prop and value not in prop["enum"]:
            return False
        if "pattern" in prop and not re.fullmatch(prop["pattern"], value):
            return False
    return True


def reply(details, png=None):
    content = [{"type": "text", "text": json.dumps(details, ensure_ascii=False)}]
    if png:
        content.append({"type": "image", "mimeType": "image/png",
                        "data": base64.b64encode(png).decode("ascii")})
    return {"structuredContent": details, "content": content, "isError": details["status"] == "failed"}


class Fixture:
    """Replay one supplied pair of images. An edit returns pending until queried."""
    def __init__(self, folder):
        self.folder = folder
        self.tasks = {}
        self.references = set()

    def call(self, name, args):
        if not validate(name, args):
            return reply(dict(status="failed", code="invalid_arguments"))
        if name == "get_image_task":
            task_id = args["task_id"]
            if task_id not in self.tasks:
                return reply(dict(status="failed", code="task_unavailable"))
        else:
            if name == "edit_image" and args["reference_id"] not in self.references:
                return reply(dict(status="failed", code="reference_unavailable"))
            task_id = "job_" + uuid.uuid4().hex
            image_id = "img_" + uuid.uuid4().hex
            self.tasks[task_id] = (name, image_id)
            if name == "edit_image":
                return reply(dict(status="pending", task_id=task_id, retry_after_seconds=1))
        operation, image_id = self.tasks[task_id]
        source = "original.png" if operation == "generate_image" else "edited.png"
        png = (self.folder / source).read_bytes()
        path = self.folder / (image_id + ".png")
        if image_id not in self.references:
            with path.open("xb") as output:
                output.write(png)
            self.references.add(image_id)
        preview = (self.folder / (source + ".preview")).read_bytes()
        return reply(dict(status="completed", task_id=task_id, reference_id=image_id,
                          path=path.as_posix()), preview)


def serve(folder):
    fixture = Fixture(folder)
    for raw in sys.stdin.buffer:
        msg = json.loads(raw)
        if "id" not in msg:
            continue
        method = msg["method"]
        params = msg.get("params", {})
        out = dict(jsonrpc="2.0", id=msg["id"])
        if method == "initialize":
            versions = ("2024-11-05", "2025-03-26", "2025-06-18", "2025-11-25")
            version = params.get("protocolVersion")
            out["result"] = dict(protocolVersion=version if version in versions else versions[-1],
                                 capabilities={"tools": {}},
                                 serverInfo=dict(name="ai_whale_image_fixture", version="0.0.1"))
        elif method == "ping":
            out["result"] = {}
        elif method == "tools/list":
            out["result"] = CATALOG
        elif method == "tools/call":
            out["result"] = fixture.call(params.get("name"), params.get("arguments"))
        else:
            out["error"] = dict(code=-32601, message="Method not found")
        print(json.dumps(out, ensure_ascii=True), flush=True)


if __name__ == "__main__":
    serve(Path(sys.argv[1]).resolve())
