// SPDX-License-Identifier: AGPL-3.0-only
// Explicit local export only. No app-server, attachments, index writes or WebView text.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace AIWhale {
    internal sealed class MarkdownExport {
        sealed class Message {
            internal bool User,Attachment;
            internal int Rank;
            internal string Text;
        }
        sealed class Turn {
            internal readonly List<Message> Events=new List<Message>();
            internal readonly Dictionary<string,string> Completed=new Dictionary<string,string>();
            internal bool Aborted,Deltas,ExtraFiles;
            // Prefer completed items, then visible legacy events, then response
            // mirrors, then a final-message fallback. Never dedupe just by text.
            internal void SelectMessages(HashSet<string> warnings){
                var selected=new HashSet<Message>();
                foreach(var role in Events.GroupBy(m=>m.User)){
                    int rank=role.Max(m=>m.Rank);
                    var primary=role.Where(m=>m.Rank==rank).ToArray();
                    var seen=new HashSet<string>(primary.Select(m=>m.Text),StringComparer.Ordinal);
                    selected.UnionWith(primary);
                    // Some versions persist progress as an AgentMessage but
                    // put the actual answer only on the completion event.
                    if(!role.Key)foreach(var final in role.Where(m=>m.Rank==1))
                        if(seen.Add(final.Text))selected.Add(final);
                    if(role.Any(m=>m.Rank<rank && m.Rank>1 && !String.IsNullOrWhiteSpace(m.Text) && !seen.Contains(m.Text)))
                        warnings.Add("同轮消息的不同记录未能完全对应，已优先保留可识别的消息。");
                    if(!primary.Any(m=>m.Attachment) && role.Any(m=>m.Attachment)){
                        if(primary.Length==1)primary[0].Attachment=true;
                        else ExtraFiles=true;
                    }
                }
                Events.RemoveAll(m=>!selected.Contains(m));
                if(Deltas && !Events.Any(m=>!m.User))
                    warnings.Add("部分回复只有流式片段，未找到可核对的完整消息。");
            }
        }
        sealed class Part {
            internal string Parent;
            internal long End,Boundary;
            internal bool Fork;
            internal readonly List<Turn> Turns=new List<Turn>();
            readonly Dictionary<string,Turn> known=new Dictionary<string,Turn>();
            Turn active;
            internal void Start(string id){
                if(id!=null && known.ContainsKey(id))throw new InvalidDataException();
                if(Turns.Count>=100000)throw new InvalidDataException();
                active=new Turn();Turns.Add(active);
                if(id!=null)known.Add(id,active);
            }
            internal Turn Find(string id){
                Turn turn;
                if(id!=null && known.TryGetValue(id,out turn))return turn;
                if(id!=null || active==null)Start(id);
                return active;
            }
        }
        readonly List<Part> parts=new List<Part>();
        readonly List<HistoryFile> sources=new List<HistoryFile>();
        readonly List<FileStream> handles=new List<FileStream>();
        readonly HashSet<string> warnings=new HashSet<string>();
        readonly CancellationToken stop;
        long totalBytes,textSize;
        int events;
        internal int Count {get;private set;}
        internal int Number {get;private set;}
        internal bool Partial {get{return warnings.Count!=0;}}
        internal bool Attachments {get;private set;}
        MarkdownExport(CancellationToken token){stop=token;}
        static string Str(JToken v){return v!=null && v.Type==JTokenType.String?(string)v:null;}
        static bool Set(JToken v){return v!=null && v.Type!=JTokenType.Null;}
        static long Integer(JToken value){
            long n;
            if(value==null || value.Type!=JTokenType.Integer || !Int64.TryParse(value.ToString(),out n) || n<0)
                throw new InvalidDataException();
            return n;
        }
        static bool Files(JObject p){
            foreach(string name in new[]{"images","local_images","localImages","file_ids","fileIds","files","attachments","local_audio","localAudio"}){
                var value=p[name];
                if(Set(value) && (!(value is JArray) || value.HasValues))return true;
            }
            return false;
        }
        static bool Context(string text){
            if(text==null)return false;
            var value=text.TrimStart();
            return new[]{"<environment_context>","<turn_aborted>","<user_instructions>","<app-context>",
                "<permissions instructions>","<collaboration_mode>","<subagent_notification>","# AGENTS.md instructions for "}
                .Any(prefix=>value.StartsWith(prefix,StringComparison.OrdinalIgnoreCase));
        }
        // Codex may wrap an attachment with input_text labels that contain
        // local paths, including when the file could not be opened.
        static bool MediaLabel(string text){
            if(String.IsNullOrWhiteSpace(text))return false;
            var label=text.Trim();
            return label=="<image>" || label=="</image>" || label=="<audio>" || label=="</audio>" ||
                ((label.StartsWith("<image name=",StringComparison.Ordinal) ||
                  label.StartsWith("<audio name=",StringComparison.Ordinal)) && label.EndsWith(">",StringComparison.Ordinal)) ||
                label.StartsWith("Codex could not read the local image at ",StringComparison.Ordinal) ||
                label.StartsWith("Codex could not read the local audio at ",StringComparison.Ordinal) ||
                label.StartsWith("Codex cannot attach image at ",StringComparison.Ordinal);
        }
        string Content(JObject item,Message message,bool mirror){
            var value=item["content"];
            if(value==null)return Str(item["text"]);
            if(value.Type==JTokenType.String)return Str(value);
            var items=value as JArray;
            if(items==null)return null;
            var text=new StringBuilder();
            foreach(var entry in items){
                stop.ThrowIfCancellationRequested();
                var part=entry as JObject;
                string type=part==null?"":(Str(part["type"])??"").ToLowerInvariant();
                switch(type){
                    case "text": case "input_text": case "output_text":
                        var s=Str(part["text"]);
                        if(s==null){warnings.Add("有文字片段无法识别。");break;}
                        if(mirror && message.User && MediaLabel(s)){message.Attachment=true;continue;}
                        if(mirror && message.User && Context(s))continue;
                        if(text.Length>0)text.Append('\n');
                        text.Append(s);
                        break;
                    case "image": case "image_url": case "input_image": case "output_image":
                    case "audio": case "input_audio": case "local_audio": case "localaudio":
                    case "localimage": case "local_image": case "input_file": case "file": case "attachment":
                        message.Attachment=true;break;
                    default:warnings.Add("已跳过无法识别的消息片段。");break;
                }
            }
            return text.ToString();
        }
        void Event(Part part,JObject row,string thread){
            string type=Str(row["type"]);
            if(type=="turn_context" || type=="world_state" || type=="token_usage_record" ||
               type=="inter_agent_communication_metadata")return;
            if(type=="compacted"){warnings.Add("记录含上下文压缩，早期内容可能不全。");return;}
            if(type!="event_msg" && type!="response_item"){
                if(type=="session_meta")throw new ReadIssue("RAW_ID","记录中出现其他会话头，已停止导出。");
                warnings.Add("已跳过无法识别的记录类型。");return;
            }
            var p=row["payload"] as JObject;
            if(p==null || Str(p["type"])==null)throw new InvalidDataException();
            var kind=Str(p["type"]);
            string id=Str(p["turn_id"])??Str(p.SelectToken("internal_chat_message_metadata_passthrough.turn_id"));
            if(id!=null && (id.Length==0 || id.Length>512))throw new InvalidDataException();
            var message=new Message();
            var item=p;
            string completed=null;
            if(type=="response_item"){
                string role=Str(p["role"]);
                if(kind!="message" || (role!="user" && role!="assistant"))return;
                message.User=role=="user";message.Rank=2;
            }else{
                switch(kind){
                    case "task_started":case "turn_started":part.Start(id);return;
                    case "turn_aborted":part.Find(id).Aborted=true;return;
                    case "agent_message_delta":part.Find(id).Deltas=true;return;
                    case "thread_rolled_back":
                        // A partial read cannot prove which prior turns remain visible.
                        throw new ReadIssue("ROLLBACK","记录含历史回退，无法确认可见内容，未导出。");
                    case "context_compacted":warnings.Add("记录含上下文压缩，早期内容可能不全。");return;
                    case "item_completed":
                        item=p["item"] as JObject;
                        if(item==null)throw new InvalidDataException();
                        string role=Str(item["type"]);
                        message.User=role=="UserMessage" || role=="userMessage";
                        if(!message.User && role!="AgentMessage" && role!="agentMessage")return;
                        completed=Str(item["id"]);message.Rank=4;
                        break;
                    case "user_message":case "agent_message":
                        message.User=kind=="user_message";message.Rank=3;message.Text=Str(p["message"]);
                        break;
                    case "task_complete":case "turn_complete":
                        message.Rank=1;message.Text=Str(p["last_agent_message"]);
                        if(String.IsNullOrWhiteSpace(message.Text))return;
                        break;
                    default:return; // Ignore tool calls, reasoning, token deltas and state.
                }
            }
            if(Set(p["thread_id"]) && Str(p["thread_id"])!=thread)
                throw new ReadIssue("RAW_ID","消息所属对话不一致，未导出。");
            message.Attachment=Files(item);
            if(message.Text==null)message.Text=Content(item,message,type=="response_item");
            if(type=="response_item" && message.User && MediaLabel(message.Text)){
                message.Text=null;message.Attachment=true;
            }
            if(type=="response_item" && message.User && Context(message.Text))return;
            if(String.IsNullOrWhiteSpace(message.Text) && !message.Attachment){
                if(type!="response_item")warnings.Add("部分消息缺少可读取的文字。");
                return;
            }
            var turn=part.Find(id);
            if(!String.IsNullOrEmpty(completed)){
                if(completed.Length>512)throw new InvalidDataException();
                string digest=IO.Hash(IO.Utf8.GetBytes((message.User?"U":"A")+message.Text));
                string prior;
                if(turn.Completed.TryGetValue(completed,out prior)){
                    if(prior!=digest)throw new ReadIssue("RAW_CONFLICT","同一消息有不同版本，未导出。");
                    return;
                }
                turn.Completed.Add(completed,digest);
            }
            if(++events>200000 || (textSize+=(message.Text??"").Length)>64L*1024*1024)
                throw new ReadIssue("EXPORT_LIMIT","对话过大，未导出。");
            turn.Events.Add(message);
        }
        static void Header(Part part,JObject row,string id){
            var p=row["payload"] as JObject;
            if(Str(row["type"])!="session_meta" || p==null || Str(p["id"])!=id)
                throw new ReadIssue("RAW_ID","文件头与所选会话不一致，未导出。");
            part.Fork=Set(p["forked_from_id"]) || Set(p["parent_thread_id"]);
            if(!Set(p["history_base"]))return;
            part.Fork=true;
            var link=p["history_base"] as JObject;
            if(link==null || !HistorySync.ValidId(Str(link["thread_id"])))throw new InvalidDataException();
            part.Parent=Str(link["thread_id"]);
            part.End=Integer(link["end_ordinal_exclusive"]);part.Boundary=Integer(link["end_byte_offset"]);
            if(part.End<=0 || part.Boundary<=0)throw new InvalidDataException();
        }
        Part Read(HistoryFile file,long until,long expected){
            var part=new Part();
            long bytes=0,next=0,lineNumber=0;
            bool paged=false;
            var stream=HistoryFile.Open(file.PathName,false,file.ReadOnlyRoot);
            handles.Add(stream);sources.Add(file);
            ReadIssue.VerifyStamp(file);
            try{
                using(var decoder=file.Compressed?new HistoryZstd(stream):null){
                    foreach(var line in HistoryFile.Lines((Stream)decoder??stream,stop,ReadIssue.LineError,8*1024*1024)){
                        stop.ThrowIfCancellationRequested();
                        if((totalBytes+=line.Length)>512L*1024*1024)throw new ReadIssue("EXPORT_LIMIT","读取超过 512 MiB，未导出。");
                        if(until>0 && bytes+line.Length>until)throw new InvalidDataException();
                        string raw=IO.Utf8.GetString(line);
                        var row=ProjectSource.Parse(lineNumber==0?raw.TrimStart('\uFEFF'):raw) as JObject;
                        if(row==null)throw new InvalidDataException();
                        if(lineNumber==0){
                            Header(part,row,file.Id);
                            paged=Str(row["payload"]["history_mode"])=="paginated";
                            next=part.End;
                        }
                        if((paged || Set(row["ordinal"])) && Integer(row["ordinal"])!=next)
                            throw new InvalidDataException();
                        if(lineNumber>0)Event(part,row,file.Id);
                        next=checked(next+1);
                        bytes+=line.Length;lineNumber++;
                        if(until>0 && bytes==until)break;
                    }
                }
                if(lineNumber==0 || (until>0 && (bytes!=until || next!=expected)))throw new InvalidDataException();
            }catch(OperationCanceledException){throw;}
            catch(Exception ex){
                var issue=ex as ReadIssue;
                if(issue!=null && (issue.Code=="ROLLBACK" || issue.Code=="RAW_ID" || issue.Code=="RAW_CONFLICT" ||
                    issue.Code=="EXPORT_LIMIT" || issue.Code=="CHANGED"))throw;
                if(until>0 || lineNumber==0)throw;
                // Never include an unverified inherited prefix. Only the selected
                // local segment may be exported up to the last complete line.
                warnings.Add("本段第 "+(lineNumber+1)+" 行附近无法继续读取，仅保留此前可识别的消息。");
            }
            ReadIssue.VerifyStamp(file);
            return part;
        }
        void Collect(DiagnosticCatalog catalog,string choice,Action<string> progress){
            string id;
            if(!catalog.Choices.TryGetValue(choice,out id))throw new InvalidDataException();
            long until=0,expected=0;
            while(id!=null){
                stop.ThrowIfCancellationRequested();
                progress(parts.Count==0?"正在读取所选对话…":"正在核对第 "+parts.Count+" 层父记录…");
                if(parts.Count>=16 || sources.Any(s=>s.Id==id)){
                    warnings.Add("父记录引用循环或过深，已停止继续追溯。");break;
                }
                Part part;
                try{part=Read(catalog.Require(id),until,expected);}
                catch(OperationCanceledException){throw;}
                catch(Exception ex){
                    var issue=ex as ReadIssue;
                    if(parts.Count==0 || (issue!=null && (issue.Code=="CHANGED" || issue.Code=="ROLLBACK" ||
                        issue.Code=="EXPORT_LIMIT")))throw;
                    warnings.Add("父记录缺失、被占用或继承位置无法核实，已省略该段及更早内容。");break;
                }
                parts.Add(part);
                if(part.Fork && part.Parent==null)
                    warnings.Add("分支未提供可验证的继承范围，仅列出已读取的片段。");
                id=part.Parent;until=part.Boundary;expected=part.End;
            }
            parts.Reverse();
            foreach(var part in parts)foreach(var turn in part.Turns){
                stop.ThrowIfCancellationRequested();
                turn.SelectMessages(warnings);
                Count+=turn.Events.Count;
                if(turn.ExtraFiles || turn.Events.Any(m=>m.Attachment))Attachments=true;
            }
            if(Count==0)throw new ReadIssue("NO_TEXT","未找到可导出的用户消息或助手回复，请先检查这条记录。");
        }
        static void Body(TextWriter output,string text,CancellationToken token){
            // Preserve fenced code verbatim. Neutralize inline HTML and image
            // embeds outside code so the export never needs remote assets.
            if(String.IsNullOrEmpty(text))return;
            char fence='\0';int width=0;
            using(var reader=new StringReader(text)){
                string line;
                while((line=reader.ReadLine())!=null){
                    token.ThrowIfCancellationRequested();
                    int pos=0;
                    while(pos<line.Length && pos<3 && line[pos]==' ')pos++;
                    char c=pos<line.Length?line[pos]:' ';
                    int size=0;
                    if(c==(char)96 || c=='~')while(pos+size<line.Length && line[pos+size]==c)size++;
                    if(fence!='\0'){
                        output.WriteLine(line);
                        if(fence==c && size>=width && String.IsNullOrWhiteSpace(line.Substring(pos+size)))fence='\0';
                    }else if(size>=3 && (c!='\u0060' || line.IndexOf(c,pos+size)<0)){
                        fence=c;width=size;output.WriteLine(line);
                    }else output.WriteLine(line.Replace("<","&lt;").Replace("![","&#33;["));
                }
            }
            if(fence!='\0')output.WriteLine(new string(fence,width));
            output.WriteLine();
        }
        void Write(TextWriter output){
            output.WriteLine("# Codex 对话");output.WriteLine();
            output.WriteLine("> 本地导出 · "+Count+" 条用户和助手消息。仅包含可识别的正文，不含工具记录和附件原件。");
            if(sources[0].Archived)output.WriteLine("> 来源为已归档对话。");
            if(parts.Count>1)output.WriteLine("> 分支对话 · 已核对 "+(parts.Count-1)+" 段继承记录，仅导出分支点之前的父记录。");
            else if(parts[0].Fork)output.WriteLine("> 分支对话 · 仅列出本段记录。");
            if(Attachments)output.WriteLine("> 附件未随文导出，请返回原会话查看。");
            if(Partial){
                output.WriteLine("> **读取不全**");
                foreach(string warning in warnings)output.WriteLine("> - "+warning);
            }
            output.WriteLine();
            foreach(var part in parts){
                bool current=part==parts.Last();
                if(parts.Count>1 || part.Fork){
                    output.WriteLine(current?"## 当前分支":"## 继承的对话片段");
                    output.WriteLine();
                }
                foreach(var turn in part.Turns){
                    stop.ThrowIfCancellationRequested();
                    foreach(var m in turn.Events){
                        output.WriteLine(m.User?"### 用户":"### 助手");
                        output.WriteLine();
                        Body(output,m.Text,stop);
                        if(m.Attachment){output.WriteLine("> 此条消息有附件，原件未导出。");output.WriteLine();}
                    }
                    if(turn.ExtraFiles){output.WriteLine("> 此轮对话有附件，原件未导出。");output.WriteLine();}
                    if(turn.Aborted){output.WriteLine("> 该轮对话已中断。");output.WriteLine();}
                }
            }
            foreach(var file in sources)ReadIssue.VerifyStamp(file);
        }
        internal static MarkdownExport Save(DiagnosticCatalog catalog,string choice,string path,Action<string> progress,CancellationToken token){
            var export=new MarkdownExport(token);
            try{
                export.Collect(catalog,choice,progress);
                progress("正在保存 "+export.Count+" 条消息…");
                export.Number=ExportFile.Save(catalog.Home,path,true,export.Write,token);
                return export;
            }finally{
                foreach(var h in export.handles)h.Dispose();
                export.handles.Clear();export.parts.Clear();export.sources.Clear();
            }
        }
    }
}
