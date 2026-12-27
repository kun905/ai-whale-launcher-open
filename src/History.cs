// SPDX-License-Identifier: AGPL-3.0-only
// Based on the provider_sync session scan, progress, tombstone and backup
// design from BigPizzaV3/CodexPlusPlus 52538d9, licensed AGPL-3.0-only.
// Copyright (c) 2026 BigPizzaV3 and CodexPlusPlus contributors.
// AI Whale, 2026-12-19: append-only history merge in managed homes.
// The official app-server owns its index. Desktop sidebar settings
// are projected separately by ProjectSidebar after history indexing.
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Newtonsoft.Json;

namespace AIWhale {
    internal sealed class HistoryResult {
        public int added {get;set;}
        public int updated {get;set;}
        public int skipped {get;set;}
        public int conflicts {get;set;}
        public int indexed {get;set;}
        public int repaired {get;set;}
        public int detailIssues {get;set;}
        public int branches {get;set;}
        public int missingBase {get;set;}
        public int verifiedTurns {get;set;}
        public int untouched {get;set;}
        public int removed {get;set;}
        public int pending {get;set;}
        public int filtered {get;set;}
        public int originals {get;set;}
        public int available {get;set;}
        public int scanned {get;set;}
        public int sourceProjects {get;set;}
        public int projects {get;set;}
        public int projectsAdded {get;set;}
        public int grouped {get;set;}
        public int missingProjects {get;set;}
        public int projectsRemoved {get;set;}
        public int projectIssues {get;set;}
        public bool legacyImport {get;set;}
        public int preserved {get;set;}
        public int warnings {get{return skipped+conflicts+pending+filtered+projectIssues+missingProjects+detailIssues+missingBase;}}
        public string summary {get{
            if(legacyImport)return "旧版新增 "+added+" 条，保留同编号 "+preserved+" 条不覆盖"+
                (conflicts>0?"，另有 "+conflicts+" 条存在分歧未导入":"")+
                (warnings>conflicts?"，部分记录需核对":"");
            if(detailIssues+missingBase>0)return "有 "+(detailIssues+missingBase)+" 条对话正文未确认，请查看详情";
            if(repaired>0 && warnings==0)return "已修复 "+repaired+" 条对话的消息索引";
            if(projectIssues+missingProjects>0)return "已同步 "+projects+" 个项目，部分项目需查看";
            if(warnings>0)return "已同步 "+(added+updated)+" 条，"+warnings+" 项需查看";
            if(projects>0)return projects+" 个项目 · "+available+" 条对话"+(grouped>0?" · 新归类 "+grouped+" 条":"");
            if(added+updated>0)return "新增 "+added+" 条 · 更新 "+updated+" 条";
            if(removed>0)return "已保留本机删除记录";
            if(scanned==0)return "未找到对话，可选择原历史目录";
            return "当前账号已有 "+available+" 条本机对话";
        }}
    }
    internal sealed class HistoryConflict : Exception {}
    internal sealed class LocalConversation {
        public string id {get;set;}
        public string title {get;set;}
        public string date {get;set;}
        internal string project;
        internal string path;
    }
    internal sealed partial class HistorySync : IDisposable {
        // Modified times are only cache invalidators. They never determine
        // which copy of the conversation is longer or wins a conflict.
        sealed class Entry {
            public Dictionary<string,bool> positions=new Dictionary<string,bool>();
            public bool archived;
            public string stamp="";
            public Dictionary<string,HistoryShape> details=new Dictionary<string,HistoryShape>();
            public List<string> ready=new List<string>();
            public List<string> filtered=new List<string>();
        }
        sealed class Ledger {
            public int format=1;
            public Dictionary<string,Entry> records=new Dictionary<string,Entry>();
            public Dictionary<string,ProjectRecord> projects=new Dictionary<string,ProjectRecord>();
        }
        sealed class ThreadName {
            public string id {get;set;}
            public string thread_name {get;set;}
            public DateTimeOffset updated_at {get;set;}
        }
        internal static readonly Regex FilePattern=new Regex(
            @"\Arollout-(?<year>\d{4})-(?<month>\d{2})-(?<day>\d{2})T\d{2}-\d{2}-\d{2}(?:[.-]\d{1,9})?-(?<id>[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12})\.jsonl(?<zip>\.zst)?\z",
            RegexOptions.CultureInvariant|RegexOptions.Compiled);
        const string Live="sessions", Archived="archived_sessions";
        readonly string directory=IO.Data("LocalHistory");
        readonly string cli,home,key,provider;
        readonly CancellationToken cancel;
        readonly Action<string> progress;
        readonly HistoryResult report=new HistoryResult();
        readonly Dictionary<string,string> homes=new Dictionary<string,string>();
        readonly Dictionary<string,List<HistoryFile>> copies=new Dictionary<string,List<HistoryFile>>();
        readonly HashSet<string> blocked=new HashSet<string>();
        readonly List<HistoryFile> verify=new List<HistoryFile>();
        Ledger ledger;
        FileStream guard;
        CodexAppServer server;
        string statePath;
        byte[] before;
        readonly bool force;
        readonly Action beforeCommit;
        // The normal launcher now lets Codex++ keep its native history in the
        // user's original CODEX_HOME.  This flag is only for the explicit
        // one-time migration from older AI Whale profile directories.
        readonly bool legacyImport;
        readonly HashSet<string> nativeIds=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string SharedRoot {get{return legacyImport?home:null;}}

        HistorySync(Preferences prefs,string cli,Action<string> progress,CancellationToken cancel,bool force,Action beforeCommit,
                    bool importLegacy=false){
            this.cli=cli;this.progress=progress;this.cancel=cancel;this.force=force;this.beforeCommit=beforeCommit;
            report.legacyImport=legacyImport=importLegacy;
            home=importLegacy?HistorySources.SharedHome():prefs.ActiveHome();
            projectSync=!importLegacy && prefs.syncProjects;
            bool relay=prefs.mode=="relay";
            key=importLegacy?"Native."+HistorySources.Key(home):relay?"Relay":String.IsNullOrEmpty(prefs.selected)?"Official":prefs.selected;
            provider=relay?(importLegacy?Provider.SharedId:Provider.Id):"openai";
            homes.Add("Official",IO.Data("Official"));
            homes.Add("Relay",IO.Data("Relay"));
            foreach(var profile in prefs.profiles)homes.Add(profile.id,Preferences.ProfileHome(profile.id));
            if(importLegacy)homes.Add(key,home);
            else foreach(var item in HistorySources.Roots(prefs))homes.Add(item.Key,item.Value);
            if(!homes.ContainsKey(key) || homes[key]!=home)throw new Notice("当前账号目录不一致，已停用本次同步。");
        }
        internal static HistoryResult Run(Preferences prefs,string cli,Action<string> progress,CancellationToken cancel,
            bool force=false,Action beforeCommit=null){
            if(!prefs.historySync)return new HistoryResult();
            using(var sync=new HistorySync(prefs,cli,progress,cancel,force,beforeCommit)){
                return sync.Execute();
            }
        }
        // Imports records that exist only in the old AI Whale-managed profile
        // directories into the native CODEX_HOME.  Existing native records are
        // never merged, replaced, renamed, archived, re-indexed or assigned to
        // a project.  The caller must have closed Codex and provide the usual
        // last-write guard.
        internal static HistoryResult ImportLegacy(Preferences prefs,string cli,Action<string> progress,
            CancellationToken stop,Action guard){
            stop.ThrowIfCancellationRequested();
            if(guard==null)throw new ArgumentNullException("guard");
            guard();
            // Per-record compatibility failures can be skipped. A rejected
            // process/route guard must stop the entire import, including the
            // optional project and timeline passes.
            Action protect=()=>{
                try{guard();}
                catch(OperationCanceledException){throw;}
                catch(Exception error){
                    throw new OperationCanceledException("Guard",error as Notice??new Notice("无法确认当前通道，已停止导入。"));
                }
            };
            using(var sync=new HistorySync(prefs,cli,progress,stop,true,protect,true)){
                try{return sync.Execute();}
                catch(OperationCanceledException ex){
                    if(ex.InnerException is Notice)throw ex.InnerException;
                    throw;
                }
            }
        }
        public void Dispose(){
            try{if(server!=null)server.Dispose();}
            finally{if(guard!=null)guard.Dispose();}
        }

        // Metadata only. No conversation text, keys, names, paths, tokens or
        // account data are written to the change tracker.
        void OpenLedger(){
            Provider.CheckDirectory(directory);
            Directory.CreateDirectory(directory);
            string path=Path.Combine(directory,"sync.lock");
            HistoryFile.ValidatePath(path);
            guard=new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            statePath=Path.Combine(directory,legacyImport?"import-"+key+".dpapi":"index.dpapi");
            HistoryFile.ValidatePath(statePath);
            if(!File.Exists(statePath)){ledger=new Ledger();return;}
            try{
                if(new FileInfo(statePath).Length>64*1024*1024)throw new InvalidDataException();
                before=File.ReadAllBytes(statePath);
                ledger=JsonConvert.DeserializeObject<Ledger>(IO.Utf8.GetString(IO.Unprotect(statePath)));
                if(ledger==null || ledger.format!=1 || ledger.records==null || ledger.projects==null ||
                    ledger.projects.Values.Any(p=>p==null || p.roots==null || p.assigned==null || p.loose==null || p.displayed==null) ||
                    ledger.records.Values.Any(e=>e==null || e.details==null || e.ready==null || e.positions==null || e.filtered==null))throw new InvalidDataException();
            }catch{throw new Notice("无法读取本机同步记录，已保留全部对话。");}
        }
        void SaveLedger(){
            var bytes=IO.Utf8.GetBytes(JsonConvert.SerializeObject(ledger,Formatting.None));
            if(bytes.Length>60*1024*1024)throw new Notice("本机历史索引过大，未更改同步记录。");
            var sealedBytes=System.Security.Cryptography.ProtectedData.Protect(bytes,null,System.Security.Cryptography.DataProtectionScope.CurrentUser);
            IO.Write(statePath,sealedBytes,before??new byte[0]);
        }
        internal static void CheckHome(string folder,bool relay,bool readOnlySource=false){
            if(HistorySources.IsShared(folder)){
                CheckSharedHome(folder,relay);
                return;
            }
            Provider.CheckDirectory(folder);
            var cfg=new Provider(folder);
            var state=cfg.State();
            var text=IO.Utf8.GetString(cfg.Read());
            if(state!="direct" && !(relay && (state=="relay" || readOnlySource && cfg.IsRelaySource(text))))
                throw new InvalidDataException();
            var settings=Provider.Parse(text);
            if(settings.ContainsKey("sqlite_home") || settings.ContainsKey("experimental_thread_store"))throw new InvalidDataException();
            foreach(var name in new[]{Live,Archived})Provider.CheckDirectory(Path.Combine(folder,name));
            HistoryFile.ValidatePath(Path.Combine(folder,"session_index.jsonl"));
        }
        internal static bool ValidId(string id){
            Guid value;
            return id!=null && id.Length==36 && Guid.TryParseExact(id,"D",out value) &&
                value!=Guid.Empty && value.ToString("D")==id;
        }
        internal static string LocalPath(string home,string id,string value){
            if(!ValidId(id) || String.IsNullOrEmpty(value))return null;
            string path=value.StartsWith(@"\\?\",StringComparison.Ordinal)?value.Substring(4):value;
            if(!Path.IsPathRooted(path) || path.StartsWith(@"\\"))return null;
            string name=Path.GetFileName(path);
            var match=FilePattern.Match(name);
            if(!match.Success || match.Groups["id"].Value!=id ||
               !String.Equals(Path.GetFullPath(path),Path.Combine(home,Relative(name,false)),StringComparison.OrdinalIgnoreCase))return null;
            string actual=File.Exists(path)?path:path+".zst";
            if(!File.Exists(actual))return null;
            using(HistoryFile.Open(actual,false,HistorySources.IsShared(home)?home:null)){}
            return path;
        }
        internal static string RecentProject(string cwd){
            // Display only the final folder label already supplied by the local CLI.
            // Never open, resolve or trust a path from a transcript.
            string dir=(cwd??"").Replace('\\','/').TrimEnd('/');
            if(dir=="" || dir.EndsWith(":",StringComparison.Ordinal))return "";
            string name=dir.Substring(dir.LastIndexOf('/')+1);
            name=Regex.Replace(name,@"[\p{Cc}\p{Cf}\s]+"," ").Trim();
            if(name=="." || name=="..")return "";
            return name.Length>40?name.Substring(0,Char.IsHighSurrogate(name[39])?39:40)+"…":name;
        }
        internal static List<LocalConversation> Recent(string home,bool relay,string cli,CancellationToken cancel){
            CheckHome(home,relay);
            var list=new List<LocalConversation>();
            var unique=new HashSet<string>();
            using(var native=new CodexAppServer(cli,home,cancel)){
                string provider=relay?(HistorySources.IsShared(home)?Provider.SharedId:Provider.Id):"openai";
                foreach(var t in native.LocalHistory(provider)){
                    try{
                        var path=LocalPath(home,t.id,t.path);
                        if(path==null || !unique.Add(t.id))continue;
                        string label=String.IsNullOrWhiteSpace(t.name)?t.preview:t.name;
                        label=Regex.Replace(label??"",@"[\p{Cc}\p{Cf}\s]+"," ").Trim();
                        // Bound the complete WebView message even if all
                        // 2,000 short labels require JSON escape sequences.
                        if(label.Length>64)label=label.Substring(0,Char.IsHighSurrogate(label[63])?63:64)+"…";
                        if(label=="")label="本机对话 "+t.id.Substring(0,8);
                        list.Add(new LocalConversation{id=t.id,title=label,path=path,project=RecentProject(t.cwd),
                            date=DateTimeOffset.FromUnixTimeSeconds(t.updatedAt).LocalDateTime.ToString("yyyy-MM-dd")});
                    }catch(IOException){}catch(UnauthorizedAccessException){}catch(ArgumentException){}
                }
            }
            return list;
        }
        internal static void VerifySelection(LocalConversation choice,string home,bool relay,string cli){
            CheckHome(home,relay);
            if(choice==null || LocalPath(home,choice.id,choice.path)==null)
                throw new Notice("该对话已移动或归档，请重新选择。");
            using(var server=new CodexAppServer(cli,home,CancellationToken.None,true)){
                if(HistorySources.IsShared(home)){
                    // Native SQLite is authoritative after provider_sync.  An
                    // older rollout may still identify its original provider.
                    if(!server.ProjectThreads(new[]{choice.id},false,relay?Provider.SharedId:"openai")
                              .Any(t=>t.id==choice.id && CodexAppServer.MatchesFile(t,choice.path)))
                        throw new Notice("该对话已移动或归档，请重新选择。");
                }else server.IndexHistory(choice.id,choice.path,relay?Provider.Id:"openai");
            }
        }
        internal static IEnumerable<string> Discover(string root,string readOnlyRoot,CancellationToken token){
            foreach(string section in new[]{Live,Archived}){
                var folder=Path.Combine(root,section);
                if(!Directory.Exists(folder))continue;
                var queue=new Queue<string>();queue.Enqueue(folder);
                while(queue.Count>0){
                    token.ThrowIfCancellationRequested();
                    string current=queue.Dequeue();
                    HistorySources.CheckDirectory(readOnlyRoot,current);
                    foreach(var path in Directory.EnumerateFileSystemEntries(current)){
                        token.ThrowIfCancellationRequested();
                        var attr=File.GetAttributes(path);
                        if((attr&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
                        if((attr&FileAttributes.Directory)!=0){
                            if(current.Substring(folder.Length).Count(c=>c=='\\')<5)queue.Enqueue(path);
                            continue;
                        }
                        if(Path.GetFileName(path).StartsWith("rollout-",StringComparison.Ordinal))yield return path;
                    }
                }
            }
        }
        void ScanHome(string owner,string root){
            bool native=legacyImport && owner==key;
            // Legacy source configuration and authentication are irrelevant.
            // Read the launcher's known directories as data-only inputs.
            var original=HistorySources.IsSource(owner) || legacyImport && !native?root:null;
            if(native)CheckSharedHome(root,provider==Provider.SharedId);
            else if(original==null)CheckHome(root,owner=="Relay",owner!=key);
            else HistorySources.CheckDirectory(original,root);
            if(!Directory.Exists(root))return;
            var local=new Dictionary<string,HistoryFile>();
            foreach(string path in Discover(root,native?root:original,cancel)){
                string file=Path.GetFileName(path);
                var match=FilePattern.Match(file);
                if(!match.Success){
                    if(native){
                        // Split or unfamiliar file names may still contain a
                        // native ID.  Never import an old copy on top of it.
                        foreach(Match part in Regex.Matches(file,@"(?i)[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}"))
                            nativeIds.Add(part.Value);
                    }else if(file.EndsWith(".jsonl") || file.EndsWith(".jsonl.zst"))report.skipped++;
                    continue;
                }
                string id=match.Groups["id"].Value;
                if(native)nativeIds.Add(id);
                if(local.ContainsKey(id)){blocked.Add(id);continue;}
                bool archived=path.StartsWith(Path.Combine(root,Archived)+"\\",StringComparison.OrdinalIgnoreCase);
                var item=new HistoryFile{Id=id,Key=owner,Home=root,PathName=path,Archived=archived,
                    Target=owner==key,Compressed=match.Groups["zip"].Success,ReadOnlyRoot=original,
                    SharedRoot=native?root:null,Translate=TranslateParent};
                item.Refresh();
                local.Add(id,item);
            }
            var index=Path.Combine(root,"session_index.jsonl");
            if(File.Exists(index) && (native || local.Count>0)){
                using(var file=HistoryFile.Open(index,false,native?root:original))
                using(var reader=new StreamReader(file,IO.Utf8)){
                    if(file.Length>64L*1024*1024)throw new InvalidDataException();
                    string line;
                    while((line=reader.ReadLine())!=null){
                        cancel.ThrowIfCancellationRequested();
                        if(native){
                            var label=JsonConvert.DeserializeObject<ThreadName>(line);
                            if(label!=null && ValidId(label.id))nativeIds.Add(label.id);
                            continue;
                        }
                        if(line.Length>8192 || !line.Contains("thread_name"))continue;
                        try{
                            var label=JsonConvert.DeserializeObject<ThreadName>(line);
                            HistoryFile item;
                            if(label!=null && label.id!=null && local.TryGetValue(label.id,out item) &&
                               !String.IsNullOrWhiteSpace(label.thread_name) && label.thread_name.Length<=256 &&
                               !label.thread_name.Any(Char.IsControl))
                                item.SetName(label.thread_name,label.updated_at.UtcTicks);
                        }catch(JsonException){/* ignore an incomplete trailing title, not the rollout */}
                    }
                }
            }
            foreach(var pair in local){
                List<HistoryFile> take;
                if(!copies.TryGetValue(pair.Key,out take))copies.Add(pair.Key,take=new List<HistoryFile>());
                take.Add(pair.Value);
            }
        }

        static void CheckSharedHome(string folder,bool relay){
            string root=HistorySources.SharedHome();
            if(!HistorySources.IsShared(folder))throw new InvalidDataException();
            var config=new Provider(root);
            if(config.State()!=(relay?"relay":"direct"))throw new InvalidDataException();
            var cfg=Provider.Parse(IO.Utf8.GetString(config.Read()));
            string actual=Provider.Value(cfg,"model_provider")??"openai";
            if(actual!=(relay?Provider.SharedId:"openai") || cfg.ContainsKey("sqlite_home") ||
               cfg.ContainsKey("experimental_thread_store"))throw new InvalidDataException();
            foreach(var name in new[]{Live,Archived})HistorySources.CheckDirectory(root,Path.Combine(root,name));
            HistoryFile.ValidatePath(Path.Combine(root,"session_index.jsonl"),root);
        }
        static string Stamp(IEnumerable<HistoryFile> set){
            var text=new StringBuilder();
            foreach(var item in set.OrderBy(x=>x.Key,StringComparer.Ordinal))
                text.Append(item.Key).Append('|').Append(Path.GetFileName(item.PathName)).Append('|')
                    .Append(item.Length).Append('|').Append(item.Modified).Append('|')
                    .Append(item.Archived).Append('|').Append(item.NameStamp).Append(';');
            return IO.Hash(IO.Utf8.GetBytes(text.ToString()));
        }
        static void Observe(Entry entry,List<HistoryFile> set){
            var moved=set.Where(x=>entry.positions.ContainsKey(x.Key) && x.Archived!=entry.positions[x.Key]).ToList();
            // A move recorded by Codex wins over stale replicas. An ambiguous
            // first import keeps archives out of the active conversation list.
            if(moved.Count!=0)entry.archived=moved.Any(x=>x.Archived);
            else if(entry.positions.Count==0)entry.archived=set.Any(x=>x.Archived);
            foreach(var item in set)entry.positions[item.Key]=item.Archived;
        }
        static string Relative(string file,bool archive){
            var parsed=FilePattern.Match(file);
            if(!parsed.Success)throw new InvalidDataException();
            if(archive)return Path.Combine(Archived,file);
            return Path.Combine(Live,parsed.Groups["year"].Value,parsed.Groups["month"].Value,parsed.Groups["day"].Value,file);
        }

        // Match complete records in lockstep. No winner is chosen when two
        // profiles have made different edits past their common prefix.
        bool Merge(List<HistoryFile> set,HistoryFile current,string stage){
            var streams=new List<IEnumerator<byte[]>>();
            bool extra=false;int records=0;
            try{
                foreach(var file in set){
                    file.Shape=new HistoryShape();
                    streams.Add(file.Read(provider,cancel,file.Shape).GetEnumerator());
                }
                int target=current==null?-1:set.IndexOf(current);
                FileStream output=null;
                try{
                    while(true){
                        cancel.ThrowIfCancellationRequested();
                        byte[] row=null;bool local=false;
                        for(int i=0;i<streams.Count;i++){
                            var stream=streams[i];
                            if(stream==null)continue;
                            if(!stream.MoveNext()){stream.Dispose();streams[i]=null;continue;}
                            if(i==target)local=true;
                            if(row==null)row=stream.Current;
                            else if(!EqualBytes(row,stream.Current))throw new HistoryConflict();
                        }
                        if(row==null)break;
                        records++;
                        if(local)continue;
                        if(!extra){
                            // Only stage data if the destination is actually
                            // missing a suffix. Unchanged profiles require no
                            // full-size temporary copy.
                            extra=true;
                            output=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.SequentialScan);
                            if(current!=null){
                                current.CheckUnchanged();
                                using(var original=HistoryFile.Open(current.PathName))
                                using(var unpack=current.Compressed?new HistoryZstd(original):null){
                                    var source=(Stream)unpack??original;
                                    var buffer=new byte[131072];
                                    int n;
                                    while((n=source.Read(buffer,0,buffer.Length))!=0){
                                        cancel.ThrowIfCancellationRequested();
                                        output.Write(buffer,0,n);
                                    }
                                }
                                current.CheckUnchanged();
                            }
                        }
                        output.Write(row,0,row.Length);
                    }
                    if(records<2)throw new InvalidDataException();
                    if(extra)output.Flush(true);
                }finally{if(output!=null)output.Dispose();}
                return extra;
            }finally{foreach(var stream in streams)if(stream!=null)stream.Dispose();}
        }
        static bool EqualBytes(byte[] a,byte[] b){
            if(a.Length!=b.Length)return false;
            for(int i=0;i<a.Length;i++)if(a[i]!=b[i])return false;
            return true;
        }

        HistoryFile Apply(string id,List<HistoryFile> set,Entry entry,HistoryFile current){
            if(legacyImport && (current!=null || nativeIds.Contains(id)))throw new HistoryConflict();
            if(current!=null && (current.ReadOnlyRoot!=null || current.Home!=home || !current.Target))
                throw new InvalidDataException();
            string stage=Path.Combine(directory,"work-"+Guid.NewGuid().ToString("N"));
            string packed=stage+".zst";
            var newestName=set.Where(x=>x.Name!=null).OrderByDescending(x=>x.NameStamp).FirstOrDefault();
            bool added=current==null;
            bool installed=false;
            try{
                bool extended=Merge(set,current,stage);
                var complete=set.OrderByDescending(x=>x.Shape.bytes).First();
                var shape=complete.Shape;
                if(added){
                    var source=set.First();
                    var file=Path.GetFileName(source.PathName);
                    if(source.Compressed)file=file.Substring(0,file.Length-4);
                    bool putArchived=entry.archived && (legacyImport || newestName==null);
                    current=new HistoryFile{Key=key,Id=id,Home=home,Target=true,Archived=putArchived,Translate=TranslateParent,SharedRoot=SharedRoot,
                        PathName=Path.Combine(home,Relative(file,putArchived))};
                }
                string next=stage;
                if(extended && current.Compressed){
                    using(var input=File.OpenRead(stage))
                    using(var output=new FileStream(packed,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                        HistoryZstd.Pack(input,output,cancel);
                        output.Flush(true);
                    }
                    next=packed;
                }
                cancel.ThrowIfCancellationRequested();
                if(server==null)server=new CodexAppServer(cli,home,cancel,true);
                if(beforeCommit!=null)beforeCommit();
                foreach(var file in set)file.CheckUnchanged();
                HistoryFile.ValidatePath(current.PathName,SharedRoot);
                cancel.ThrowIfCancellationRequested();
                if(extended){
                    string dest=Path.GetDirectoryName(current.PathName);
                    Directory.CreateDirectory(dest);HistorySources.CheckDirectory(SharedRoot,dest);
                    if(added){
                        if(legacyImport){
                            CheckSharedHome(home,provider==Provider.SharedId);
                            if(!added || set.Any(x=>x.Target) || nativeIds.Contains(id))throw new HistoryConflict();
                        }
                        if(File.Exists(current.PathName+".zst"))throw new HistoryConflict();
                        File.Move(next,current.PathName);
                    }else{
                        string backup=Path.Combine(directory,"previous",key,id+".jsonl"+(current.Compressed?".zst":""));
                        HistoryFile.ValidatePath(backup);
                        Directory.CreateDirectory(Path.GetDirectoryName(backup));
                        current.CheckUnchanged();
                        using(var locked=HistoryFile.Open(current.PathName,true)){
                            current.CheckUnchanged();
                            File.Replace(next,current.PathName,backup);
                        }
                    }
                    installed=true;
                    current.Refresh();
                    if(added)set.Add(current);
                }

                // This call causes the native local store to discover the new
                // record. It returns metadata only and cannot send a prompt.
                if(legacyImport)CheckCommit();
                var thread=server.IndexHistory(id,current.PathName,provider);
                bool changed=extended;
                if(current.Archived && !entry.archived){
                    Move(current,false);changed=true;
                }
                if(newestName!=null && !current.Archived && newestName.Name!=thread.name){
                    server.SetHistoryName(id,newestName.Name);
                    current.SetName(newestName.Name,newestName.NameStamp);changed=true;
                }
                if(!current.Archived && entry.archived){
                    Move(current,true);changed=true;
                }
                current.Shape=shape;
                entry.positions[key]=current.Archived;
                if(added)report.added++;
                else if(changed)report.updated++;
                else report.untouched++;
                report.indexed++;
                return current;
            }catch(MissingParent){throw;}
            catch(HistoryConflict){throw;}
            catch(OperationCanceledException){throw;}
            catch(Exception){
                // The source and any previous target are recoverable. A copy
                // awaiting native discovery must be retried on the next launch.
                if(installed)report.pending++;else report.skipped++;
                return null;
            }finally{
                foreach(var path in new[]{stage,packed}){
                    try{if(File.Exists(path))File.Delete(path);}catch(IOException){}
                }
            }
        }
        void Move(HistoryFile file,bool archive){
            var dest=Path.Combine(home,Relative(Path.GetFileName(file.PathName),archive));
            HistoryFile.ValidatePath(dest,SharedRoot);
            if(File.Exists(dest) || File.Exists(dest+".zst"))throw new HistoryConflict();
            server.ArchiveHistory(file.Id,archive);
            file.PathName=dest;
            file.Archived=archive;
            file.Refresh();
            server.IndexHistory(file.Id,dest,provider);
        }
        void CheckVisibility(){
            if(verify.Count==0 || server==null)return;
            foreach(bool archived in new[]{false,true}){
                var set=verify.Where(x=>x.Archived==archived).Select(x=>x.Id).ToArray();
                for(int i=0;i<set.Length;i+=32){
                    cancel.ThrowIfCancellationRequested();
                    var ids=set.Skip(i).Take(32).ToArray();
                    try{
                        var filtered=server.FilteredHistory(ids,archived);
                        foreach(var id in ids){
                            var item=ledger.records[id];
                            item.filtered.Remove(key);
                            if(filtered.Contains(id))item.filtered.Add(key);
                        }
                    }catch(OperationCanceledException){throw;}
                    catch(Exception){return;} // Old clients may lack the optional list filter.
                }
            }
        }
        HistoryResult Execute(){
            cancel.ThrowIfCancellationRequested();
            progress("正在检查本机对话…");
            OpenLedger();
            if(legacyImport){
                CheckSharedHome(home,provider==Provider.SharedId);
                ProjectReader.ExistingIdentities(home,nativeIds,cancel);
            }
            var seenHomes=new HashSet<string>();
            foreach(var profile in homes){
                try{
                    ScanHome(profile.Key,profile.Value);
                    seenHomes.Add(profile.Key);
                }catch(OperationCanceledException){throw;}
                catch(Exception){
                    if(profile.Key==key)throw new Notice("当前账号的历史目录不可用，已停止本次同步。");
                    report.skipped++;
                }
            }
            report.scanned=copies.Count;
            report.originals=copies.Values.Count(set=>set.Any(item=>item.ReadOnlyRoot!=null));
            int i=0;
            var elapsed=System.Diagnostics.Stopwatch.StartNew();
            var queue=new Queue<KeyValuePair<string,List<HistoryFile>>>(copies.OrderByDescending(x=>x.Value.Max(y=>y.Modified)));
            int depth=0;
            while(queue.Count>0){
              int round=queue.Count,done=eligible.Count;
              for(int step=0;step<round;step++){
                var pair=queue.Dequeue();
                cancel.ThrowIfCancellationRequested();
                if(++i==1 || elapsed.ElapsedMilliseconds>250){
                    progress("正在同步对话 "+i+" / "+copies.Count+"…");elapsed.Restart();
                }
                var id=pair.Key;
                var set=pair.Value;
                if(blocked.Contains(id)){report.conflicts++;continue;}
                Entry entry;
                if(!ledger.records.TryGetValue(id,out entry))ledger.records.Add(id,entry=new Entry());
                Observe(entry,set);
                var current=set.FirstOrDefault(t=>t.Target);
                // A legacy import is strictly add-only. Existing native
                // records remain the source of truth, including archive
                // state, title, project membership and continuation cursor.
                if(legacyImport && nativeIds.Contains(id)){
                    if(set.Any(f=>!f.Target))report.preserved++;
                    report.untouched++;
                    continue;
                }
                // A missing file that existed at a prior sync may have been
                // deliberately deleted. Do not restore it from a stale account.
                if(entry.positions.Keys.Any(k=>!HistorySources.IsSource(k) && seenHomes.Contains(k) && !set.Any(x=>x.Key==k))){
                    report.removed++;continue;
                }
                if(set.Count==1 && current!=null && !entry.ready.Contains(key) && !entry.details.ContainsKey(key) &&
                   !entry.positions.Keys.Any(k=>k!=key)){
                    eligible.Add(id);report.untouched++;continue;
                }
                string stamp=Stamp(set);
                if(entry.stamp!=stamp){entry.ready.Clear();entry.details.Clear();}
                HistoryShape cached;
                if(!force && current!=null && entry.stamp==stamp && entry.ready.Contains(key) &&
                    entry.details.TryGetValue(key,out cached) && cached!=null && cached.parent==null){
                    current.Shape=cached;
                    eligible.Add(id);report.untouched++;continue;
                }
                try{
                    var applied=Apply(id,set,entry,current);
                    if(applied==null)continue;
                    verify.Add(applied);
                    eligible.Add(id);
                    entry.stamp=Stamp(set);
                    entry.details[key]=applied.Shape;
                    if(applied.Shape.parent!=null)report.branches++;
                    if(!entry.ready.Contains(key))entry.ready.Add(key);
                }catch(MissingParent){queue.Enqueue(pair);i--;}
                catch(HistoryConflict){
                    report.conflicts++;
                    // A newer message on each side is not a reason to leave
                    // the active profile's own saved transcript unreadable.
                    if(current!=null)CheckLocalTranscript(current);
                }
              }
              if(eligible.Count==done || ++depth>=32){report.missingBase+=queue.Count;break;}
            }
            report.available=copies.Values.Count(set=>set.Any(item=>item.Target));
            CheckVisibility();
            report.filtered=copies.Keys.Count(id=>ledger.records.ContainsKey(id) && ledger.records[id].filtered.Contains(key));
            // Project membership is independent of the rollout change stamp.
            // Run even on beta.3 upgrades with zero new or modified messages.
            try{SyncProjects(seenHomes);}
            catch(OperationCanceledException){throw;}
            catch(Exception){report.projectIssues++;}
            RepairTimeline();
            if(legacyImport)CheckCommit();
            SaveLedger();
            return report;
        }
    }
}
