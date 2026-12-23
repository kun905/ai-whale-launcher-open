// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (c) 2026 AI Whale contributors.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AIWhale {
    // Short-lived stdio only. Never bind a listener, expose an arbitrary RPC
    // bridge, forward notifications, or put server output in logs/UI.
    internal sealed partial class CodexAppServer : IDisposable {
        sealed class Error { public int code {get;set;} }
        sealed class Box<T> where T:class {
            public int? id {get;set;}
            public Error error {get;set;}
            public T result {get;set;}
        }
        sealed class Initialized { public string codexHome {get;set;} }
        internal sealed class Identity {
            public string type {get;set;}
            public string email {get;set;}
            public string planType {get;set;}
            public string workspaceName {get;set;}
        }
        internal sealed class WorkspaceRouting {
            public string chatgptAccountId {get;set;}
        }
        // These response objects exist only during a local RPC. Never attach
        // them to UI state or preferences.
        internal sealed class AccountRead {
            Identity identity;
            internal bool hasAccount;
            public Identity account {
                get{return identity;}
                set{identity=value;hasAccount=true;}
            }
            public string userId {get;set;}
            public WorkspaceRouting workspaceRouting {get;set;}
            internal string Route {
                get{return workspaceRouting==null?null:workspaceRouting.chatgptAccountId;}
            }
        }
        internal sealed class Conversation {
            public string id {get;set;}
            public string name {get;set;}
            public string modelProvider {get;set;}
            public string path {get;set;}
            public string preview {get;set;}
            public string projectId {get;set;}
            public string cwd {get;set;}
            public long updatedAt {get;set;}
        }
        sealed class DialogRead { public Conversation thread {get;set;} }
        sealed class LocalList {
            public Conversation[] data {get;set;}
            public string nextCursor {get;set;}
        }
        sealed class EmptyResponse {}
        sealed class LayerName { public string type {get;set;} }
        sealed class Layer {
            public LayerName name {get;set;}
            public string version {get;set;}
        }
        sealed class Layers { public Layer[] layers {get;set;} }
        sealed class ConfigWrite {
            public string status {get;set;}
            public string filePath {get;set;}
        }
        readonly Process process;
        readonly CancellationToken cancellation;
        readonly string home;
        int sequence;
        internal CodexAppServer(string cli,string home,CancellationToken cancellation,bool projects=false)
            :this(cli,home,cancellation,projects,false){}
        private CodexAppServer(string cli,string home,CancellationToken cancellation,bool projects,bool offlineIndex,bool official=false) {
            this.cancellation=cancellation;
            this.home=Path.GetFullPath(home).TrimEnd('\\');
            cancellation.ThrowIfCancellationRequested();
            // Query official login state independently of the currently
            // applied model route. This override exists only in the child.
            var args="app-server --listen stdio://"+(official?" -c model_provider=openai":"");
            var info=StoreApp.Isolated(cli,args,this.home);
            if(offlineIndex)RestrictIndexer(info,this.home);
            info.CreateNoWindow=true;
            info.RedirectStandardInput=info.RedirectStandardOutput=info.RedirectStandardError=true;
            info.StandardOutputEncoding=info.StandardErrorEncoding=Encoding.UTF8;
            info.EnvironmentVariables["GIT_TERMINAL_PROMPT"]="0";
            process=Process.Start(info);
            if(process==null)throw Unavailable();
            try {
                SwitchProcesses.Track(process,cli);
                process.BeginErrorReadLine();
                var init=Call<Initialized>("initialize",new {clientInfo=new {name="ai_whale_launcher",title="AI Whale",version=Build.Version},
                    capabilities=new {experimentalApi=projects}});
                if(String.IsNullOrEmpty(init.codexHome) || !SamePath(init.codexHome,this.home))
                    throw new Notice("Codex 使用的目录和当前账号不一致，已停止操作。");
                Write(new {method="initialized",@params=new {}});
            }catch{Dispose();throw;}
        }
        static string NormalPath(string path){
            // A thread resumed on Windows may be indexed with the standard
            // extended-length prefix even if it was created with a DOS path.
            if(path.StartsWith(@"\\?\",StringComparison.Ordinal) && path.Length>=7 &&
                Char.IsLetter(path[4]) && path[5]==':' && path[6]=='\\')path=path.Substring(4);
            return Path.GetFullPath(path).TrimEnd('\\');
        }
        static bool SamePath(string a,string b){
            return String.Equals(NormalPath(a),NormalPath(b),StringComparison.OrdinalIgnoreCase);
        }
        static Notice Unavailable(){
            return new Notice("当前版本的 Codex 无法完成此操作，请更新桌面端，再试一次。");
        }
        void Write(object message){
            var bytes=IO.Utf8.GetBytes(IO.Serialize(message)+"\n");
            var pipe=process.StandardInput.BaseStream;
            pipe.Write(bytes,0,bytes.Length);pipe.Flush();
        }
        T Call<T>(string method,object args,int timeout=9500,bool metadataOnly=false,bool optionalMethod=false) where T:class{
            cancellation.ThrowIfCancellationRequested();
            var id=++sequence;
            Write(new {id,method,@params=args});
            var elapsed=Stopwatch.StartNew();
            for(int n=0;n<128;n++){
                var line=process.StandardOutput.ReadLineAsync();
                while(!line.Wait(100,cancellation)){
                    if(elapsed.ElapsedMilliseconds>timeout)throw Unavailable();
                }
                if(line.Result==null || line.Result.Length>(metadataOnly?8:1)*1024*1024)throw Unavailable();
                var msg=metadataOnly?Newtonsoft.Json.JsonConvert.DeserializeObject<Box<T>>(line.Result):
                    IO.Parse<Box<T>>(line.Result);
                if(msg==null || msg.id!=id)continue;
                // Only JSON-RPC Method not found indicates an older client.
                // Timeout, a malformed response or access denied is unresolved.
                if(optionalMethod && msg.error!=null && msg.error.code==-32601)return null;
                if(msg.error!=null || msg.result==null)throw Unavailable();
                return msg.result;
            }
            throw Unavailable();
        }
        internal AccountRead ReadIdentity(){
            var data=Call<AccountRead>("account/read",new {refreshToken=false});
            // Only an explicit null confirms logout. Missing or truncated
            // account data must not trigger a new login.
            if(!data.hasAccount || data.account!=null && String.IsNullOrWhiteSpace(data.account.type))throw Unavailable();
            return data;
        }
        internal OfficialSummary ReadAccount(){
            var data=ReadIdentity().account;
            if(data==null || data.type!="chatgpt")return null;
            return OfficialSummary.From(data.email,data.planType,data.workspaceName);
        }
        // Use the official local store to refresh the active profile's index.
        // Do not resume a live thread, invoke tools, or start a turn.
        internal static bool MatchesFile(Conversation thread,string expected){
            return !String.IsNullOrEmpty(thread.path) &&
                (SamePath(thread.path,expected) || (expected.EndsWith(".jsonl.zst",StringComparison.Ordinal) &&
                 SamePath(thread.path+".zst",expected) && !File.Exists(thread.path)));
        }
        internal Conversation IndexHistory(string id,string expected,string provider){
            var thread=Call<DialogRead>("thread/read",new {threadId=id,includeTurns=false}).thread;
            // The CLI exposes the logical .jsonl name of compressed rollouts.
            if(thread==null || thread.id!=id || thread.modelProvider!=provider || !MatchesFile(thread,expected))
                throw new Notice("Codex 返回的会话目录或当前通道与预期不符，已保留原记录。");
            return thread;
        }
        internal void SetHistoryName(string id,string name){
            Call<EmptyResponse>("thread/name/set",new {threadId=id,name});
        }
        internal IEnumerable<Conversation> LocalHistory(string provider){
            string cursor=null;
            // No account or service credentials leave this profile. This
            // on-demand view uses the native local history list, never a
            // remote endpoint. The native app decides if a link can open.
            var cursors=new HashSet<string>();
            for(int i=0;i<100;i++){
                var page=Call<LocalList>("thread/list",new {
                    limit=20,archived=false,sortKey="updated_at",modelProviders=new[]{provider},useStateDbOnly=true,cursor
                });
                if(page.data==null)throw Unavailable();
                foreach(var thread in page.data)if(thread!=null && thread.modelProvider==provider)yield return thread;
                cursor=page.nextCursor;
                if(String.IsNullOrEmpty(cursor) || !cursors.Add(cursor))yield break;
            }
        }
        internal HashSet<string> FilteredHistory(string[] ids,bool archived){
            // Compare public list results. Never alter an account filter,
            // creator identity or account-owned renderer preferences.
            if(ids.Length==0 || ids.Length>32)throw new ArgumentException();
            var all=Call<LocalList>("thread/list",new {includedThreadIds=ids,limit=32,archived,useStateDbOnly=true,
                currentAccountOnly=false});
            var own=Call<LocalList>("thread/list",new {includedThreadIds=ids,limit=32,archived,useStateDbOnly=true,
                currentAccountOnly=true});
            var result=new HashSet<string>();
            if(all.data==null || own.data==null)throw Unavailable();
            foreach(var item in all.data)result.Add(item.id);
            foreach(var item in own.data)result.Remove(item.id);
            return result;
        }
        internal void ArchiveHistory(string id,bool archived){
            if(archived)Call<EmptyResponse>("thread/archive",new {threadId=id});
            else Call<DialogRead>("thread/unarchive",new {threadId=id});
        }
        internal string UserVersion(){
            var result=Call<Layers>("config/read",new {includeLayers=true});
            foreach(var layer in result.layers??new Layer[0]){
                if(layer!=null && layer.name!=null && layer.name.type=="user" && !String.IsNullOrEmpty(layer.version))
                    return layer.version;
            }
            throw Unavailable();
        }
        internal void SetLocale(string value,string version){
            var result=Call<ConfigWrite>("config/value/write",new {
                keyPath="desktop.localeOverride",value,mergeStrategy="replace",expectedVersion=version
            });
            if(result.status!="ok" || String.IsNullOrEmpty(result.filePath) || !SamePath(result.filePath,Path.Combine(home,"config.toml")))
                throw new Notice("Codex 没有确认语言设置，请检查当前账号的语言。");
        }
        public void Dispose(){
            try{process.StandardInput.Close();}catch{}
            try{
                if(!process.WaitForExit(1300)){process.Kill();process.WaitForExit(1000);}
            }catch{}
            SwitchProcesses.Forget(process);
            process.Dispose();
        }
    }
}
