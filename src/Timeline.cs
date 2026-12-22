// SPDX-License-Identifier: AGPL-3.0-only
// AI Whale contributors, 2026-12-19.
// A metadata read alone leaves paginated chats with only the first preview.
// Hydrate copies offline and never run a resume against the user's profile.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace AIWhale {
    internal sealed partial class CodexAppServer {
        internal void InitializeTurnStore(string id){
            if(!HistorySync.ValidId(id))throw new InvalidDataException();
            // The official binary creates/migrates its own empty history schema.
            Call<EmptyResponse>("thread/turns/list",new {threadId=id,limit=1,itemsView="notLoaded",deferImages=true},30000,true);
        }
        static void RestrictIndexer(ProcessStartInfo info,string directory){
            TimelineWorkspace.CheckRoot(directory);
            info.WorkingDirectory=directory;
            info.EnvironmentVariables.Clear();
            foreach(var name in new[]{"SystemRoot","WINDIR","SystemDrive","COMSPEC","PATHEXT","ProgramFiles","ProgramFiles(x86)","ProgramData"}){
                string value=Environment.GetEnvironmentVariable(name);
                if(!String.IsNullOrEmpty(value))info.EnvironmentVariables[name]=value;
            }
            info.EnvironmentVariables["PATH"]=Environment.SystemDirectory;
            foreach(var name in new[]{"CODEX_HOME","USERPROFILE","HOME","APPDATA","LOCALAPPDATA","TEMP","TMP"})
                info.EnvironmentVariables[name]=directory;
            foreach(var name in new[]{"HTTPS_PROXY","HTTP_PROXY","ALL_PROXY"})
                info.EnvironmentVariables[name]="http://127.0.0.1:1";
            info.EnvironmentVariables["GIT_CONFIG_NOSYSTEM"]="1";
        }
        // Private entry point: do not expose this method on the ordinary
        // account RPC client. No API key, user config, queue, hooks or tools.
        internal static void HydrateCopies(string cli,TimelineWorkspace workspace,IEnumerable<HistoryFile> files,
                                           string provider,CancellationToken token,Action<HistoryFile> ready){
            string folder=workspace.Root;
            using(var sandbox=new CodexAppServer(cli,folder,token,true,true)){
                foreach(var file in files){
                    token.ThrowIfCancellationRequested();
                    string path=workspace.PathFor(file);
                    try{
                        var result=sandbox.Call<DialogRead>("thread/resume",new {
                            threadId=file.Id,excludeTurns=true,cwd=folder,modelProvider=provider,
                            sandbox="read-only",approvalPolicy="never",useSearchMcp=false
                        },90000,true).thread;
                        if(result==null || result.id!=file.Id || !MatchesFile(result,path) || result.modelProvider!=provider)
                            throw new InvalidDataException();
                        sandbox.Call<EmptyResponse>("thread/unsubscribe",new {threadId=file.Id},10000,true);
                        ready(file);
                    }catch(OperationCanceledException){throw;}
                    catch(Exception){/* Another file can still be recovered. */}
                }
            }
        }
    }

    internal sealed class TimelineWorkspace : IDisposable {
        internal readonly string Root;
        readonly Dictionary<string,string> digests=new Dictionary<string,string>();
        readonly CancellationToken cancel;
        internal static void CheckRoot(string root){
            var name=Path.GetFileName(root);
            Guid id;
            if(!name.StartsWith("turns-",StringComparison.Ordinal) || !Guid.TryParseExact(name.Substring(6),"N",out id) ||
               root!=Path.Combine(IO.Data("LocalHistory"),name))throw new InvalidDataException();
            Provider.CheckDirectory(root);
        }
        internal TimelineWorkspace(CancellationToken token){
            cancel=token;
            Root=Path.Combine(IO.Data("LocalHistory"),"turns-"+Guid.NewGuid().ToString("N"));
            CheckRoot(Root);
            if(Directory.Exists(Root))throw new IOException();
            Directory.CreateDirectory(Root);
            CheckRoot(Root);
            string config="model_provider = \"ai-whale\"\n[model_providers.ai-whale]\nname = \"Offline index\"\n"+
                "base_url = \"http://127.0.0.1:1/v1\"\nwire_api = \"responses\"\n"+
                "[model_providers."+Provider.SharedId+"]\nname = \"Offline migration\"\n"+
                "base_url = \"http://127.0.0.1:1/v1\"\nwire_api = \"responses\"\n"+
                "[analytics]\nenabled = false\n[features]\nhooks = false\nplugins = false\napps = false\n"+
                "shell_snapshot = false\nremote_plugin = false\nskip_host_skill_discovery = true\n";
            IO.Write(Path.Combine(Root,"config.toml"),IO.Utf8.GetBytes(config),new byte[0]);
        }
        internal string PathFor(HistoryFile file){
            string name=Path.GetFileName(file.PathName);
            if(file.Compressed)name=name.Substring(0,name.Length-4);
            var m=HistorySync.FilePattern.Match(name);
            if(!m.Success || m.Groups["id"].Value!=file.Id)throw new InvalidDataException();
            // Only the private, disposable indexer sees archived inputs as live.
            return Path.Combine(Root,"sessions",m.Groups["year"].Value,m.Groups["month"].Value,m.Groups["day"].Value,name);
        }
        string PrefixHash(Stream input,long length,Stream output=null){
            if(length<=0 || length>8L*1024*1024*1024)throw new InvalidDataException();
            using(var hash=SHA256.Create()){
                var block=new byte[131072];
                while(length>0){
                    cancel.ThrowIfCancellationRequested();
                    int n=input.Read(block,0,(int)Math.Min(length,block.Length));
                    if(n<=0)throw new InvalidDataException();
                    hash.TransformBlock(block,0,n,block,0);
                    if(output!=null)output.Write(block,0,n);
                    length-=n;
                }
                hash.TransformFinalBlock(new byte[0],0,0);
                return IO.Hex(hash.Hash);
            }
        }
        internal void Stage(HistoryFile file){
            file.CheckUnchanged();
            if(!file.Target || file.ReadOnlyRoot!=null || file.Shape==null)throw new InvalidDataException();
            string path=PathFor(file);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            HistoryFile.ValidatePath(path);
            using(var source=HistoryFile.Open(file.PathName,false,file.SharedRoot))
            using(var decoded=file.Compressed?new HistoryZstd(source):null)
            using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                var input=(Stream)decoded??source;
                string digest=PrefixHash(input,file.Shape.bytes,output);
                if(input.ReadByte()!=-1)throw new InvalidDataException();
                digests.Add(file.Id,digest);
            }
            file.CheckUnchanged();
        }
        // A native resume may append its temporary cwd or sandbox settings.
        // Only accept an unchanged byte prefix + settings-only suffix. Do not
        // copy back the rollout or advance the real cursor into that suffix.
        internal long Validate(HistoryFile file){
            using(var stream=HistoryFile.Open(PathFor(file))){
                long size=file.Shape.bytes;
                if(stream.Length<size || stream.Length-size>1024*1024 ||
                   PrefixHash(stream,size)!=digests[file.Id])throw new InvalidDataException();
                if(stream.Length>size){
                    foreach(var line in HistoryFile.Lines(stream,cancel)){
                        var row=JObject.Parse(IO.Utf8.GetString(line));
                        if((string)row["type"]!="event_msg" || (string)row["payload"]["type"]!="thread_settings_applied" ||
                           (string)row["payload"]["thread_id"]!=file.Id)throw new InvalidDataException();
                    }
                }
                return stream.Length;
            }
        }
        static void Clean(string dir){
            Provider.CheckDirectory(dir);
            foreach(var path in Directory.EnumerateFileSystemEntries(dir)){
                var attr=File.GetAttributes(path);
                if((attr&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
                if((attr&FileAttributes.Directory)!=0)Clean(path);
                else File.Delete(path);
            }
            Directory.Delete(dir);
        }
        public void Dispose(){
            for(int i=0;i<3;i++){
                try{CheckRoot(Root);if(Directory.Exists(Root))Clean(Root);return;}
                catch(IOException){if(i==2)throw;Thread.Sleep(90);}
            }
        }
    }

    internal sealed partial class HistorySync {
        readonly List<HistoryFile> localOnly=new List<HistoryFile>();
        void CheckLocalTranscript(HistoryFile file){
            try{
                file.Shape=new HistoryShape();
                foreach(var line in file.Read(provider,cancel,file.Shape))cancel.ThrowIfCancellationRequested();
                if(file.Shape.NeedsIndex && file.Shape.parent==null)localOnly.Add(file);
            }catch(OperationCanceledException){throw;}
            catch(Exception){/* Keep the original conflict warning. */}
        }
        readonly Dictionary<string,long> translated=new Dictionary<string,long>();
        readonly HashSet<string> resolving=new HashSet<string>();
        // Native forks keep the parent thread id, an exclusive event ordinal
        // and a byte boundary. A provider id can have a different UTF-8 length.
        // Match both complete prefixes before translating that byte boundary.
        long TranslateParent(HistoryFile child,string parent,long end,long bytes){
            List<HistoryFile> existing;
            if(!eligible.Contains(parent) &&
               !(legacyImport && !blocked.Contains(parent) && copies.TryGetValue(parent,out existing) &&
                 existing.Any(x=>x.Target)))throw new MissingParent();
            var source=copies[parent].FirstOrDefault(x=>x.Key==child.Key);
            var target=copies[parent].FirstOrDefault(x=>x.Target);
            if(source==null || target==null)throw new MissingParent();
            source.CheckUnchanged();target.CheckUnchanged();
            string cache=child.Key+"|"+parent+"|"+end+"|"+bytes;
            long offset;
            if(translated.TryGetValue(cache,out offset))return offset;
            if(resolving.Count>=32 || !resolving.Add(parent))throw new InvalidDataException();
            try{
                var shape=new HistoryShape();
                using(var a=source.Read(provider,cancel,shape).GetEnumerator())
                using(var b=target==source?null:target.Read(provider,cancel,new HistoryShape()).GetEnumerator()){
                    while(a.MoveNext()){
                        if(b!=null && (!b.MoveNext() || !EqualBytes(a.Current,b.Current)))throw new HistoryConflict();
                        if(shape.originalBytes>=bytes){
                            if(shape.originalBytes!=bytes || shape.ordinal!=end)throw new InvalidDataException();
                            source.CheckUnchanged();target.CheckUnchanged();
                            return translated[cache]=shape.bytes;
                        }
                    }
                }
                throw new InvalidDataException();
            }finally{resolving.Remove(parent);}
        }
        void CloseIndexServer(){
            if(server!=null){server.Dispose();server=null;}
        }
        void RepairTimeline(){
            var all=eligible.Select(id=>copies[id].First(x=>x.Target))
                .Where(f=>f.Shape!=null && f.Shape.NeedsIndex).Concat(localOnly).ToDictionary(f=>f.Id);
            if(all.Count==0)return;
            var confirmed=new HashSet<string>();
            try{
                progress("正在核对对话正文…");
                CheckCommit();
                if(legacyImport)CheckSharedHome(home,provider==Provider.SharedId);
                else ProjectSidebar.CheckTarget(home);
                if(!File.Exists(Path.Combine(home,ProjectReader.HistoryDatabase))){
                    var first=all.Values.First();
                    if(server==null)server=new CodexAppServer(cli,home,cancel,true);
                    server.IndexHistory(first.Id,first.PathName,provider);
                    server.InitializeTurnStore(first.Id);
                }
                CloseIndexServer();
                using(var db=ProjectReader.OpenHistory(home,false,cancel,legacyImport)){
                    foreach(var file in all.Values)
                        if(db.Covered(file))confirmed.Add(file.Id);
                }
                var missing=all.Values.Where(f=>!confirmed.Contains(f.Id)).ToList();
                int handled=0;
                while(handled<missing.Count){
                    var batch=new List<HistoryFile>();
                    var seen=new HashSet<string>();
                    long bytes=0;
                    int begin=handled;
                    do{
                        var file=missing[handled++];
                        var chain=new Stack<HistoryFile>();
                        while(file!=null && seen.Add(file.Id)){
                            chain.Push(file);
                            if(file.Shape.parent==null)break;
                            string parent=file.Shape.parent;
                            if(!all.TryGetValue(parent,out file)){
                                // A migration may depend on a native parent.
                                // Stage the parent only as sandbox input. Its
                                // own rows must never be copied back.
                                if(!legacyImport || !copies.ContainsKey(parent) ||
                                   (file=copies[parent].SingleOrDefault(x=>x.Target))==null){
                                    chain.Clear();break;
                                }
                                var shape=new HistoryShape();
                                foreach(var line in file.Read(provider,cancel,shape))cancel.ThrowIfCancellationRequested();
                                file.Shape=shape;
                            }
                        }
                        foreach(var item in chain){batch.Add(item);bytes+=item.Shape.bytes;}
                    }while(handled<missing.Count && batch.Count<16 && bytes<96L*1024*1024);
                    if(batch.Count==0)continue;
                    progress("正在修复对话正文 "+(begin+1)+" / "+missing.Count+"…");
                    try{
                        CheckCommit();
                        using(var scratch=new TimelineWorkspace(cancel)){
                            var staged=new List<HistoryFile>();
                            foreach(var file in batch){
                                try{scratch.Stage(file);staged.Add(file);}
                                catch(OperationCanceledException){throw;}
                                catch(Exception){/* Changed or locked. */}
                            }
                            var ready=new List<HistoryFile>();
                            if(staged.Count==0)continue;
                            CodexAppServer.HydrateCopies(cli,scratch,staged,provider,cancel,ready.Add);
                            if(ready.Count==0)continue;
                            CheckCommit();
                            CheckHome(home,provider==Provider.Id || provider==Provider.SharedId);
                            using(var db=ProjectReader.OpenHistory(home,true,cancel,legacyImport)){
                                db.AttachRebuilt(scratch);
                                foreach(var file in ready){
                                    if(!all.ContainsKey(file.Id) || confirmed.Contains(file.Id))continue;
                                    try{
                                        CheckCommit();
                                        long stagedSize=scratch.Validate(file);
                                        using(var locked=HistoryFile.Open(file.PathName,false,file.SharedRoot)){
                                            file.CheckUnchanged();
                                            db.FillTimeline(file,stagedSize,CheckCommit);
                                            confirmed.Add(file.Id);
                                            report.repaired++;
                                        }
                                    }catch(OperationCanceledException){throw;}
                                    catch(Exception){/* No destructive fallback on a failed check. */}
                                }
                            }
                        }
                    }catch(OperationCanceledException){throw;}
                    catch(Exception){/* Incompatible CLI/schema: preserve files and retry. */}
                }
            }catch(OperationCanceledException){throw;}
            catch(Exception){/* Report unverified conversations separately. */}
            finally{CloseIndexServer();}
            foreach(var file in all.Values){
                if(confirmed.Contains(file.Id))report.verifiedTurns+=file.Shape.turns;
                else report.detailIssues++;
            }
        }
    }
}
