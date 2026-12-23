// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace AIWhale {
    internal sealed partial class CodexAppServer {
        // Only a count crosses this boundary. Generate fresh IDs and constant
        // text; never stage user messages, paths, account data or workspace settings.
        static void WriteProbe(TimelineWorkspace workspace,HistoryFile file,string[] turns,CancellationToken token){
            const string stamp="2026-12-19T00:00:00.000Z";
            var path=workspace.PathFor(file);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            HistoryFile.ValidatePath(path);
            using(var output=new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None),IO.Utf8)){
                int ordinal=0;
                Action<string,object> emit=(type,payload)=>{
                    output.Write(IO.Serialize(new{timestamp=stamp,type,payload,ordinal=ordinal++})+"\n");
                };
                emit("session_meta",new{id=file.Id,session_id=file.Id,timestamp=stamp,cwd=workspace.Root,
                    model_provider=Provider.Id,originator="whale_diagnostic",cli_version="0.179.0",source="vscode",
                    history_mode="paginated",base_instructions=new{text="Offline test"}});
                for(int i=0;i<turns.Length;i++){
                    token.ThrowIfCancellationRequested();
                    string turn=turns[i];
                    emit("event_msg",new{type="task_started",turn_id=turn,started_at=1797676000+i});
                    emit("response_item",new{type="message",role="user",content=new[]{new{type="input_text",text="Q"}},
                        internal_chat_message_metadata_passthrough=new{turn_id=turn}});
                    emit("event_msg",new{type="item_completed",thread_id=file.Id,turn_id=turn,item=new{
                        type="UserMessage",id="u-"+i,content=new[]{new{type="text",text="Q",text_elements=new object[0]}}}});
                    emit("event_msg",new{type="item_completed",thread_id=file.Id,turn_id=turn,item=new{
                        type="AgentMessage",id="a-"+i,content=new[]{new{type="Text",text="A"}}}});
                    emit("response_item",new{type="message",role="assistant",content=new[]{new{type="output_text",text="A"}},
                        internal_chat_message_metadata_passthrough=new{turn_id=turn}});
                    emit("event_msg",new{type="task_complete",turn_id=turn,last_agent_message="A",completed_at=1797676001+i});
                }
            }
        }
        internal sealed class ProbePage {
            public ProbeTurn[] data {get;set;}
            public string nextCursor {get;set;}
        }
        internal sealed class ProbeTurn {
            public string id {get;set;}
            public ProbeItem[] items {get;set;}
        }
        internal sealed class ProbeItem {
            public string type {get;set;}
            public string id {get;set;}
        }
        internal static string WalkPages(string[] turns,Func<string,ProbePage> fetch,CancellationToken token){
            var cursors=new HashSet<string>();
            int count=0,pages=0;
            string cursor=null;
            do{
                token.ThrowIfCancellationRequested();
                if(++pages>512 || !cursors.Add(cursor))throw new InvalidDataException();
                var page=fetch(cursor);
                if(page==null || page.data==null || page.data.Length>32)throw new InvalidDataException();
                foreach(var t in page.data){
                    if(count>=turns.Length || t==null || turns[count]!=t.id || t.items==null ||
                       !t.items.Any(x=>x.type=="userMessage" && x.id=="u-"+count) ||
                       !t.items.Any(x=>x.type=="agentMessage" && x.id=="a-"+count))
                        return "不完整，轮次或引用不匹配";
                    count++;
                }
                cursor=page.nextCursor;
            }while(!String.IsNullOrEmpty(cursor));
            return (count==turns.Length?"通过":"不完整")+" · "+count+"/"+turns.Length+" 轮 · "+pages+" 页";
        }
        internal static string ProbePages(string cli,int pairs,CancellationToken token){
            if(pairs<1 || pairs>500)throw new ArgumentOutOfRangeException();
            token.ThrowIfCancellationRequested();
            using(var workspace=new TimelineWorkspace(token)){
                string id=Guid.NewGuid().ToString("D");
                var turns=Enumerable.Range(0,pairs).Select(i=>Guid.NewGuid().ToString("D")).ToArray();
                var file=new HistoryFile{Id=id,PathName="rollout-2026-12-19T00-00-00-"+id+".jsonl"};
                WriteProbe(workspace,file,turns,token);
                bool ready=false;
                HydrateCopies(cli,workspace,new[]{file},Provider.Id,token,f=>ready=true);
                token.ThrowIfCancellationRequested();
                if(!ready)throw new InvalidDataException();
                using(var client=new CodexAppServer(cli,workspace.Root,token,true,true)){
                    return WalkPages(turns,cursor=>client.Call<ProbePage>("thread/turns/list",new{
                        threadId=id,itemsView="full",sortDirection="asc",limit=pairs<=10?2:20,cursor
                    },10000,true),token);
                }
            }
        }
    }
}
