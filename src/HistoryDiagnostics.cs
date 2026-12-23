// SPDX-License-Identifier: AGPL-3.0-only
// No settings changes, provider selection, import or RPC against a source home.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AIWhale {
    internal sealed class DiagnosticCatalog {
        internal readonly string Home;
        internal readonly Dictionary<string,HistoryFile> Files=new Dictionary<string,HistoryFile>();
        internal readonly HashSet<string> Ambiguous=new HashSet<string>();
        internal readonly Dictionary<string,string> Choices=new Dictionary<string,string>();
        internal int Unknown;
        internal DiagnosticCatalog(string home,CancellationToken token){
            Home=home;
            HistorySources.CheckDirectory(home,home);
            if(!Directory.Exists(home))throw new DirectoryNotFoundException();
            foreach(var path in HistorySync.Discover(home,home,token)){
                if(Files.Count+Unknown>=50000)throw new InvalidDataException();
                var name=Path.GetFileName(path);
                var match=HistorySync.FilePattern.Match(name);
                if(!match.Success){
                    Unknown++;
                    foreach(Match part in Regex.Matches(name,@"(?i)[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}"))
                        Ambiguous.Add(part.Value.ToLowerInvariant());
                    continue;
                }
                string id=match.Groups["id"].Value;
                if(Files.ContainsKey(id)){Ambiguous.Add(id);continue;}
                var entry=new HistoryFile{Id=id,ReadOnlyRoot=home,Home=home,PathName=path,
                    Archived=path.StartsWith(Path.Combine(home,"archived_sessions")+"\\",StringComparison.OrdinalIgnoreCase),
                    Compressed=match.Groups["zip"].Success};
                entry.Refresh();
                Files.Add(id,entry);
                Choices.Add(Guid.NewGuid().ToString("N"),id);
            }
        }
        internal object Page(string filter,int page){
            filter=(filter??"").Trim();
            bool exact=HistorySync.ValidId(filter.ToLowerInvariant());
            var list=Choices.Where(kv=>!exact || String.Equals(kv.Value,filter,StringComparison.OrdinalIgnoreCase)).Select(kv=>{
                var f=Files[kv.Value];
                return new {key=kv.Key,code=f.Id.Substring(28),date=new DateTime(f.Modified,DateTimeKind.Utc)
                    .ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),archive=f.Archived,zip=f.Compressed,
                    conflict=Ambiguous.Contains(f.Id)};
            }).Where(x=>exact || x.date.Contains(filter) || x.code.IndexOf(filter,StringComparison.OrdinalIgnoreCase)>=0)
              .OrderByDescending(x=>x.date).ThenBy(x=>x.code).ToArray();
            page=Math.Max(0,Math.Min(page,Math.Max(0,(list.Length-1)/50)));
            return new {items=list.Skip(page*50).Take(50).ToArray(),page,total=list.Length,unknown=Unknown};
        }
        internal HistoryFile Require(string id){
            HistoryFile f;
            if(Ambiguous.Contains(id))throw new ReadIssue("RAW_AMBIGUOUS","有同名副本或未知分片","保留全部副本，核对当前和旧版目录。");
            if(!Files.TryGetValue(id,out f))throw new ReadIssue("PARENT_MISSING","没有找到父记录","请核对原始目录和旧版目录。当前分支的消息单独列出。");
            ReadIssue.VerifyStamp(f);
            return f;
        }
    }

    // Error text crossing the bridge must come from this application. JSON
    // exceptions and OS error messages may contain source data or full paths.
    internal sealed class ReadIssue : Exception {
        internal readonly string Code,Reason,Advice;
        internal long Line;
        internal ReadIssue(string code,string reason,string advice="请保留原始文件。可复制匿名摘要反馈，暂勿导入或修复。"){
            Code=code;Reason=reason;Advice=advice;
        }
        internal static ReadIssue Changed(){
            return new ReadIssue("CHANGED","文件已变化或移走","请重新选择目录，刷新列表后再检查。");
        }
        internal static void VerifyStamp(HistoryFile file){
            try{file.CheckUnchanged();}
            catch(IOException ex){
                if((ex.HResult&65535)==32 || (ex.HResult&65535)==33)throw From(ex);
                throw Changed();
            }
        }
        internal static Exception LineError(HistoryFile.LineFault fault){
            switch(fault){
                case HistoryFile.LineFault.Empty:return new ReadIssue("RAW_EMPTY","文件为空");
                case HistoryFile.LineFault.Incomplete:return new ReadIssue("RAW_TAIL","末行没有完整结束","请保留文件，确认写入结束后重新检查，勿手动截断。");
                case HistoryFile.LineFault.TooLong:return new ReadIssue("RAW_LIMIT","单行超过 8 MiB 的检查上限");
                default:return new ReadIssue("RAW_LIMIT","文件超过检查上限");
            }
        }
        internal static ReadIssue From(Exception ex){
            if(ex is ReadIssue)return (ReadIssue)ex;
            if(ex is OperationCanceledException)return new ReadIssue("RAW_TIMEOUT","读取超过 30 秒","请在本机磁盘上重试，保留原目录。");
            if(ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                return new ReadIssue("RAW_ACCESS","没有读取权限","请用创建这份记录的 Windows 账号检查。");
            if(ex is FileNotFoundException || ex is DirectoryNotFoundException)return Changed();
            if(ex is IOException){
                int error=ex.HResult&65535;
                if(error==32 || error==33)return new ReadIssue("RAW_LOCKED","文件正被占用","请确认 Codex 和其他同步工具已停止写入，再重新检查。");
                return new ReadIssue("RAW_IO","磁盘读取失败","请确认文件在本机可用，检查磁盘和权限。");
            }
            if(ex is System.Text.DecoderFallbackException)return new ReadIssue("RAW_ENCODING","这一行无法按 UTF-8 读取");
            if(ex is JsonException)return new ReadIssue("RAW_JSON","这一行的 JSON 无法解析");
            if(ex is InvalidDataException)return new ReadIssue("RAW_PATH","文件或目录未通过本机安全检查");
            return new ReadIssue("RAW_FORMAT","记录字段或格式暂不支持");
        }
        internal void Apply(DiagnosticReport report,int depth){
            report.ParentReadFailed=depth>0;
            string where=depth==0?"本段":"第 "+depth+" 层父记录";
            if(Line>0)where+="第 "+Line+" 行";
            report.raw=(depth==0?"":report.raw+"；")+where+" · "+Reason;
            report.Set(Code,depth==0?"这份记录未读完":"本段已读取，继承记录未核实",Advice);
        }
    }

    // This is the only diagnostic result sent to the WebView. No raw errors,
    // file names, thread IDs, message text or installation details.
    internal sealed partial class DiagnosticReport {
        public string raw {get;set;}
        public string index {get;set;}
        public string paging {get;set;}
        public string project {get;set;}
        public string conclusion {get;set;}
        public string advice {get;set;}
        public string code {get;private set;}
        internal bool IndexedAnswers;
        public string summary {get{return "AI Whale "+Build.Version+" · "+code+"\n记录："+raw+
            "\n索引："+index+"\n模拟分页："+paging+"\n项目："+project+"\n"+conclusion+"。"+advice;}}
        internal DiagnosticReport(){
            raw="未读完";index="未检查";paging="未检查";project="未知";
            Set("RAW_INCOMPLETE","检查未完成","请保留原始文件。");
        }
        internal void Set(string status,string title,string next){code=status;conclusion=title;advice=next;}
    }

    internal static class HistoryDiagnostics {
        internal sealed class Turn {
            internal readonly Dictionary<string,string> Items=new Dictionary<string,string>();
            internal readonly Dictionary<string,string> Digests=new Dictionary<string,string>();
            internal int UserEvents,AgentEvents,UserResponses,AgentResponses;
            internal bool FinalText;
            internal int Count(string kind){return Items.Values.Count(v=>v==kind);}
            internal int UserFallback {get{return Math.Max(UserEvents,UserResponses);}}
            internal int AgentFallback {get{return Math.Max(Math.Max(AgentEvents,AgentResponses),FinalText?1:0);}}
            internal int Users {get{int n=Count("userMessage");return n>0?n:UserFallback;}}
            internal int Replies {get{int n=Count("agentMessage");return n>0?n:AgentFallback;}}
            internal bool ExtraResponses {get{return UserFallback>Count("userMessage") || AgentFallback>Count("agentMessage");}}
        }
        internal sealed class Segment {
            internal readonly Dictionary<string,Turn> Turns=new Dictionary<string,Turn>();
            internal readonly HashSet<string> Tools=new HashSet<string>();
            internal long Bytes,Next;
            internal bool Paged,Uncertain;
            internal int Compactions,Aborts,Metadata,Unbound,UnboundAgents;
            internal long Lines,UnknownAt;
            internal string Parent,Cwd;
            internal long ParentEnd,ParentBytes;
            // Some replays include extra response_item user context, and
            // assistant mirrors can reference a turn outside this branch.
            // Prefer stable item IDs across the segment, per role. Legacy
            // files may have a response stream only for one of the roles.
            internal int UserItems {get{return Turns.Values.Sum(t=>t.Count("userMessage"));}}
            internal int AgentItems {get{return Turns.Values.Sum(t=>t.Count("agentMessage"));}}
            internal int Users {get{int n=UserItems;return n>0?n:Turns.Values.Sum(t=>t.UserFallback);}}
            internal int Replies {get{int n=AgentItems;return n>0?n:Turns.Values.Sum(t=>t.AgentFallback);}}
            internal bool HasMirrors {get{return Unbound>0 || Turns.Values.Any(t=>t.ExtraResponses);}}
            internal bool Comparable {get{return Paged && !Uncertain && UnknownAt==0 && Turns.Count>0 &&
                Users==UserItems && Replies==AgentItems;}}
            internal string Counts {get{return Format(Turns.Count,Users,Replies);}}
            internal string Detail(HistoryFile file){
                string result=Counts+" · 工具 "+Tools.Count+(file.Compressed?" · 压缩":"")+(file.Archived?" · 归档":"");
                if(Compactions!=0)result+=" · 上下文压缩 "+Compactions;
                if(Aborts!=0)result+=" · 中断 "+Aborts;
                if(HasMirrors)result+="；"+(Users!=UserItems || Replies!=AgentItems?"部分按旧版事件估算":"按消息标识计数，未重复累计响应流");
                if(Unbound>0)result+=" · 未关联响应 "+Unbound;
                return result;
            }
        }
        internal static string Format(int turns,int users,int answers){
            return turns+" 轮 · 提问 "+users+" · 回复 "+answers;
        }
        static string Key(JToken value){
            string id=value!=null && value.Type==JTokenType.String?(string)value:null;
            if(String.IsNullOrWhiteSpace(id) || id.Length>512 || id.Any(Char.IsControl))throw new ReadIssue("RAW_FIELD","缺少或无法识别必要字段");
            return id;
        }
        static void Event(Segment part,JObject row,string id,ref string active){
            var p=row["payload"] as JObject;
            string type=(string)row["type"];
            // These are top-level records in desktop rollouts, not messages.
            // Read() still verifies their ordinal and includes their byte length.
            if(type=="world_state" || type=="token_usage_record" || type=="inter_agent_communication_metadata"){
                part.Metadata++;
                return;
            }
            if(type=="compacted"){part.Compactions++;return;}
            if(type=="turn_context")return;
            if(String.IsNullOrWhiteSpace(type))throw new ReadIssue("RAW_FIELD","事件缺少类型");
            if(type!="event_msg" && type!="response_item"){
                if(part.UnknownAt==0)part.UnknownAt=part.Lines+1;
                return;
            }
            if(p==null)throw new ReadIssue("RAW_FIELD","事件结构无法识别");
            string kind=Key(p["type"]);
            if(type=="event_msg" && (kind=="task_started" || kind=="turn_started")){
                active=Key(p["turn_id"]);
                if(part.Turns.Count>=100000)throw new ReadIssue("RAW_LIMIT","轮次超过 100,000 的检查上限");
                if(part.Turns.ContainsKey(active))throw new ReadIssue("RAW_TURN","出现重复的轮次起点");
                part.Turns.Add(active,new Turn());
                return;
            }
            if(type=="event_msg" && kind=="turn_aborted"){part.Aborts++;return;}
            if(type=="event_msg" && kind=="context_compacted"){part.Compactions++;return;}
            if(type=="event_msg" && (kind=="thread_rolled_back" || kind=="agent_message_delta"))part.Uncertain=true;
            if(type=="response_item" && (kind=="function_call" || kind=="custom_tool_call")){
                if(p["call_id"]!=null)part.Tools.Add(Key(p["call_id"]));
                return;
            }
            if(type=="response_item" && (kind!="message" || ((string)p["role"]!="user" && (string)p["role"]!="assistant"))){
                if((string)p["role"]=="assistant")part.Uncertain=true;
                return;
            }
            if(type=="event_msg" && kind!="item_completed" && kind!="user_message" && kind!="agent_message" &&
               kind!="task_complete" && kind!="turn_complete")return;
            string turn=(string)p["turn_id"]??(string)p.SelectToken("internal_chat_message_metadata_passthrough.turn_id")??active;
            Turn t;
            if(turn==null || !part.Turns.TryGetValue(turn,out t)){
                if(type=="response_item"){
                    part.Unbound++;
                    if((string)p["role"]=="assistant")part.UnboundAgents++;
                }else part.Uncertain=true;
                return;
            }
            if(type=="response_item"){
                if((string)p["role"]=="user")t.UserResponses++;else t.AgentResponses++;
            }else if(kind=="user_message")t.UserEvents++;
            else if(kind=="agent_message")t.AgentEvents++;
            else if(kind=="task_complete" || kind=="turn_complete"){
                t.FinalText=!String.IsNullOrEmpty((string)p["last_agent_message"]);
            }else{
                if(p["thread_id"]!=null && (string)p["thread_id"]!=id)throw new ReadIssue("RAW_ID","消息所属对话与文件不一致");
                var item=p["item"] as JObject;
                if(item==null)throw new ReadIssue("RAW_FIELD","消息事件缺少内容结构");
                string role=Key(item["type"]);
                if(role!="UserMessage" && role!="AgentMessage" && role!="userMessage" && role!="agentMessage"){
                    if(role.IndexOf("ToolCall",StringComparison.OrdinalIgnoreCase)>=0 ||
                       role=="CommandExecution")part.Tools.Add(Key(item["id"]));
                    else if(role.IndexOf("message",StringComparison.OrdinalIgnoreCase)>=0)part.Uncertain=true;
                    return;
                }
                string key=Key(item["id"]),value=Char.ToLowerInvariant(role[0])+role.Substring(1);
                string old;
                string digest=IO.Hash(IO.Utf8.GetBytes(item.ToString(Formatting.None)));
                if(t.Digests.TryGetValue(key,out old) && old!=digest)throw new ReadIssue("RAW_CONFLICT","同一消息标识对应不同记录");
                t.Digests[key]=digest;
                t.Items[key]=value;
            }
        }
        static Segment Read(HistoryFile file,long until,long expected,CancellationToken token){
            var part=new Segment();
            using(var source=HistoryFile.Open(file.PathName,false,file.ReadOnlyRoot)){
                try{
                    using(var decoder=file.Compressed?new HistoryZstd(source):null){
                        ParseRecords((Stream)decoder??source,part,file.Id,until,token);
                    }
                }catch(Exception ex){
                    var issue=file.Compressed && (ex is InvalidDataException || ex is DllNotFoundException ||
                        ex is BadImageFormatException || ex is EntryPointNotFoundException)
                        ?new ReadIssue("RAW_ZSTD","无法解压记录","请完整解压启动器便携包，保留原始压缩记录。")
                        :ReadIssue.From(ex);
                    issue.Line=part.Lines+1;
                    throw issue;
                }
            }
            if(until>0 && (part.Bytes!=until || part.Next!=expected))throw new ReadIssue("PARENT_BOUNDARY","分支与父记录的引用位置不一致");
            ReadIssue.VerifyStamp(file);
            return part;
        }
        static void ParseRecords(Stream input,Segment part,string id,long until,CancellationToken token){
            var settings=new JsonLoadSettings{DuplicatePropertyNameHandling=DuplicatePropertyNameHandling.Error};
            string active=null;
            foreach(var line in HistoryFile.Lines(input,token,ReadIssue.LineError,8*1024*1024)){
                token.ThrowIfCancellationRequested();
                if(part.Bytes+line.Length>512L*1024*1024)throw new ReadIssue("RAW_LIMIT","单段超过 512 MiB 的检查上限");
                string text=IO.Utf8.GetString(line);
                if(part.Lines==0)text=text.TrimStart('\uFEFF');
                var row=JObject.Parse(text,settings);
                var ordinal=(long?)row["ordinal"];
                if(part.Bytes==0){
                    var p=row["payload"] as JObject;
                    if((string)row["type"]!="session_meta" || p==null)throw new ReadIssue("RAW_HEADER","未识别到对话文件头");
                    if(Key(p["id"])!=id)throw new ReadIssue("RAW_ID","文件头与会话标识不一致");
                    part.Paged=(string)p["history_mode"]=="paginated";
                    part.Cwd=(string)p["cwd"];
                    var link=p["history_base"];
                    if(link!=null && link.Type!=JTokenType.Null){
                        part.Parent=Key(link["thread_id"]);
                        part.Next=part.ParentEnd=(long)link["end_ordinal_exclusive"];
                        part.ParentBytes=(long)link["end_byte_offset"];
                        if(!HistorySync.ValidId(part.Parent) || part.ParentBytes<=0 || part.Next<=0)
                            throw new ReadIssue("PARENT_LINK","父记录引用格式无法识别");
                    }
                }else Event(part,row,id,ref active);
                if((part.Paged || ordinal.HasValue) && ordinal!=part.Next)
                    throw new ReadIssue("RAW_ORDINAL","记录序号缺失或不连续");
                part.Next=checked(part.Next+1);
                part.Bytes+=line.Length;
                part.Lines++;
                if(until>0 && part.Bytes>=until)break;
            }
        }
        static string Project(string cwd){
            try{
                if(String.IsNullOrEmpty(cwd) || !Regex.IsMatch(cwd,@"^[a-zA-Z]:\\") || cwd.IndexOf(':',2)>=0)return "路径未知或非本地";
                string path=Path.GetFullPath(cwd);
                if(new DriveInfo(Path.GetPathRoot(path)).DriveType!=DriveType.Fixed)return "未探测非固定磁盘";
                // Stop before following junctions or mounted network resources.
                string current=Path.GetPathRoot(path);
                foreach(var name in path.Substring(current.Length).Split('\\')){
                    current=Path.Combine(current,name);
                    if((File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)return "路径包含链接，未跟随";
                }
                return Directory.Exists(path)?"本机目录可访问":"目录不存在或不可访问";
            }catch{return "目录不存在或不可访问";}
        }
        internal static DiagnosticReport Check(DiagnosticCatalog catalog,string choice,Func<string> trustedCli,
                                                Action<string> progress,CancellationToken stop){
            string id;
            if(!catalog.Choices.TryGetValue(choice,out id))throw new InvalidDataException();
            var report=new DiagnosticReport();
            var chain=new List<HistoryFile>();
            var segments=new List<Segment>();
            try{
                progress("读取原始记录和分支…");
                using(var budget=CancellationTokenSource.CreateLinkedTokenSource(stop)){
                    budget.CancelAfter(30000);
                    string key=id;
                    long end=0,bytes=0;
                    while(key!=null){
                        budget.Token.ThrowIfCancellationRequested();
                        if(chain.Count>=16)throw new ReadIssue("PARENT_DEPTH","超过 16 段的检查上限");
                        if(chain.Any(x=>x.Id==key))throw new ReadIssue("PARENT_CYCLE","检测到循环引用");
                        var file=catalog.Require(key);
                        var segment=Read(file,bytes,end,budget.Token);
                        chain.Add(file);
                        segments.Add(segment);
                        key=segment.Parent;end=segment.ParentEnd;bytes=segment.ParentBytes;
                        if(segments.Count==1){
                            report.project=Project(segment.Cwd);
                            report.raw=segment.Detail(file);
                        }
                    }
                    if(segments.Count>1)report.raw+="；另继承 "+Format(segments.Skip(1).Sum(x=>x.Turns.Count),
                        segments.Skip(1).Sum(x=>x.Users),segments.Skip(1).Sum(x=>x.Replies));
                }
            }catch(Exception ex){
                stop.ThrowIfCancellationRequested();
                ReadIssue.From(ex).Apply(report,segments.Count);
                if(segments.Count==0)return report;
            }
            var source=segments[0];
            bool parentFailed=segments.Last().Parent!=null;
            int unsupported=segments.FindIndex(s=>s.UnknownAt>0);
            bool uncertain=segments.Any(s=>s.Uncertain || (s.UnboundAgents>0 && s.AgentItems==0));
            progress("只读核对本机轮次和消息引用…");
            string status="INDEX_UNKNOWN";
            using(var budget=CancellationTokenSource.CreateLinkedTokenSource(stop)){
                budget.CancelAfter(30000);
                try{status=ProjectReader.DiagnoseIndex(catalog.Home,id,source,report,budget.Token);}
                catch(Exception ex){
                    stop.ThrowIfCancellationRequested();
                    if(ex is OperationCanceledException){status="INDEX_TIMEOUT";report.index="索引读取超过 30 秒";}
                    else if(ex is InvalidDataException){status="INDEX_SCHEMA";report.index="无法验证索引结构或记录范围";}
                    else if(ex is Notice){status="INDEX_CONFIG";report.index="无法确认当前配置的存储位置";}
                    else if(ReadIssue.From(ex).Code=="RAW_LOCKED"){status="INDEX_LOCKED";report.index="消息库正被占用，停止写入后再检查";}
                    else if(ReadIssue.From(ex).Code=="RAW_ACCESS"){status="INDEX_ACCESS";report.index="没有读取消息库的权限";}
                    else report.index="无法取得只读视图，未改动消息库";
                }
            }
            stop.ThrowIfCancellationRequested();
            int pairs=source.Turns.Count;
            if(parentFailed || unsupported>=0)report.paging="跳过，记录未完全核实";
            else if(source.Comparable && !source.HasMirrors && pairs<=500 && source.Turns.Values.All(x=>x.Users==1 && x.Replies==1)){
                progress("在隔离目录测试模拟分页…");
                using(var budget=CancellationTokenSource.CreateLinkedTokenSource(stop)){
                    budget.CancelAfter(30000);
                    try{
                        string cli=trustedCli();
                        if(String.IsNullOrEmpty(cli))report.paging="跳过，未确认已注册的内置 Codex CLI";
                        else report.paging=CodexAppServer.ProbePages(cli,pairs,budget.Token);
                    }catch(Exception){stop.ThrowIfCancellationRequested();report.paging="未完成，版本不兼容、超时或隔离失败";}
                }
            }else report.paging="跳过，仅模拟 1–500 轮标准问答";
            stop.ThrowIfCancellationRequested();
            try{foreach(var file in chain)file.CheckUnchanged();}
            catch{report.Set("CHANGED","检查期间文件有变化","请退出 Codex 后重新检查。");return report;}
            report.RecordSegments(segments);
            if(parentFailed)return report;
            if(unsupported>=0){
                report.raw+="；"+(unsupported==0?"本段":"第 "+unsupported+" 层父记录")+"第 "+segments[unsupported].UnknownAt+" 行有未识别事件";
                report.Set("RAW_UNSUPPORTED","部分事件暂不支持","仅统计可识别的消息。请保留文件并反馈匿名摘要。");
            }else if(uncertain || source.Turns.Count==0 || segments.Sum(x=>x.Users)==0){
                report.Set("RAW_PARTIAL","部分事件无法归入轮次","请核对原版记录，当前数字只包含可识别的事件。");
            }else if(segments.Sum(x=>x.Replies)==0 && report.IndexedAnswers){
                report.Set("INDEX_CONFLICT","索引有回复，原始记录未能对应","请核对所选目录，保留原文、索引和其他副本。");
            }else if(segments.Sum(x=>x.Replies)==0 && segments.Any(s=>s.Aborts>0 || s.Compactions>0)){
                report.Set("RAW_PARTIAL","未识别到回复，存在中断或压缩事件","请核对原版记录，不据此判断原文丢失。");
            }else if(segments.Sum(x=>x.Replies)==0){
                report.Set("NO_REPLY","这份本机记录未找到回复","请核对原版、旧版目录或其他电脑。重建索引无法补出原文。");
            }else if(status=="INDEX_GAP"){
                report.Set(status,"原文有回复，发现索引缺项","请保留原始目录和备份，本次没有修复或导入。");
            }else if(status!="MATCH"){
                report.Set(status,"找到了回复，索引尚无法确认","请查看本段索引的提示，保留当前目录和其他副本。");
            }else if(source.HasMirrors){
                report.Set("INDEX_PARTIAL","已识别消息与索引相符，响应流未完全对应","回复数包含进度消息，无法据此判断窗口显示是否完整。");
            }else if(report.paging.StartsWith("不完整")){
                report.Set("PAGE_GAP","模拟分页返回不全","记录桌面端版本并检查兼容性，模拟结果无法证明窗口故障。");
            }else{
                report.Set("MATCH","本段原文与索引引用相符","若窗口仍缺消息，请核对实际运行版本、目录和原版显示。");
            }
            return report;
        }
    }
}
