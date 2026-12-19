// SPDX-License-Identifier: AGPL-3.0-only
// Test data only. Do not open profiles, credentials or history outside the fixture.
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace AIWhale {
    internal sealed partial class CodexAppServer {
        sealed class TurnWindow {
            public JArray data {get;set;}
            public string nextCursor {get;set;}
        }
        // Intentionally never resume. That would populate the missing tables
        // and hide the v0.1.3 failure before we checked what the viewer sees.
        internal string[] DisplayedTurns(string id){
            string cursor=null;
            var pairs=new List<string>();
            do{
                var page=Call<TurnWindow>("thread/turns/list",new {
                    threadId=id,itemsView="full",sortDirection="asc",limit=2,cursor
                },30000,true);
                foreach(var turn in page.data){
                    var items=turn["items"].ToArray();
                    var user=items.Single(t=>(string)t["type"]=="userMessage");
                    var agent=items.Single(t=>(string)t["type"]=="agentMessage");
                    pairs.Add((string)user["content"][0]["text"]+"|"+(string)agent["text"]);
                }
                cursor=page.nextCursor;
                if(pairs.Count>128)throw new InvalidDataException();
            }while(!String.IsNullOrEmpty(cursor));
            return pairs.ToArray();
        }
    }
    internal sealed partial class ProjectReader {
        internal static void SimulateGap(string target,string id){
            if(!IO.Root.StartsWith(Path.Combine(Path.GetTempPath(),"whale-qa-")) || target!=IO.Data("Relay") ||
               File.Exists(Path.Combine(target,"auth.json")))throw new InvalidOperationException();
            using(var db=OpenHistory(target,true,CancellationToken.None)){
                db.Read("DELETE FROM thread_items WHERE thread_id=? AND item_type='agentMessage' AND "+
                    "rollout_ordinal=(SELECT MAX(rollout_ordinal) FROM thread_items WHERE thread_id=? AND item_type='agentMessage')",
                    0,0,null,id,id);
                if(sqlite3_changes(db.db)!=1)throw new InvalidDataException();
            }
        }
    }
    internal static partial class Suite {
        static string PairAt(int i){return "Whale question "+i+"|Whale reply "+i+" 完成";}
        static string Segment(string id,string provider,string folder,int start,int count,int ordinal=0,
                              string parent=null,long boundary=0){
            var header=JObject.Parse(IO.Utf8.GetString(Example(id,provider)).Split('\n')[0]);
            header["ordinal"]=ordinal;
            header["payload"]["cwd"]=folder;
            if(parent!=null)header["payload"]["history_base"]=new JObject{{"thread_id",parent},
                {"end_ordinal_exclusive",ordinal},{"end_byte_offset",boundary}};
            var text=new System.Text.StringBuilder();
            text.Append(header.ToString(Newtonsoft.Json.Formatting.None)).Append('\n');
            ordinal++;
            for(int i=start;i<start+count;i++){
                var turn="01a28c09-1642-7771-bd37-"+(900000000000L+i);
                string q=PairAt(i).Split('|')[0],a=PairAt(i).Split('|')[1];
                text.Append(TestLine("event_msg",new {type="task_started",turn_id=turn,started_at=1797676000+i},ordinal++));
                text.Append(TestLine("response_item",new {type="message",role="user",content=new[]{new {type="input_text",text=q}},
                    internal_chat_message_metadata_passthrough=new {turn_id=turn}},ordinal++));
                text.Append(TestLine("event_msg",new {type="item_completed",thread_id=id,turn_id=turn,item=new {
                    type="UserMessage",id="u-"+i,content=new[]{new {type="text",text=q,text_elements=new object[0]}}}},ordinal++));
                text.Append(TestLine("event_msg",new {type="item_completed",thread_id=id,turn_id=turn,item=new {
                    type="AgentMessage",id="a-"+i,content=new[]{new {type="Text",text=a}}}},ordinal++));
                text.Append(TestLine("response_item",new {type="message",role="assistant",content=new[]{new {type="output_text",text=a}},
                    internal_chat_message_metadata_passthrough=new {turn_id=turn}},ordinal++));
                text.Append(TestLine("event_msg",new {type="task_complete",turn_id=turn,last_agent_message=a,
                    completed_at=1797676001+i},ordinal++));
            }
            return text.ToString();
        }
        static void TimelineTests(StoreApp desktop,bool window){
            string scratch=SourceFolder(),old=FolderIn(scratch,".codex"),folder=FolderIn(scratch,"多轮项目");
            var prefs=new Preferences{mode="relay"};
            HistorySources.DefaultRoots=()=>new[]{old};
            string target=prefs.ActiveHome();
            Provider.PrepareHome(target,true);
            var tok=CancellationToken.None;
            string third="01a28c09-1642-7771-bd37-8f5766bdc433";
            string first=Segment(SampleId,"openai",folder,1,4);
            string child=Segment(OtherId,"openai",folder,5,1,25,SampleId,IO.Utf8.GetByteCount(first));
            string last=Segment(third,"openai",folder,6,1,32,OtherId,IO.Utf8.GetByteCount(child));
            string original=HistoryPath(old,SampleId,false,true);
            WriteHistory(original,IO.Utf8.GetBytes(first));
            WriteHistory(HistoryPath(old,OtherId),IO.Utf8.GetBytes(child));
            WriteHistory(HistoryPath(old,third),IO.Utf8.GetBytes(last));
            DesktopFixture(old,new JObject{
                {"local-projects",new JObject{{"one",EntryForTest("鲸鱼项目",folder)}}},
                {"project-order",new JArray("one")}
            });
            string unchanged=Fingerprint(old);
            string dest=HistoryPath(target,SampleId);
            string copied=Segment(SampleId,Provider.Id,folder,1,4);
            WriteHistory(dest,IO.Utf8.GetBytes(copied));
            using(var viewer=new CodexAppServer(desktop.CLI,target,tok,true)){
                var item=viewer.IndexHistory(SampleId,dest,Provider.Id);
                Test(item.preview.Contains("Whale question 1") && viewer.DisplayedTurns(SampleId).Length==0,
                    "v0.1.3 reproduction: preview exists, transcript is empty before resume");
            }
            string before=IO.HashFile(dest);
            var firstSync=RunProjects(prefs,desktop);
            Test(firstSync.updated==0 && firstSync.added==2 && firstSync.repaired==3 && firstSync.branches==2 &&
                 firstSync.verifiedTurns==6 && firstSync.warnings==0,"repair unchanged root, import both nested branches");
            Test(before==IO.HashFile(dest) && unchanged==Fingerprint(old),"unchanged existing transcript and original profile");
            using(var viewer=new CodexAppServer(desktop.CLI,target,tok,true)){
                Test(viewer.DisplayedTurns(SampleId).SequenceEqual(Enumerable.Range(1,4).Select(PairAt)),"four full questions AND answers before resume");
                Test(viewer.DisplayedTurns(OtherId).SequenceEqual(Enumerable.Range(1,5).Select(PairAt)),"translated parent byte offset with Chinese content");
                Test(viewer.DisplayedTurns(third).SequenceEqual(Enumerable.Range(1,6).Select(PairAt)),"nested branch has all six turns in order");
            }
            var second=RunProjects(prefs,desktop);
            Test(second.repaired==0 && second.warnings==0 && second.verifiedTurns==6,"reopen checks coverage without rewriting valid messages");
            if(window){
                IO.Write(Path.Combine(target,"config.toml"),IO.Utf8.GetBytes(
                    "model_provider = 'ai-whale'\n[model_providers.ai-whale]\nname = 'Whale QA'\n"+
                    "base_url = 'http://127.0.0.1:1/v1'\nwire_api = 'responses'\n[analytics]\nenabled = false\n"));
                Console.WriteLine("Desktop fixture "+Path.GetFileName(IO.Root));return;
            }
            ProjectReader.SimulateGap(target,SampleId);
            var fixedGap=RunProjects(prefs,desktop);
            Test(fixedGap.repaired==1 && fixedGap.warnings==0 && fixedGap.added==0,"cached length alone cannot hide a missing final answer");
            using(var viewer=new CodexAppServer(desktop.CLI,target,tok,true))
                Test(viewer.DisplayedTurns(SampleId).Length==4,"restored missing answer without resuming");
            string more=Segment(SampleId,"openai",folder,1,7);
            Test(more.StartsWith(first,StringComparison.Ordinal),"fixture is append-only");
            WriteHistory(original,IO.Utf8.GetBytes(more));
            var longer=RunProjects(prefs,desktop);
            Test(longer.updated==1 && longer.repaired==1 && longer.warnings==0,"extend four-turn history without extending forks");
            using(var viewer=new CodexAppServer(desktop.CLI,target,tok,true)){
                Test(viewer.DisplayedTurns(SampleId).SequenceEqual(Enumerable.Range(1,7).Select(PairAt)),"all seven turns on incremental update");
                Test(viewer.DisplayedTurns(third).SequenceEqual(Enumerable.Range(1,6).Select(PairAt)),"branch stops at original parent boundary");
            }
            prefs.mode="direct";Provider.PrepareHome(prefs.ActiveHome(),false);
            var official=RunProjects(prefs,desktop);
            Test(official.repaired==3 && official.warnings==0,"official home indexes the original and relay copies");
            using(var viewer=new CodexAppServer(desktop.CLI,prefs.ActiveHome(),tok,true))
                Test(viewer.DisplayedTurns(third).SequenceEqual(Enumerable.Range(1,6).Select(PairAt)),"nested forks transfer back to official");
            string bad=Guid.NewGuid().ToString("D"),absent=Guid.NewGuid().ToString("D");
            WriteHistory(HistoryPath(old,bad),IO.Utf8.GetBytes(Segment(bad,"openai",folder,9,1,25,absent,555)));
            var gap=RunProjects(prefs,desktop);
            Test(gap.missingBase==1 && !File.Exists(HistoryPath(prefs.ActiveHome(),bad)),"do not flatten missing parent into a partial chat");
            Test(!Directory.EnumerateDirectories(IO.Data("LocalHistory"),"turns-*").Any(),"offline workspace removed");
        }
    }
}
