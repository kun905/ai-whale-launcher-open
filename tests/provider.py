"""Run the official packaged Codex CLI against an empty, disposable local provider."""
import http.server, json, os, subprocess, pathlib, sys, tempfile, threading, re, time

class LocalGateway(http.server.BaseHTTPRequestHandler):
    def log_message(self,*args): pass
    def do_POST(self):
        if self.path != "/v1/responses" or self.headers.get("Authorization") != "Bearer whale-local-test":
            self.send_error(403)
            return
        self.rfile.read(int(self.headers.get("Content-Length",0)))
        self.server.received=True
        self.send_response(200)
        self.send_header("Content-Type","text/event-stream")
        self.send_header("Cache-Control","no-cache")
        self.end_headers()
        item=dict(type="message",id="msg_1",role="assistant",content=[dict(type="output_text",text="WHALE_LOCAL_OK",annotations=[])],status='completed')
        res=dict(id="resp_1",object="response",model="gpt-5.4",created_at=int(time.time()),status="completed",output=[item],usage=dict(input_tokens=1,output_tokens=1,total_tokens=2))
        for seq,evt in enumerate([dict(type="response.created",response={**res,"output":[],"status":"in_progress"}),
            dict(type="response.output_item.added",output_index=0,item={**item,"content":[],"status":"in_progress"}),
            dict(type="response.output_text.delta",output_index=0,item_id="msg_1",content_index=0,delta="WHALE_LOCAL_OK"),
            dict(type="response.output_item.done",output_index=0,item=item),
            dict(type="response.completed",response=res)]):
            evt['sequence_number']=seq
            self.wfile.write(("event: "+evt['type']+"\ndata: "+json.dumps(evt)+"\n\n").encode())
            self.wfile.flush()

with tempfile.TemporaryDirectory(prefix="AIWhale-CLI-") as root:
    p=pathlib.Path(root)
    subprocess.run([pathlib.Path('build/app/Suite.exe').resolve(),'fixture',p],check=True,stdout=subprocess.PIPE)
    stub=p/'Stub.cs'
    stub.write_text('class Stub { static int Main(string[] args) { if(args.Length!=1||args[0]!="provider-token")return 1;System.Console.WriteLine("whale-local-test");return 0; } }')
    subprocess.run([os.environ["WINDIR"]+r'\Microsoft.NET\Framework64\v4.0.30319\csc.exe',"/nologo",stub],cwd=p,check=True)
    with http.server.ThreadingHTTPServer(('127.0.0.1',0),LocalGateway) as server:
        server.received=False
        threading.Thread(target=server.serve_forever,daemon=True).start()
        text=(p/'generated.toml').read_text(encoding='utf-8')
        text=text.replace("https://sub.aigcwhale.top/v1","http://127.0.0.1:%d/v1"%server.server_port)
        text=re.sub(r'^command = .*$',lambda m:"command = '"+str(p/'Stub.exe')+"'",text,flags=re.M)
        assert 'sub.aigcwhale.top' not in text and "Stub.exe" in text
        (p/'config.toml').write_text(text,encoding='utf-8')
        env={k:v for k,v in os.environ.items() if not k.upper().startswith(('CODEX','OPENAI','AIGCWHALE','ANTHROPIC'))}
        env.update(CODEX_HOME=str(p),NO_PROXY='127.0.0.1,localhost',HTTPS_PROXY='http://127.0.0.1:1',HTTP_PROXY='http://127.0.0.1:1')
        result=subprocess.run([sys.argv[1],'exec','--skip-git-repo-check','--ephemeral','-s','read-only','-o',str(p/'out.txt'),'Reply with WHALE_LOCAL_OK.'],cwd=p,capture_output=True,env=env,timeout=50)
        server.shutdown()
        print("Local provider received signed-in request:",server.received,"CLI exit:",result.returncode)
        if result.returncode or not server.received:
            for line in result.stderr.decode(errors='replace').splitlines()[-10:]:
                if len(line)<280 and not re.search(r'(?i)auth|token|bearer|key=|password',line):print(line)
        assert server.received and result.returncode==0 and 'WHALE_LOCAL_OK' in (p/'out.txt').read_text(encoding='utf-8')
        print("PASS Windows Codex core, custom provider, command helper, HTTP Responses and streamed output")
