// SPDX-License-Identifier: AGPL-3.0-only
// Only synthetic test profiles. Never inspect a real user's chat data.
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Drawing;
using Microsoft.Web.WebView2.WinForms;
using Newtonsoft.Json;

namespace AIWhale {
    // Compiled into Suite.exe alone. Resume the test rollouts without sending
    // any turns. Neither the real desktop nor the host user's home is used.
    internal sealed partial class CodexAppServer {
        sealed class Resumed {
            public Conversation thread {get;set;}
            public string modelProvider {get;set;}
        }
        sealed class Page {
            public Conversation[] data {get;set;}
        }
        sealed class TurnsPage {public object[] data {get;set;}}
        internal bool VisibleOnRoute(string id,string provider){
            var page=Call<Page>("thread/list",new {limit=40,useStateDbOnly=true,archived=false});
            return page.data.Any(t=>t.id==id && t.modelProvider==provider);
        }
        internal bool TestResume(string id,string provider,params string[] expected){
            var response=Call<Resumed>("thread/resume",new {threadId=id,excludeTurns=false},45000);
            var turns=Call<TurnsPage>("thread/turns/list",new {threadId=id}).data;
            var contents=IO.Serialize(turns);
            Console.WriteLine("Native resume: "+response.modelProvider+", turns: "+turns.Length);
            return response.modelProvider==provider && response.thread.id==id &&
                turns.Length==expected.Length && expected.All(x=>contents.Contains(x));
        }
    }
    internal static partial class Suite {
        static string TestLine(string type,object payload,int index){
            return IO.Serialize(new {timestamp="2026-12-19T00:00:00.000Z",type,payload,ordinal=index})+"\n";
        }
        const string SampleId="01a28c09-1642-7771-bd37-8f5766bdc431";
        const string OtherId="01a28c09-1642-7771-bd37-8f5766bdc432";
        static byte[] Example(string id,string provider,string question="first question"){
            string stamp="2026-12-19T00:00:00.000Z";
            string turn="01a28c09-1642-7771-bd37-8f5766bdc493";
            return IO.Utf8.GetBytes(
                TestLine("session_meta",new {id,session_id=id,timestamp=stamp,cwd=IO.Root,model_provider=provider,
                    originator="whale_test",cli_version="0.179.0",source="vscode",history_mode="paginated",
                    base_instructions=new {text="do not rewrite \"model_provider\":\"openai\" 中文🐳"}},0)+
                TestLine("event_msg",new {type="task_started",turn_id=turn},1)+
                TestLine("event_msg",new {type="user_message",message=question,images=new object[0],local_images=new object[0],text_elements=new object[0]},2)+
                TestLine("response_item",new {type="message",role="user",content=new[]{new {type="input_text",text=question}},internal_chat_message_metadata_passthrough=new {turn_id=turn}},3)+
                TestLine("event_msg",new {type="item_completed",thread_id=id,turn_id=turn,item=new {type="UserMessage",id="user-test",content=new[]{new {type="text",text=question,text_elements=new object[0]}}}},4)+
                TestLine("response_item",new {type="message",role="assistant",content=new[]{new {type="output_text",text="hello"}}},5)+
                TestLine("event_msg",new {type="task_complete",turn_id=turn,last_agent_message="hello"},6));
        }
        static string HistoryPath(string home,string id,bool archive=false,bool zip=false){
            var folder=Path.Combine(home,archive?@"archived_sessions":@"sessions\2026\12\19");
            return Path.Combine(folder,"rollout-2026-12-19T00-00-00-"+id+".jsonl"+(zip?".zst":""));
        }
        static void WriteHistory(string path,byte[] bytes){
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if(path.EndsWith(".zst")){
                using(var input=new MemoryStream(bytes))
                using(var file=File.Create(path))HistoryZstd.Pack(input,file,CancellationToken.None);
            }else File.WriteAllBytes(path,bytes);
        }
        static void HistoryBasics(){
            var file=IO.Data("prefs.dpapi");
            IO.Protect(file,IO.Utf8.GetBytes("{\"dark\":true,\"profiles\":[]}"));
            var prefs=Preferences.Load();
            Test(prefs.historySync && prefs.dark && new Preferences().historySync,"history defaults on in both new and legacy preferences");
            prefs.SetHistorySync(false);
            Test(!Preferences.Load().historySync && HistorySync.Run(prefs,"",x=>{throw new Exception();},CancellationToken.None).added==0 &&
                !Directory.Exists(IO.Data("LocalHistory")),"disabled sync persists and does zero file or process work");
            prefs.SetHistorySync(true);prefs.dark=false;prefs.Save();
            Test(Preferences.Load().historySync,"explicit enable persists");
            var original=Example(SampleId,"openai");
            var header=IO.Utf8.GetBytes(IO.Utf8.GetString(original).Split('\n')[0]+"\n");
            var mapped=HistoryFile.Map(header,true,SampleId,Provider.Id,false);
            Test(mapped.SequenceEqual(IO.Utf8.GetBytes(IO.Utf8.GetString(Example(SampleId,Provider.Id)).Split('\n')[0]+"\n")),
                "only top-level session provider changes, arbitrary text remains identical");
            string template="{\"type\":\"event_msg\",\"payload\":{\"type\":\"thread_settings_applied\",\"thread_id\":\""+SampleId+
                "\",\"thread_settings\":{\"label\":\"界面🐳\",\"model_provider_id\":\"openai\"}}}\r\n";
            var settings=HistoryFile.Map(IO.Utf8.GetBytes(template),false,SampleId,Provider.Id,false);
            Test(IO.Utf8.GetString(settings)==template.Replace("openai",Provider.Id),"native resume settings and CRLF preserved");
            var body=IO.Utf8.GetBytes(TestLine("response_item",new {type="message",text=template,model_provider="openai"},2));
            Test(HistoryFile.Map(body,false,SampleId,Provider.Id,false).SequenceEqual(body),"assistant messages never rewritten");
            bool refused=false;
            try{HistoryFile.Map(header,true,OtherId,Provider.Id,false);}catch(InvalidDataException){refused=true;}
            Test(refused,"mismatched history identity refused");
            using(var plain=new MemoryStream(original))
            using(var packed=new MemoryStream())
            using(var unpacked=new MemoryStream()){
                HistoryZstd.Pack(plain,packed,CancellationToken.None);
                packed.Position=0;
                using(var reader=new HistoryZstd(packed))reader.CopyTo(unpacked);
                Test(unpacked.ToArray().SequenceEqual(original),"zstd conversation round trip");
            }
        }
        static void HistoryRoute(StoreApp desktop){
            var prefs=new Preferences();
            var official=prefs.ActiveHome();
            var relay=IO.Data("Relay");
            Provider.PrepareHome(official,false);
            Provider.PrepareHome(relay,true);
            var start=HistoryPath(official,SampleId);
            WriteHistory(start,Example(SampleId,"openai"));
            using(var rpc=new CodexAppServer(desktop.CLI,official,CancellationToken.None)){
                Test(rpc.TestResume(SampleId,"openai","first question"),"native official test dialog started");
            }
            var bytes=File.ReadAllBytes(start);
            Test(IO.Utf8.GetString(bytes).Contains("thread_settings_applied"),"real CLI persisted effective official provider");
            prefs.mode="relay";
            Func<HistoryResult> sync=()=>HistorySync.Run(prefs,desktop.CLI,Console.WriteLine,CancellationToken.None);
            var first=sync();
            Test(first.added==1 && first.warnings==0 && File.ReadAllBytes(start).SequenceEqual(bytes),"native rollout copied without changing original");
            var recent=HistorySync.Recent(relay,true,desktop.CLI,CancellationToken.None);
            Test(recent.Count==1 && recent[0].id==SampleId && !IO.Serialize(recent).Contains("rollout-"),
                "recent native dialog list returns a safe label and no file paths");
            HistorySync.VerifySelection(recent[0],relay,true,desktop.CLI);
            Test(HistorySync.LocalPath(official,SampleId,recent[0].path)==null &&
                 HistorySync.LocalPath(relay,OtherId,recent[0].path)==null,"reject cross-profile selections");
            var info=desktop.LaunchInfo(relay,SampleId);
            Test(info.Arguments.EndsWith("\"codex://threads/"+SampleId+"\"") &&
                info.EnvironmentVariables["CODEX_HOME"]==relay && !info.UseShellExecute,"selected local URI uses isolated launch arguments");
            bool rejected=false;
            try{desktop.LaunchInfo(relay,SampleId+"?prompt=invalid");}catch(Notice){rejected=true;}
            Test(rejected,"non-canonical conversation URI rejected");
            using(var rpc=new CodexAppServer(desktop.CLI,relay,CancellationToken.None)){
                Test(rpc.VisibleOnRoute(SampleId,Provider.Id),"relay lists official history using native index alone");
                Test(rpc.TestResume(SampleId,Provider.Id,"first question"),"official conversation resumes on relay");
            }
            var extended=HistoryPath(relay,SampleId);
            // Add another completed local fixture segment, preserving the
            // previous bytes, native settings and sequential rollout ordinals.
            int ordinal=File.ReadLines(extended).Count();
            string turn=Guid.NewGuid().ToString();
            var newLines=IO.Utf8.GetString(Example(SampleId,Provider.Id,"a new relay question")).Split('\n').Skip(1);
            using(var extra=new StreamWriter(extended,true,IO.Utf8)){
                extra.NewLine="\n";
                foreach(var text in newLines.Where(x=>x.Length>0)){
                    var json=Newtonsoft.Json.Linq.JObject.Parse(text.Replace("01a28c09-1642-7771-bd37-8f5766bdc493",turn).Replace("user-test","user-next"));
                    json["ordinal"]=ordinal++;
                    extra.WriteLine(json.ToString(Formatting.None));
                }
            }
            using(var rpc=new CodexAppServer(desktop.CLI,relay,CancellationToken.None)){
                Test(rpc.TestResume(SampleId,Provider.Id,"first question","a new relay question"),"second native turn projected on relay");
            }
            prefs.mode="direct";
            var returned=sync();
            Test(returned.updated==1,"merge native relay history");
            using(var rpc=new CodexAppServer(desktop.CLI,official,CancellationToken.None)){
                Test(rpc.VisibleOnRoute(SampleId,"openai"),"native index returns original local thread id");
                Test(rpc.TestResume(SampleId,"openai","first question","a new relay question"),"return to official route with both turns");
            }
            var profile=prefs.Prepare("第二个官方账号");prefs.Add(profile);
            Provider.PrepareHome(prefs.ActiveHome(),false);
            Test(sync().added==1,"second account native merge");
            using(var rpc=new CodexAppServer(desktop.CLI,prefs.ActiveHome(),CancellationToken.None)){
                Test(rpc.VisibleOnRoute(SampleId,"openai") && rpc.TestResume(SampleId,"openai","first question","a new relay question"),
                    "second account resumes existing native history without a model request");
            }
        }
        static void HistoryLimits(StoreApp desktop){
            var prefs=new Preferences();
            var official=prefs.ActiveHome();
            var relay=IO.Data("Relay");
            Provider.PrepareHome(official,false);
            Provider.PrepareHome(relay,true);
            prefs.mode="relay";
            var source=HistoryPath(official,SampleId);
            var dest=HistoryPath(relay,SampleId);
            var original=IO.Utf8.GetBytes(IO.Utf8.GetString(Example(SampleId,"openai")).Replace(
                "\"originator\":\"whale_test\"","\"account_scoped\":true,\"creator_user_id\":\"test-origin-user\",\"creator_account_id\":\"test-origin-workspace\",\"originator\":\"whale_test\""));
            WriteHistory(source,original);
            Func<HistoryResult> sync=()=>HistorySync.Run(prefs,desktop.CLI,Console.WriteLine,CancellationToken.None);
            var filter=sync();
            Test(filter.added==1 && filter.filtered==1 && sync().filtered==1 &&
                File.ReadAllBytes(source).SequenceEqual(original) && File.ReadAllText(dest).Contains("test-origin-workspace"),
                "native account-only filter reported without changing creator attribution");
            var local=HistorySync.Recent(relay,true,desktop.CLI,CancellationToken.None);
            Test(local.Count==1 && local[0].id==SampleId,"native local list includes the synced local entry without modifying its ownership");
            var prior=IO.HashFile(dest);
            File.AppendAllText(source,TestLine("event_msg",new {type="user_message",message="continued"},7),IO.Utf8);
            using(var stop=new CancellationTokenSource()){
                bool cancel=false;
                try{HistorySync.Run(prefs,desktop.CLI,x=>{},stop.Token,true,stop.Cancel);}
                catch(OperationCanceledException){cancel=true;}
                Test(cancel && IO.HashFile(dest)==prior && Directory.GetFiles(IO.Data("LocalHistory"),"work-*").Length==0,
                    "cancel before publication preserves the old conversation");
            }
            var changed=HistorySync.Run(prefs,desktop.CLI,x=>{},CancellationToken.None,true,()=>
                File.AppendAllText(source,TestLine("event_msg",new {type="user_message",message="concurrent"},8),IO.Utf8));
            Test(changed.skipped==1 && IO.HashFile(dest)==prior,"concurrently changed file is not overwritten");
            Test(sync().updated==1 && File.ReadAllText(dest).Contains("concurrent"),"subsequent sync retries complete file");
            var bad=HistoryPath(official,OtherId);
            WriteHistory(bad,IO.Utf8.GetBytes(IO.Utf8.GetString(Example(OtherId,"openai"))+"{\"type\":"));
            Test(sync().skipped==1 && !File.Exists(HistoryPath(relay,OtherId)),"incomplete tail held back");
            WriteHistory(bad,Example(OtherId,"private-provider"));
            Test(sync().skipped==1 && !File.Exists(HistoryPath(relay,OtherId)),"unmanaged provider not transferred");
            WriteHistory(bad,Example(OtherId,"openai"));
            using(var locked=new FileStream(bad,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
                Test(sync().skipped==1 && !File.Exists(HistoryPath(relay,OtherId)),"busy rollout skipped");
            }
            Test(sync().added==1,"previously locked thread indexed after release");
            var abandoned=Preferences.ProfileHome(Guid.NewGuid().ToString("N"));
            WriteHistory(HistoryPath(abandoned,Guid.NewGuid().ToString()),Example(SampleId,"openai"));
            var ignored=sync();
            Test(ignored.skipped==0 && ignored.added==0 && !Directory.EnumerateFiles(IO.Data("LocalHistory"),"work-*").Any(),
                "unlisted accounts ignored and no staging files left");
        }
        static void HistoryPages(StoreApp desktop){
            var prefs=new Preferences();
            var official=prefs.ActiveHome();
            var relay=IO.Data("Relay");
            Provider.PrepareHome(official,false);
            Provider.PrepareHome(relay,true);
            prefs.mode="relay";
            var ids=new HashSet<string>();
            for(int i=0;i<45;i++){
                string id=Guid.NewGuid().ToString();
                ids.Add(id);
                WriteHistory(HistoryPath(official,id,false,i%2==0),Example(id,"openai",
                    i==0?"标题 "+new string('<',100):"test "+i.ToString()));
            }
            WriteHistory(HistoryPath(official,OtherId,true),Example(OtherId,"openai"));
            var elapsed=System.Diagnostics.Stopwatch.StartNew();
            var result=HistorySync.Run(prefs,desktop.CLI,Console.WriteLine,CancellationToken.None);
            Test(result.added==ids.Count+1 && result.warnings==0,"multi-batch sync");
            Console.WriteLine("Initial sync ms: "+elapsed.ElapsedMilliseconds);
            elapsed.Restart();
            var repeat=HistorySync.Run(prefs,desktop.CLI,Console.WriteLine,CancellationToken.None);
            Test(repeat.untouched==result.added && repeat.indexed==0 && repeat.warnings==0,"unchanged history skips native re-index");
            Console.WriteLine("Incremental sync ms: "+elapsed.ElapsedMilliseconds);
            var recent=HistorySync.Recent(relay,true,desktop.CLI,CancellationToken.None);
            Test(recent.Count==ids.Count && ids.SetEquals(recent.Select(t=>t.id)) &&
                recent.All(t=>t.title.Length<=65 && t.date.Length==10),"multiple pages, no duplicates or archives, bounded local labels");
            var resized=Enumerable.Repeat(new LocalConversation{id=SampleId,date="2026-12-19",title=new string('<',65)},2000);
            Test(IO.Serialize(new {type="history-list",data=resized.ToArray()}).Length<1024*1024,"largest local title list fits WebView limit");
        }
        static void HistoryTests(StoreApp desktop){
            var prefs=new Preferences();
            string official=prefs.ActiveHome();
            prefs.mode="relay";
            string relay=prefs.ActiveHome();
            Provider.PrepareHome(official,false);
            Provider.PrepareHome(relay,true);
            string old=HistoryPath(official,SampleId);
            string dest=HistoryPath(relay,SampleId);
            var original=Example(SampleId,"openai");
            WriteHistory(old,original);
            IO.Write(Path.Combine(official,"session_index.jsonl"),IO.Utf8.GetBytes(IO.Serialize(new {id=SampleId,
                thread_name="我的测试 1",updated_at="2026-12-19T01:00:00Z"})+"\n"));
            string auth=Path.Combine(official,"not-a-conversation.json");
            File.WriteAllText(auth,"marker");
            var before=File.ReadAllBytes(new Provider(relay).FileName);
            Func<HistoryResult> sync=()=>HistorySync.Run(prefs,desktop.CLI,Console.WriteLine,CancellationToken.None);
            var first=sync();
            Console.WriteLine(IO.Serialize(first));
            Test(first.added==1 && first.warnings==0 && File.ReadAllBytes(dest).SequenceEqual(Example(SampleId,Provider.Id)),
                "first official to relay import and native index");
            Test(File.ReadAllBytes(old).SequenceEqual(original) && File.ReadAllBytes(new Provider(relay).FileName).SequenceEqual(before)
                && !File.Exists(Path.Combine(relay,Path.GetFileName(auth))),"source and billing settings unchanged, no other files copied");
            using(var server=new CodexAppServer(desktop.CLI,relay,CancellationToken.None)){
                Test(server.IndexHistory(SampleId,dest,Provider.Id).name=="我的测试 1","native title applied");
            }
            var again=sync();var stamp=File.GetLastWriteTimeUtc(dest);
            Test(again.added==0 && again.updated==0 && again.warnings==0 && sync().indexed==0 &&
                File.GetLastWriteTimeUtc(dest)==stamp,"second sync is idempotent and later fast path skips native scan");
            var extra=IO.Utf8.GetBytes(TestLine("event_msg",new {type="user_message",message="a later question",images=new object[0],local_images=new object[0],text_elements=new object[0]},7));
            using(var f=File.Open(dest,FileMode.Append))f.Write(extra,0,extra.Length);
            prefs.mode="direct";
            var back=sync();Console.WriteLine(IO.Serialize(back));
            Test(back.updated==1 && back.warnings==0 && File.ReadAllBytes(old).SequenceEqual(original.Concat(extra)),
                "relay continuation merged back into original thread");
            Test(File.ReadAllBytes(IO.Data(@"LocalHistory\previous\Official\"+SampleId+".jsonl")).SequenceEqual(original),
                "previous version retained while extending a conversation");
            var p=prefs.Prepare("另一个");prefs.Add(p);
            string third=prefs.ActiveHome();
            Provider.PrepareHome(third,false);
            Test(sync().added==1 && File.ReadAllBytes(HistoryPath(third,SampleId)).SequenceEqual(original.Concat(extra)),
                "additional official account inherits most complete history");
            string other=HistoryPath(relay,OtherId,true,true);
            WriteHistory(other,Example(OtherId,Provider.Id));
            var more=sync();
            Test(more.added==1 && more.warnings==0 && File.ReadAllBytes(HistoryPath(third,OtherId,true)).SequenceEqual(Example(OtherId,"openai")),
                "archived zstd history stays archived");
            using(var server=new CodexAppServer(desktop.CLI,third,CancellationToken.None))server.ArchiveHistory(SampleId,true);
            prefs.mode="relay";
            var moved=sync();Console.WriteLine(IO.Serialize(moved));
            Test(moved.warnings==0 && File.Exists(HistoryPath(relay,SampleId,true)) && !File.Exists(dest),
                "archive state carried by native Codex API");
            using(var server=new CodexAppServer(desktop.CLI,relay,CancellationToken.None))server.ArchiveHistory(SampleId,false);
            prefs.mode="direct";sync();
            Test(File.Exists(HistoryPath(third,SampleId)) && !File.Exists(HistoryPath(third,SampleId,true)),
                "native unarchive returns to the live list");
            string local=HistoryPath(third,SampleId);
            File.AppendAllText(local,TestLine("event_msg",new {type="user_message",message="a"},8),IO.Utf8);
            File.AppendAllText(dest,TestLine("event_msg",new {type="user_message",message="b"},8),IO.Utf8);
            string conflictBefore=IO.HashFile(local),sourceBefore=IO.HashFile(dest);
            Test(sync().conflicts==1 && IO.HashFile(local)==conflictBefore && IO.HashFile(dest)==sourceBefore,
                "diverged copies are never truncated or overwritten");
            File.Delete(HistoryPath(third,OtherId,true));
            Test(sync().removed==1 && !File.Exists(HistoryPath(third,OtherId,true)),"deleted local thread not silently resurrected");
        }
    }
}
