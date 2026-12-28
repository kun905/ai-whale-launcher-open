# SPDX-License-Identifier: AGPL-3.0-only
"""Isolated Codex, local model and video APIs. No user account or upstream request."""
import hashlib
import http.server
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import threading
import time

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path.insert(0, str(HERE.parent / "m70"))
import probe
from probe import check
sys.path.pop(0)
SERVER = "ai_whale_video"
TOOLS = {"estimate_video", "create_video", "list_video_tasks", "get_video_task"}
PROMPT = "离线测试，湖面泛起涟漪。"
ID = "rhv_052f532a-6288-42a4-8ebc-811f2fdc3bc4"
TASKS = "/api/v3/contents/generations/tasks"
SESSION = "Bearer awdev_" + "e"*64
SUBMIT = "awv1_7:" + "a"*43 + ".1999999999." + "b"*43
READ = "awv1_7:" + "c"*43 + ".1999999999." + "d"*43


class Offline(probe.Gateway):
    def reply_json(self, data):
        msg = json.dumps(data).encode()
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(msg)))
        self.end_headers()
        self.wfile.write(msg)

    def do_GET(self):
        s = self.server
        if self.path != TASKS + "/" + ID or self.headers.get("Authorization") != "Bearer " + READ:
            self.send_error(403)
            return
        s.queries += 1
        self.reply_json(dict(id=ID, status="succeeded", **s.task, usage=dict(cost_balance=1.71),
                             content=dict(video_url="https://fixture.invalid/only.mp4?hidden=fixture")))

    def do_POST(self):
        s = self.server
        body = self.rfile.read(int(self.headers["Content-Length"]))
        auth = self.headers.get("Authorization")
        key = self.headers.get("Idempotency-Key", "")
        data = json.loads(body)
        if self.path == "/api/v1/launcher/video-quote" and auth == SESSION:
            check(re.fullmatch("[a-f0-9]{32}", key), "wrong request id")
            check(set(data) == {"model","resolution","duration","ratio","generate_audio","request_sha256"}, "unexpected quote arguments")
            s.quoted[key] = data.pop("request_sha256")
            response = dict(**data, device_id=7, group_id=33, balance=9, hold_balance=2.10)
            if s.quoted[key]:
                response["token"] = SUBMIT
            self.reply_json(dict(code=0, data=response))
        elif self.path == TASKS and auth == "Bearer " + SUBMIT:
            check(s.quoted.get(key) == hashlib.sha256(body).hexdigest() and data["content"] == [dict(type="text",text=PROMPT)],
                  "mismatched approval")
            s.creates += 1
            s.task = {k: data[k] for k in ("model","resolution","duration")}
            self.reply_json(dict(id=ID,status="running",**s.task,hold_balance=2.10))
        elif self.path == "/api/v1/launcher/video-token" and auth == SESSION:
            self.reply_json(dict(code=0, data=dict(token=READ)))
        elif self.path == "/v1/responses" and auth == "Bearer " + probe.TEST_KEY:
            self.model(data)
        else:
            self.send_error(403)

    def model(self, data):
        s = self.server
        s.requests += 1
        if s.requests == 1:
            s.visible = any(t.get("name") == "mcp__" + SERVER and {f["name"] for f in t.get("tools", [])} == TOOLS
                            for t in data["tools"])
            item = dict(type="function_call",id="fc_fixture",call_id="call_fixture",namespace="mcp__"+SERVER,
                        name="create_video",arguments=json.dumps(dict(prompt=PROMPT),ensure_ascii=False),status="completed")
        else:
            check(s.requests == 2, "unexpected repeat model request")
            output = next(i for i in data["input"] if i.get("type") == "function_call_output" and
                          i.get("call_id") == "call_fixture")
            text = json.dumps(output,ensure_ascii=False)
            check(all(secret not in text for secret in ("awdev_", "awv1_", "video_url", "signature=", "hidden=fixture")),
                  "private field crossed tool boundary")
            s.markdown = "Receipt " + ID if ID in text else "No receipt"
            item = dict(type="message",id="msg_fixture",role="assistant",status="completed",
                        content=[dict(type="output_text",text=s.markdown,annotations=[])])
        self.respond(item)


def compile_offline(folder, port):
    # Only ephemeral copies use this test origin. The packaged program contains no override.
    files = []
    for name in ["Build", "Common", "VideoMcp", "VideoGrant", "VideoApi", "VideoJobs", "VideoDownload"]:
        src = (ROOT / "src" / (name + ".cs")).read_text("utf-8-sig")
        for before, after in [
            ('const string Site="https://sub.aigcwhale.top"', 'const string Site="http://127.0.0.1:%d"' % port),
            ("VideoDownload.Fetch(url,output)", "OfflineWorker.FileFixture(url,output)"),
            ("outputRoot??VideoDownload.OutputRoot()", 'outputRoot??IO.Data("test-videos")'),
        ]:
            src = src.replace(before, after)
        target = folder / (name+".cs")
        target.write_text(src,"utf-8")
        files.append(target)
    csc = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    setup = folder / "offline.exe"
    (folder / "isolated-fixture-only").touch()
    subprocess.run([csc,"/nologo","/codepage:65001","/platform:x64","/r:System.Security.dll",
                    "/r:System.Windows.Forms.dll","/r:System.Web.Extensions.dll","/main:AIWhale.OfflineWorker",
                    "/out:"+str(setup),HERE/"OfflineWorker.cs",*files],cwd=folder,check=True)
    subprocess.run([setup,"init"],cwd=folder,check=True)
    return next(folder.glob("VideoMcp/*/WhaleVideoMcp.exe"))


def run(cli, folder, gateway, worker, phase):
    gateway.requests=0
    gateway.markdown=None
    gateway.visible=False
    extra = f'''
[mcp_servers.ai_whale_video]
command = {json.dumps(str(worker))}
args = ["stdio"]
tool_timeout_sec = 210
'''
    image_helper=(ROOT/"native/target/release/WhaleImageMcp.exe").resolve(strict=True)
    client=probe.Codex(cli,folder,gateway.server_port,extra,SERVER,image_helper)
    project=folder.parent/"project A"
    client.asked=False
    client.decision="decline" if phase=="decline" else "accept"
    try:
        setup=client.call("initialize",clientInfo=dict(name="whale_video_qa",title="Offline video test",version="0.1"),
                          capabilities=dict(experimentalApi=True))
        check(Path(setup["codexHome"]).resolve()==folder,"not isolated")
        client.send(dict(method="initialized",params={}))
        tid=client.call("thread/start",cwd=str(project),modelProvider="whale1",model="gpt-5.4",sandbox="read-only",
                        approvalPolicy="on-request",ephemeral=True)["thread"]["id"]
        inventory=client.call("mcpServerStatus/list",threadId=tid)["data"]
        tools={s['name']:set(s.get('tools',{})) for s in inventory}
        check(tools.get(SERVER)==TOOLS and "generate_image" in tools.get(probe.SERVER,set()),"discovery failed")
        print("PASS dual MCP discovery",phase,flush=True)

        def invoke(name, **args):
            out=client.call("mcpServer/tool/call",threadId=tid,server=SERVER,tool=name,arguments=args)
            msg=out["content"][0]["text"]
            check(all(s not in msg for s in ["awdev_","awv1_","hidden=fixture"]),"secret in response")
            return msg if out.get("isError") else json.loads(msg)

        if phase=="bundled":
            check("VIDEO_NOT_CONNECTED" in invoke("estimate_video"),"uninstalled or unpaired helper must stay inactive")
            check(not gateway.quoted and gateway.creates==0,"initialization contacted a provider")
            print("PASS production helper isolated, no credential read or provider call",flush=True)
            return
        if phase=="resume":
            jobs=invoke("list_video_tasks")["tasks"]
            check(len(jobs)==1 and jobs[0]["task_id"]==ID,"persisted task missing")
            item=invoke("get_video_task",task_id=jobs[0]["request_id"])
            check(item["status"]=="saved" and item["cost_balance"]==1.71,"recovery failed")
            path=Path(item["local_file"])
            check(path.parent==project/"videos" and path.read_bytes()==(folder/"fixture.mp4").read_bytes(),
                  "download incomplete")
            check("VIDEO_TASK_NOT_FOUND" in invoke("get_video_task",task_id="a"*32),"foreign id accepted")
            check(gateway.requests==0 and gateway.creates==1 and gateway.queries==1,"recovery triggered a duplicate")
            tid=client.call("thread/start",cwd=str(folder.parent/"project B"),modelProvider="whale1",model="gpt-5.4",
                            sandbox="read-only",approvalPolicy="on-request",ephemeral=True)["thread"]["id"]
            client.call("mcpServerStatus/list",threadId=tid)
            check(invoke("list_video_tasks")["tasks"]==[] and "VIDEO_TASK_NOT_FOUND" in invoke("get_video_task",task_id=ID),
                  "another project received the video result")
            print("PASS fresh app-server, journal, read-only receipt lookup, exact MP4, project isolation, no repeat order",flush=True)
            return
        if phase=="decline":
            quote=invoke("estimate_video")
            check(quote["hold_balance"]==2.10 and "token" not in quote,"wrong estimate")
            check(invoke("list_video_tasks")["tasks"]==[] and gateway.creates==0,"estimate created task")
            print("PASS quote without order",flush=True)
        (folder/"mock-confirm.txt").write_text("yes" if phase=="accept" else "no","ascii")
        client.events.clear()
        client.call("turn/start",threadId=tid,input=[dict(type="text",text=PROMPT,text_elements=[])])
        while not any(e["method"]=="turn/completed" for e in client.events):
            client.receive()
        items=[e["params"]["item"] for e in client.events if e["method"]=="item/completed"]
        calls=[i for i in items if i["type"]=="mcpToolCall"]
        check(gateway.visible and client.asked and len(calls)==1,"model dispatch was not exercised")
        if phase!="accept":
            check(gateway.creates==0 and invoke("list_video_tasks")["tasks"]==[],"cancellation sent a paid request")
            print("PASS denied by", "Codex approval" if phase=="decline" else "native consent fixture",flush=True)
        else:
            check(calls[0]["status"]=="completed" and gateway.creates==1 and gateway.requests==2 and
                  gateway.markdown=="Receipt "+ID and any(i.get("text")==gateway.markdown for i in items),
                  "receipt did not return to model")
            print("PASS approved scripted model > video MCP > mocked task > model, exactly one order",flush=True)
    finally:
        client.close()


def main():
    cli=Path(sys.argv[1]).resolve(strict=True)
    bundled=(ROOT/"build/WhaleVideoMcp.exe").resolve(strict=True)
    with tempfile.TemporaryDirectory(prefix="whale_video_codex_") as root:
        folder=Path(root).resolve()/"offline"
        folder.mkdir()
        (folder.parent/"project A").mkdir()
        (folder.parent/"project B").mkdir()
        # Silent, single-colour container used solely to test the MP4 transfer.
        subprocess.run(["ffmpeg","-nostdin","-hide_banner","-loglevel","error","-f","lavfi","-i",
                        "color=black:s=64x64:d=0.2","-an","-c:v","mpeg4",str(folder/"fixture.mp4")],check=True)
        with http.server.ThreadingHTTPServer(("127.0.0.1",0),Offline) as gateway:
            gateway.quoted={}
            gateway.creates=gateway.queries=0
            threading.Thread(target=gateway.serve_forever,daemon=True).start()
            try:
                worker=compile_offline(folder,gateway.server_port)
                for phase in ("bundled","decline","cancel","accept","resume"):
                    run(cli,folder,gateway,bundled if phase=="bundled" else worker,phase)
            finally:
                gateway.shutdown()
                time.sleep(2)


if __name__=="__main__":
    main()
