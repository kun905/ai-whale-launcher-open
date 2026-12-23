// SPDX-License-Identifier: AGPL-3.0-only
// Local, read-only path inventory. Only the native detail dialog gets paths.
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace AIWhale {
    internal sealed class ProjectPreview {
        static readonly StringComparer Paths=StringComparer.OrdinalIgnoreCase;
        const int Limit=50000;
        sealed class Folder {
            internal readonly string Key=Guid.NewGuid().ToString("N");
            internal string Path,Label,Status;
            internal bool Inferred;
            internal readonly HashSet<string> Warnings=new HashSet<string>();
            internal readonly HashSet<Chat> Members=new HashSet<Chat>();
        }
        sealed class Chat {
            internal readonly string Key=Guid.NewGuid().ToString("N");
            internal string Id;
            internal string Code {get{return Id.Substring(28);}}
            internal int Compressed,Files,Headers;
            internal bool Archived;
            internal bool? IndexedArchive;
            internal readonly HashSet<string> Cwds=new HashSet<string>(Paths);
            internal readonly HashSet<string> Parents=new HashSet<string>();
            internal readonly HashSet<Chat> Children=new HashSet<Chat>();
            internal readonly HashSet<string> Issues=new HashSet<string>();
            internal readonly List<HistoryFile> Sources=new List<HistoryFile>();
        }
        readonly Dictionary<string,Chat> chats=new Dictionary<string,Chat>();
        readonly Dictionary<string,Folder> roots=new Dictionary<string,Folder>(Paths);
        readonly Dictionary<string,Folder> choices=new Dictionary<string,Folder>();
        readonly Dictionary<string,Chat> rows=new Dictionary<string,Chat>();
        readonly HashSet<string> disputed=new HashSet<string>();
        readonly HashSet<string> skipped=new HashSet<string>();
        internal void Skipped(string file){
            skipped.Add(file=="state_5.sqlite"?"本机项目索引":"侧栏设置");
        }
        internal void CustomStorage(){skipped.Add("自定义数据库");}
        internal void DisputedProject(string key){disputed.Add(key);}
        internal void DisputedMember(string id){Get(id).Issues.Add("侧栏和索引归属不同");}
        readonly string home;
        readonly string initialStamp;
        bool changed;
        Folder selected;
        Chat[] ordered;
        string candidate,warning="";
        int unknown,issues;
        static string Text(JToken value){return value!=null && value.Type==JTokenType.String?(string)value:null;}
        internal static string Clean(string value){
            if(String.IsNullOrWhiteSpace(value) || value!=value.Trim() || value.Length>4096 ||
               value.Any(c=>Char.IsControl(c) || Char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format))return null;
            string path=value.Replace('/','\\');
            if(path.StartsWith(@"\\?\UNC\",StringComparison.OrdinalIgnoreCase))path=@"\\"+path.Substring(8);
            if(!path.StartsWith(@"\\",StringComparison.Ordinal) || path.StartsWith(@"\\?\",StringComparison.Ordinal))
                return LocalProject.Normalize(path);
            // Never resolve UNC paths, even in order to find out whether they exist.
            var parts=path.Substring(2).TrimEnd('\\').Split('\\');
            if(parts.Length<2 || parts.Any(p=>p.Length==0 || p.EndsWith(".") || p.EndsWith(" ") ||
                p.IndexOfAny(Path.GetInvalidFileNameChars())>=0))return null;
            return @"\\"+String.Join("\\",parts);
        }
        static string Label(string path){
            string leaf=path.Substring(path.LastIndexOf('\\')+1);
            if(path.StartsWith(@"\\",StringComparison.Ordinal) && path.Substring(2).IndexOf('\\')==path.Substring(2).LastIndexOf('\\'))
                return "网络目录";
            if(!Regex.IsMatch(leaf,@"\A[\p{L}\p{N}_. ()\-]{1,48}\z") ||
               Regex.IsMatch(leaf,@"(?i)(sk-|sess-|ghp_|eyJ|api[_-]?key|bearer|token)|[a-z0-9]{24}") ||
               String.Equals(leaf,Environment.UserName,StringComparison.OrdinalIgnoreCase) ||
               Regex.IsMatch(path,@"(?i)^[a-z]:\\(users|documents and settings)\\[^\\]+$"))return "本地项目";
            return leaf;
        }
        static string Status(string path){
            if(path.StartsWith(@"\\",StringComparison.Ordinal))return "网络路径，未探测";
            try{
                var drive=new DriveInfo(Path.GetPathRoot(path));
                if(drive.DriveType!=DriveType.Fixed && drive.DriveType!=DriveType.Removable)return "未连接";
                if(!drive.IsReady)return "未连接";
                string current=drive.RootDirectory.FullName;
                foreach(string part in path.Substring(3).Split('\\')){
                    current=Path.Combine(current,part);
                    var attrs=File.GetAttributes(current);
                    if((attrs&FileAttributes.ReparsePoint)!=0)return "链接路径，未核对";
                    if((attrs&FileAttributes.Directory)==0)return "路径被文件占用";
                }
                return "已存在";
            }catch(FileNotFoundException){return "找不到";}
            catch(DirectoryNotFoundException){return "找不到";}
            catch(Exception){return "无法核对";}
        }
        Chat Get(string id){
            Chat chat;
            if(!chats.TryGetValue(id,out chat)){
                if(chats.Count>=Limit)throw new InvalidDataException();
                chats.Add(id,chat=new Chat{Id=id});
            }
            return chat;
        }
        internal void IndexThread(string[] r){
            if(!HistorySync.ValidId(r[0])){issues++;return;}
            var chat=Get(r[0]);
            var cwd=Clean(r[1]);
            if(cwd!=null)chat.Cwds.Add(cwd);else chat.Issues.Add("索引路径未知");
            if(r[2]=="0" || r[2]=="1")chat.IndexedArchive=r[2]=="1";
            else chat.Issues.Add("归档状态未知");
        }
        internal void IndexEdge(string[] r){
            if(!HistorySync.ValidId(r[0])){issues++;return;}
            Parent(Get(r[0]),r[1]);
        }
        static void Parent(Chat chat,string id){
            if(!HistorySync.ValidId(id))chat.Issues.Add("父引用无效");
            else chat.Parents.Add(id);
        }
        static void Header(HistoryFile file,Chat chat,CancellationToken token){
            byte[] first;
            file.Refresh();
            using(var input=HistoryFile.Open(file.PathName,false,file.Home))
            using(var zstd=file.Compressed?new HistoryZstd(input):null)
                first=HistoryFile.Lines((Stream)zstd??input,token,null,8*1024*1024).First();
            file.CheckUnchanged();
            var row=ProjectSource.Parse(IO.Utf8.GetString(first).TrimStart('\uFEFF')) as JObject;
            var p=row==null?null:row["payload"] as JObject;
            if(p==null || Text(row["type"])!="session_meta" || Text(p["id"])!=file.Id)
                throw new InvalidDataException();
            chat.Headers++;
            var path=Clean(Text(p["cwd"]));
            if(path==null)chat.Issues.Add("原始路径未知");else chat.Cwds.Add(path);
            var link=p["history_base"];
            if(link!=null && link.Type!=JTokenType.Null){
                var obj=link as JObject;
                Parent(chat,obj==null?null:Text(obj["thread_id"]));
                if(obj==null || !Positive(obj["end_byte_offset"]) || !Positive(obj["end_ordinal_exclusive"]))
                    chat.Issues.Add("父引用位置未知");
            }
            foreach(string key in new[]{"forked_from_id","parent_thread_id"}){
                var id=p[key];
                if(id!=null && id.Type!=JTokenType.Null)Parent(chat,Text(id));
            }
            var source=p["source"] as JObject;
            var sub=source==null?null:source["subagent"] as JObject;
            var spawn=sub==null?null:sub["thread_spawn"] as JObject;
            if(spawn!=null)Parent(chat,Text(spawn["parent_thread_id"]));
        }
        static bool Positive(JToken field){
            long value;
            return field!=null && field.Type==JTokenType.Integer && Int64.TryParse(field.ToString(),out value) && value>0;
        }
        static readonly Regex Shard=new Regex(@"_(?<id>[a-f0-9-]{36})\.jsonl(?<zip>\.zst)?\z");
        void Scan(CancellationToken token,Action<string> progress){
            int count=0;
            foreach(string path in HistorySync.Discover(home,home,token)){
                if(++count>Limit)throw new InvalidDataException();
                if(count%200==0)progress("已检查 "+count+" 个记录文件…");
                var name=Path.GetFileName(path);
                var match=HistorySync.FilePattern.Match(name);
                bool shard=!match.Success;
                if(shard)match=Shard.Match(name);
                string id=match.Groups["id"].Value;
                if(!match.Success || !HistorySync.ValidId(id)){
                    unknown++;
                    foreach(Match clue in Regex.Matches(name,@"(?i)[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}"))
                        if(HistorySync.ValidId(clue.Value.ToLowerInvariant()))Get(clue.Value.ToLowerInvariant()).Issues.Add("存在未知分片");
                    continue;
                }
                var file=new HistoryFile{Home=home,ReadOnlyRoot=home,PathName=path,Id=id,
                    Compressed=match.Groups["zip"].Success,
                    Archived=path.StartsWith(Path.Combine(home,"archived_sessions")+"\\",StringComparison.OrdinalIgnoreCase)};
                var chat=Get(id);
                chat.Sources.Add(file);
                if(++chat.Files>1)chat.Issues.Add("多份记录或分片");
                if(file.Compressed)chat.Compressed++;
                chat.Archived|=file.Archived;
                if(shard)chat.Issues.Add("分片归属待核对");
                try{Header(file,chat,token);}
                catch(OperationCanceledException){throw;}
                catch(Exception){unknown++;chat.Issues.Add("文件头未核实");}
            }
        }
        Folder Add(string path,bool inferred){
            Folder root;
            if(roots.TryGetValue(path,out root))return root;
            if(roots.Count>=16384)throw new InvalidDataException();
            root=new Folder{Path=path,Label=Label(path),Status=Status(path),Inferred=inferred};
            roots.Add(path,root);choices.Add(root.Key,root);
            return root;
        }
        IEnumerable<Folder> Ancestors(string path){
            Folder root;
            for(int end=path.Length;end>2;end=path.LastIndexOf('\\',end-1))
                if(roots.TryGetValue(path.Substring(0,end),out root))yield return root;
        }
        void Bind(ProjectSource data,CancellationToken token){
            var byProject=new Dictionary<string,Folder[]>();
            foreach(var p in data.Projects){
                token.ThrowIfCancellationRequested();
                byProject[p.Key]=p.Roots.Select(path=>Add(path,false)).ToArray();
                if(disputed.Contains(p.Key))foreach(var root in byProject[p.Key])
                    root.Warnings.Add("侧栏和索引中的项目目录不同。");
            }
            foreach(var group in byProject.Values.SelectMany(v=>v).GroupBy(x=>x))
                if(group.Count()>1)group.Key.Warnings.Add("多个项目共用此目录。");
            foreach(var id in data.Assigned.Keys)Get(id);
            foreach(var chat in chats.Values){
                token.ThrowIfCancellationRequested();
                if(chat.Headers==0)chat.Issues.Add("缺少可核对的原文");
                if(chat.IndexedArchive.HasValue){
                    if(chat.Files>0 && chat.Archived!=chat.IndexedArchive.Value)chat.Issues.Add("归档位置不一致");
                    if(chat.Files==0)chat.Archived=chat.IndexedArchive.Value;
                }
                if(chat.Cwds.Count>1)chat.Issues.Add("工作目录不一致");
                var matches=new HashSet<Folder>();
                foreach(string path in chat.Cwds){
                    var root=Ancestors(path).FirstOrDefault(x=>!x.Inferred)??Add(path,true);
                    matches.Add(root);
                }
                string key;
                if(data.Assigned.TryGetValue(chat.Id,out key)){
                    var assigned=byProject[key];
                    if(!assigned.Any(matches.Contains)){
                        chat.Issues.Add("项目归属与路径待核对");
                        if(assigned.Length==1)matches.Add(assigned[0]);
                        else foreach(var folder in assigned)folder.Warnings.Add("多目录项目有无法定位的对话。");
                    }
                }else if(data.Loose.Contains(chat.Id))chat.Issues.Add("未归入本地项目");
                if(matches.Count==0)issues++;
                foreach(var root in matches)root.Members.Add(chat);
                if(chat.Parents.Count>1)chat.Issues.Add("多条父引用");
                foreach(string parent in chat.Parents){
                    Chat linked;
                    if(chats.TryGetValue(parent,out linked))linked.Children.Add(chat);
                    else chat.Issues.Add("未找到父对话");
                }
            }
            // Iterative topological pass, including malformed cyclic references.
            var degree=chats.Values.ToDictionary(c=>c,c=>c.Parents.Count(chats.ContainsKey));
            var ready=new Queue<Chat>(degree.Keys.Where(c=>degree[c]==0));
            while(ready.Count>0){
                token.ThrowIfCancellationRequested();
                foreach(var child in ready.Dequeue().Children)if(--degree[child]==0)ready.Enqueue(child);
            }
            foreach(var chat in degree.Keys)if(degree[chat]>0)chat.Issues.Add("父链存在循环引用");
            foreach(var group in roots.Values.GroupBy(x=>Path.GetFileName(x.Path),Paths).Where(g=>g.Count()>1))
                foreach(var root in group)root.Warnings.Add("存在同名目录，请核对完整路径。");
            foreach(var root in roots.Values){
                token.ThrowIfCancellationRequested();
                foreach(var ancestor in Ancestors(root.Path).Skip(1)){
                    root.Warnings.Add("原目录与其他项目嵌套。");
                    ancestor.Warnings.Add("原目录与其他项目嵌套。");
                }
            }
        }
        string IndexStamp(){
            var files=new[]{"state_5.sqlite",ProjectSidebar.Database,ProjectSidebar.JsonFile,"config.toml"};
            return String.Join("|",files.SelectMany(f=>f.EndsWith(".sqlite")?new[]{f,f+"-wal",f+"-journal"}:new[]{f})
                .Select(name=>{
                    var info=new FileInfo(Path.Combine(home,name));
                    return info.Exists?info.Length+"/"+info.LastWriteTimeUtc.Ticks:"";
                }));
        }
        void RefreshSnapshot(){
            if(!changed && IndexStamp()!=initialStamp){
                changed=true;
                warning="项目索引或设置已变化。当前显示上次扫描结果，请重新扫描。";
            }
        }
        static void CheckFiles(Chat chat){
            foreach(var file in chat.Sources){
                try{file.CheckUnchanged();}
                catch(Exception){chat.Issues.Add("文件已变化，请重新扫描");}
            }
        }
        internal ProjectPreview(string source,CancellationToken token,Action<string> progress){
            token.ThrowIfCancellationRequested();
            home=source;
            HistorySources.CheckDirectory(home,home);
            if(!Directory.Exists(home))throw new DirectoryNotFoundException();
            initialStamp=IndexStamp();
            progress("正在核对项目和本机索引…");
            var data=ProjectSource.Read(home,home,token,this);
            progress("正在读取会话文件头…");
            Scan(token,progress);
            progress("正在核对项目路径和关联对话…");
            Bind(data,token);
            token.ThrowIfCancellationRequested();
            if(issues+data.Issues>0){
                warning=skipped.Count==0?"部分项目或索引无法核实":"已跳过"+String.Join("、",skipped);
                warning+="，结果可能不全。";
                if(skipped.Any(s=>s!="自定义数据库"))warning+="请正常退出 Codex 后重试，保留数据库和日志。";
            }
        }
        static int PageNumber(int page,int count){return Math.Max(0,Math.Min(page,Math.Max(0,(count-1)/20)));}
        internal object Page(string filter,int page){
            RefreshSnapshot();
            selected=null;candidate=null;rows.Clear();ordered=null;
            var query=(filter??"").Trim();
            var results=roots.Values.Where(f=>f.Label.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0)
                .OrderBy(f=>f.Label,Paths).ThenBy(f=>f.Path,Paths).ToArray();
            page=PageNumber(page,results.Length);
            return new{items=results.Skip(page*20).Take(20).Select(f=>new{key=f.Key,label=f.Label,
                status=f.Status,count=f.Members.Count,conflicts=f.Warnings.Count+f.Members.Count(c=>c.Issues.Count!=0)}).ToArray(),page,total=results.Length,unknown,warning};
        }
        void Related(HashSet<Chat> visible,bool up,CancellationToken token){
            var seen=new HashSet<Chat>(selected.Members);
            var queue=new Queue<Chat>(seen);
            while(queue.Count>0){
                token.ThrowIfCancellationRequested();
                var chat=queue.Dequeue();
                IEnumerable<Chat> next=up?chat.Parents.Where(chats.ContainsKey).Select(id=>chats[id]):chat.Children;
                foreach(var c in next)if(seen.Add(c)){visible.Add(c);queue.Enqueue(c);}
            }
        }
        internal object Select(string key,CancellationToken token){
            selected=choices[key];candidate=null;rows.Clear();
            var visible=new HashSet<Chat>(selected.Members);
            Related(visible,true,token);Related(visible,false,token);
            foreach(var chat in visible)rows.Add(chat.Key,chat);
            ordered=visible.OrderByDescending(selected.Members.Contains).ThenBy(c=>c.Id,StringComparer.Ordinal).ToArray();
            return Detail(key,0,token);
        }
        internal void Require(string key){
            if(selected==null || selected.Key!=key)throw new InvalidDataException();
        }
        internal object Pick(string key,string path,CancellationToken token){
            Require(key);
            string clean=Clean(path);
            if(clean==null)throw new InvalidDataException();
            candidate=clean;
            return Detail(key,0,token);
        }
        internal object Detail(string key,int page,CancellationToken token){
            Require(key);
            RefreshSnapshot();
            selected.Status=Status(selected.Path);
            var warnings=new List<string>(selected.Warnings);
            string target="";
            if(candidate!=null){
                target=Status(candidate);
                if(target!="已存在")warnings.Add("候选目录不可用或无法核对。");
                if(Paths.Equals(candidate,selected.Path))warnings.Add("与原目录相同，大小写差异不改变路径。");
                else if(LocalProject.Inside(candidate,selected.Path) || LocalProject.Inside(selected.Path,candidate))
                    warnings.Add("候选目录与原目录重叠。");
                if(roots.Values.Any(f=>f!=selected && (LocalProject.Inside(f.Path,candidate) || LocalProject.Inside(candidate,f.Path))))
                    warnings.Add("候选目录与其他项目重叠。");
                if(LocalProject.Inside(candidate,home) || LocalProject.Inside(home,candidate) ||
                    LocalProject.Inside(candidate,IO.Root) || LocalProject.Inside(IO.Root,candidate))
                    warnings.Add("候选目录与本机记录或启动器数据重叠。");
            }
            foreach(var chat in ordered){
                token.ThrowIfCancellationRequested();
                CheckFiles(chat);
            }
            int conflicts=warnings.Count+ordered.Count(c=>c.Issues.Count>0);
            if(selected.Inferred)warnings.Add("根据会话工作目录推测，未确认项目归属。");
            if(warning!="")warnings.Add(warning);
            if(unknown>0)warnings.Add("有 "+unknown+" 个文件未识别，关联范围可能不全。");
            page=PageNumber(page,ordered.Length);
            var items=ordered.Skip(page*20).Take(20).Select(c=>new{key=c.Key,code=c.Code,
                parent=c.Parents.Count==1?c.Parents.First().Substring(28):"",children=c.Children.Count,
                relation=selected.Members.Contains(c)?"直接关联":"父子关联",compressed=c.Compressed,archived=c.Archived,
                issue=String.Join("、",c.Issues)}).ToArray();
            return new{key,label=selected.Label,status=selected.Status,candidate=candidate==null?"":Label(candidate),
                candidateStatus=target,affected=selected.Members.Count,related=ordered.Length-selected.Members.Count,
                compressed=ordered.Sum(c=>c.Compressed),archived=ordered.Count(c=>c.Archived),conflicts,
                warnings=warnings.ToArray(),items,page,total=ordered.Length};
        }
        internal string LocalPaths(string key){
            if(selected==null)throw new InvalidDataException();
            RefreshSnapshot();
            string message="原目录\r\n"+selected.Path+"\r\n\r\n候选目录\r\n"+(candidate??"尚未选择");
            if(key!=selected.Key){
                var chat=rows[key];
                CheckFiles(chat);
                foreach(var cwd in chat.Cwds.Take(5)){
                    message+="\r\n\r\n记录的工作目录\r\n"+cwd;
                    if(candidate!=null && !changed && chat.Issues.Count==0 && chat.Cwds.Count==1 &&
                        selected.Members.Contains(chat) && LocalProject.Inside(cwd,selected.Path))
                        message+="\r\n预计工作目录\r\n"+candidate+cwd.Substring(selected.Path.Length);
                    else if(candidate!=null)message+="\r\n无法唯一对应或仅作关联参考。";
                }
                if(chat.Cwds.Count==0)message+="\r\n\r\n未找到可核对的工作目录。";
                if(chat.Cwds.Count>5)message+="\r\n仅列出前五个工作目录。";
            }
            if(changed)message+="\r\n\r\n索引或设置已变化，请重新扫描。";
            return message+"\r\n\r\n只读预览，未移动文件。请勿分享私人路径。";
        }
    }
}
