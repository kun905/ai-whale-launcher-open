// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.WinForms;
using Newtonsoft.Json.Linq;

namespace AIWhale {
    internal sealed partial class ProjectReader {
        // Only the generated six-turn database copies in DiagnosticGapTests.
        // Fingerprint logical rows, not SQLite pages or deleted page contents.
        internal static string GapCaseForTest(string home,string id,string scenario,out string created){
            if(!IO.Root.StartsWith(Path.Combine(Path.GetTempPath(),"whale-qa-")) ||
               home!=Preferences.ProfileHome(Path.GetFileName(home)) || File.Exists(Path.Combine(home,"auth.json")))
                throw new InvalidOperationException();
            using(var store=OpenHistory(home,true,CancellationToken.None)){
                Action<string> change=sql=>{
                    store.Read(sql,0,0,null,id);
                    if(sqlite3_changes(store.db)!=1)throw new InvalidDataException();
                };
                switch(scenario){
                    case "last":case "earlier":case "two":break;
                    case "first-ref":
                        change("UPDATE thread_turns SET first_user_item_id=NULL WHERE thread_id=? AND final_agent_item_id='a-5'");
                        break;
                    case "turn-row":
                        change("DELETE FROM thread_turns WHERE thread_id=? AND final_agent_item_id='a-5'");
                        break;
                    case "cursor":case "cursor-only":
                        change("UPDATE thread_history_projection_state SET next_rollout_byte_offset=next_rollout_byte_offset-1 WHERE thread_id=?");
                        break;
                    case "survivor":case "lost-metadata":
                        change("UPDATE thread_items SET created_at_ms=coalesce(created_at_ms,0)+1 WHERE thread_id=? AND item_id="+
                            (scenario=="survivor"?"'a-5'":"'a-6'"));
                        break;
                    case "conflict":
                        change("UPDATE thread_turns SET final_agent_item_id='a-5' WHERE thread_id=? AND final_agent_item_id='a-6'");
                        break;
                    default:throw new InvalidDataException();
                }
                string stamp=null;
                store.Read("SELECT quote(created_at_ms) FROM thread_items WHERE thread_id=? AND item_id='a-6' "+
                    "AND item_type='agentMessage'",1,1,r=>stamp=r[0],id);
                if(stamp==null)throw new InvalidDataException();
                created=stamp;
                if(scenario=="earlier" || scenario=="two")
                    change("DELETE FROM thread_items WHERE thread_id=? AND item_id='a-5' AND item_type='agentMessage'");
                if(scenario!="earlier" && scenario!="cursor-only" && scenario!="turn-row" && scenario!="first-ref")
                    change("DELETE FROM thread_items WHERE thread_id=? AND item_id='a-6' AND item_type='agentMessage'");
                var rows=new System.Text.StringBuilder();
                Action<string[]> append=r=>rows.AppendLine(IO.Serialize(r));
                store.Read("SELECT "+Turns+" FROM thread_turns WHERE thread_id=? ORDER BY turn_id",15,6,append,id);
                store.Read("SELECT "+Items.Replace("item_json","hex(item_json)")+
                    " FROM thread_items WHERE thread_id=? ORDER BY turn_id,item_id",10,64,append,id);
                store.Read("SELECT "+Projection+" FROM thread_history_projection_state WHERE thread_id=?",5,1,append,id);
                return IO.Hash(IO.Utf8.GetBytes(rows.ToString()));
            }
        }
    }
    internal static partial class Suite {
        static void DiagnosticWindow(string home){
            var prior=Environment.GetEnvironmentVariable("CODEX_HOME");
            var before=Fingerprint(home);
            Environment.SetEnvironmentVariable("CODEX_HOME",home);
            try{
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using(var host=new MainForm(true)){
                    host.ShowInTaskbar=false;
                    host.StartPosition=FormStartPosition.Manual;
                    host.Location=new System.Drawing.Point(-9000,-9000);
                    var view=(WebView2)host.Controls[0];
                    Exception fault=null;
                    bool complete=false;
                    host.Shown+=async (s,e)=>{
                        try{
                            for(int i=0;i<100 && view.CoreWebView2==null;i++)await Task.Delay(100);
                            var web=view.CoreWebView2;
                            if(web==null)throw new Exception("WebView2 unavailable");
                            await WaitForControl(web,"document.querySelector('#wl-diag-choice').options.length===2");
                            await web.ExecuteScriptAsync("const d=document.querySelector('#wl-diag-choice');d.selectedIndex=1;d.dispatchEvent(new Event('change'));document.querySelector('#wl-diag-run').click()");
                            await WaitForControl(web,"!document.querySelector('#wl-diag-result').hidden");
                            complete=await web.ExecuteScriptAsync("document.querySelector('#wl-diag-status').textContent.includes('INDEX_ABSENT') && document.querySelector('#wl-diag-raw').textContent.includes('回复 6')")=="true";
                        }catch(Exception ex){fault=ex;}
                        finally{host.Close();}
                    };
                    Application.Run(host);
                    if(fault!=null)throw fault;
                    Test(complete && before==Fingerprint(home),"WebView2 diagnostic-only startup, picker, native bridge and immutable fixture");
                }
            }finally{Environment.SetEnvironmentVariable("CODEX_HOME",prior);}
        }

        static void PagingFailures(){
            var token=CancellationToken.None;
            var turns=new[]{"T"};
            var empty=new CodexAppServer.ProbePage{data=new CodexAppServer.ProbeTurn[0]};
            Test(CodexAppServer.WalkPages(turns,c=>empty,token).StartsWith("不完整"),"premature page end");
            empty.nextCursor="repeat";
            bool rejected=false;
            try{CodexAppServer.WalkPages(turns,c=>empty,token);}catch(InvalidDataException){rejected=true;}
            Test(rejected,"repeated cursor refused");
        }
        static DiagnosticReport InspectFixture(string home,string id=SampleId,string cli=null,string gapCase=null){
            var stop=CancellationToken.None;
            var before=Fingerprint(home);
            int changes=0;
            DiagnosticReport report;
            using(var watcher=new FileSystemWatcher(home)){
                watcher.IncludeSubdirectories=true;
                watcher.NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.Size|NotifyFilters.LastWrite;
                watcher.Changed+=(s,e)=>Interlocked.Increment(ref changes);
                watcher.Created+=(s,e)=>Interlocked.Increment(ref changes);
                watcher.Deleted+=(s,e)=>Interlocked.Increment(ref changes);
                watcher.Renamed+=(s,e)=>Interlocked.Increment(ref changes);
                watcher.Error+=(s,e)=>Interlocked.Increment(ref changes);
                watcher.EnableRaisingEvents=true;
                var catalog=new DiagnosticCatalog(home,stop);
                var key=catalog.Choices.Single(x=>x.Value==id).Key;
                report=HistoryDiagnostics.Check(catalog,key,()=>cli,msg=>{},stop);
                Thread.Sleep(80);
                if(changes!=0 || before!=Fingerprint(home))throw new Exception("diagnostic touched source");
            }
            var json=IO.Serialize(report);
            if(json.Contains("Whale question") || json.Contains("Whale reply") || json.Contains(id) ||
               json.Contains("示例项目") || json.Contains("whale-qa-") || json.Contains("@"))
                throw new Exception("private diagnostic output");
            Console.WriteLine(Path.GetFileName(home)+" "+report.code+" "+report.raw+" / "+report.index+" / "+report.paging);
            // Persist only a relative manifest of these generated fixtures.
            var files=Directory.GetFiles(home,"*",SearchOption.AllDirectories)
                .Where(x=>x.EndsWith(".jsonl") || x.EndsWith(".zst") || x.Contains(ProjectReader.HistoryDatabase) ||
                    x.EndsWith("config.toml") || x.EndsWith(".part2"))
                .Select(x=>new {name=x.Substring(home.Length+1),sha256=IO.HashFile(x)}).ToArray();
            Console.WriteLine("M01 "+IO.Serialize(new{fixture=gapCase??Path.GetFileName(home),provider=gapCase!=null || home==IO.Data("Relay") ||
                Path.GetFileName(home)=="wal"?Provider.Id:"openai",files,report.code,report.raw,report.index,report.paging}));
            return report;
        }
        static void DiagnosticGapTests(byte[] raw){
            var source=IO.Data("Relay");
            var original=Fingerprint(source);
            string baseline=null,stamp=null,summary=null;
            foreach(var scenario in new[]{"last","earlier","cursor-only","cursor","survivor","lost-metadata","two","conflict","first-ref","turn-row"}){
                string home=Preferences.ProfileHome(Guid.NewGuid().ToString("N"));
                var path=HistoryPath(home,SampleId);
                WriteHistory(path,raw);
                File.Copy(Path.Combine(source,ProjectReader.HistoryDatabase),Path.Combine(home,ProjectReader.HistoryDatabase));
                string created;
                var state=ProjectReader.GapCaseForTest(home,SampleId,scenario,out created);
                var result=InspectFixture(home,SampleId,null,"gap-"+scenario);
                Test(File.ReadAllBytes(path).SequenceEqual(raw),"M5 unchanged synthetic rollout "+scenario);
                if(scenario=="last"){
                    Test(result.code=="INDEX_GAP" && result.index.Contains("6 轮 · 提问 6 · 回复 5") &&
                        result.index.EndsWith("缺少 1 条消息"),
                        "M5 single missing reply retains all six turn rows");
                    baseline=state;stamp=created;summary=result.summary;
                }else if(scenario=="cursor-only"){
                    Test(result.code=="INDEX_PARTIAL","M5 offset mismatch alone is partial");
                }else if(scenario=="first-ref"){
                    Test(result.code=="INDEX_GAP" && result.index.EndsWith("缺少 1 个首问引用"),
                        "M5 a missing first reference is distinct from a missing message");
                }else if(scenario=="turn-row"){
                    Test(result.code=="INDEX_GAP" && result.index.Contains("缺少 1 个轮次条目"),
                        "M5 a missing turn row is distinct from a missing reply");
                }else if(scenario=="cursor"){
                    Test(result.code=="INDEX_GAP" && state!=baseline && result.summary!=summary &&
                        result.index.Contains("进度或末条引用也需核对"),"M5 gap no longer hides a stale cursor");
                }else if(scenario=="two"){
                    Test(result.code=="INDEX_GAP" && result.index.Contains("缺少 2 条消息"),"M5 two missing replies share the gap code");
                }else if(scenario=="conflict"){
                    Test(result.code=="INDEX_CONFLICT","M5 conflicting final reference takes precedence over gap");
                }else if(scenario=="lost-metadata"){
                    // Artificial +1 ms before deletion, not a claim that native replay is nondeterministic.
                    Test(created!=stamp && state==baseline && result.summary==summary,
                        "M5 identical rollout and remaining rows cannot distinguish two prior created_at_ms values");
                }else{
                    Test(state!=baseline && result.summary==summary,"M5 same gap summary with different index "+scenario);
                }
            }
            Test(Fingerprint(source)==original,"M5 gap experiments leave control database and rollout intact");
        }
        static void DiagnosticTests(StoreApp desktop){
            Guid nonce;
            var name=Path.GetFileName(IO.Root);
            if(!name.StartsWith("whale-qa-") || !Guid.TryParseExact(name.Substring(9),"N",out nonce) ||
               IO.Root!=Path.Combine(Path.GetTempPath(),name) ||
               Provider.DefaultHome()!=IO.Data("fake-home"))throw new InvalidOperationException();
            var root=SourceFolder();
            var folder=FolderIn(root,"示例项目");
            var six=Segment(SampleId,"openai",folder,1,6);
            var one=String.Join("\n",six.Split('\n').Take(4))+"\n";
            Action<string,string,bool,bool> fixture=(key,data,archived,zip)=>{
                var home=FolderIn(root,key);
                WriteHistory(HistoryPath(home,SampleId,archived,zip),IO.Utf8.GetBytes(data));
            };
            fixture("first",one,false,false);
            fixture("full",six,false,false);
            fixture("compressed",six,false,true);
            fixture("archive",six,true,false);
            fixture("tail",six+"{\"type\":",false,false);
            fixture("legacy",IO.Utf8.GetString(Example(SampleId,"openai")),false,false);
            fixture("offline",Segment(SampleId,"openai",Path.Combine(root,"missing"),1,6),false,false);
            fixture("branch",six,false,true);
            var branch=Segment(OtherId,"openai",folder,7,1,37,SampleId,IO.Utf8.GetByteCount(six));
            WriteHistory(HistoryPath(Path.Combine(root,"branch"),OtherId),IO.Utf8.GetBytes(branch));
            Test(six.StartsWith(one) && one.Contains("Whale question 1") && !one.Contains("Whale reply") &&
                six.Contains("Whale reply 6"),"same first message, question only versus six pairs");
            var prefs=new Preferences{mode="relay"};
            var target=prefs.ActiveHome();
            if(target!=IO.Data("Relay"))throw new InvalidOperationException();
            Provider.PrepareHome(target,true);
            var path=HistoryPath(target,SampleId);
            WriteHistory(path,IO.Utf8.GetBytes(Segment(SampleId,Provider.Id,folder,1,6)));
            using(var viewer=new CodexAppServer(desktop.CLI,target,CancellationToken.None,true)){
                var meta=viewer.IndexHistory(SampleId,path,Provider.Id);
                Test(meta.preview.Contains("Whale question 1") && viewer.DisplayedTurns(SampleId).Length==0,
                    "simulated first preview with empty pages");
            }
            HistorySources.DefaultRoots=()=>new[]{Path.Combine(root,"full")};
            var result=RunProjects(prefs,desktop);
            Test(result.verifiedTurns==6,"temporary known-good six turn index");
            using(var viewer=new CodexAppServer(desktop.CLI,target,CancellationToken.None,true))
                Test(viewer.DisplayedTurns(SampleId).SequenceEqual(Enumerable.Range(1,6).Select(PairAt)),
                    "fixture control, six ordered pairs across pages");
            var ok=InspectFixture(target,SampleId,desktop.CLI);
            Test(ok.code=="MATCH" && ok.paging.Contains("6/6") && ok.paging.Contains("3 页"),"matched source and offline three-page replay");
            var priorBytes=File.ReadAllBytes(path);
            File.WriteAllText(path,IO.Utf8.GetString(priorBytes).Replace("\"a-6\"","\"a-0\""),IO.Utf8);
            Test(InspectFixture(target).code=="INDEX_CONFLICT","equal counts, different message ID");
            File.WriteAllBytes(path,priorBytes);
            var dbPath=Path.Combine(target,ProjectReader.HistoryDatabase);
            var walHome=FolderIn(root,"wal");
            WriteHistory(HistoryPath(walHome,SampleId),priorBytes);
            File.Copy(dbPath,Path.Combine(walHome,ProjectReader.HistoryDatabase));
            File.WriteAllBytes(Path.Combine(walHome,ProjectReader.HistoryDatabase+"-wal"),new byte[64]);
            Test(InspectFixture(walHome).code=="INDEX_WAL","non-empty WAL fails closed without copying");
            using(var writer=new FileStream(dbPath,FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite)){
                var catalog=new DiagnosticCatalog(target,CancellationToken.None);
                Test(HistoryDiagnostics.Check(catalog,catalog.Choices.Single().Key,()=>null,p=>{},CancellationToken.None).code=="INDEX_LOCKED",
                    "exclusive write protection while SQLite is busy");
            }
            DiagnosticGapTests(priorBytes);
            ProjectReader.SimulateGap(target,SampleId);
            Test(File.ReadAllText(path).Contains("Whale reply 6"),"missing index entry leaves raw reply intact");
            var gap=InspectFixture(target);
            Test(gap.code=="INDEX_GAP" && gap.index.Contains("回复 5"),"genuine missing item reference");
            Func<string,DiagnosticReport> inspect=key=>InspectFixture(Path.Combine(root,key));
            Test(inspect("first").code=="NO_REPLY","question only");
            Test(inspect("full").raw.Contains("提问 6 · 回复 6"),"six pairs without double counts");
            Test(inspect("compressed").raw.Contains("回复 6"),"compressed");
            Test(inspect("archive").raw.Contains("归档"),"archive");
            var tail=inspect("tail");
            Test(tail.code=="RAW_TAIL" && tail.raw.Contains("第 38 行"),"truncated last line with exact line number");
            Test(inspect("legacy").raw.Contains("提问 1 · 回复 1"),"fallback response evidence");
            Test(inspect("offline").project.Contains("不可访问"),"unavailable project");
            Test(InspectFixture(Path.Combine(root,"branch"),OtherId).raw.Contains("另继承 6 轮"),"verified compressed parent");
            fixture("tools",six+TestLine("response_item",new{type="function_call",call_id="tool",name="fake"},37),false,false);
            Test(inspect("tools").raw.Contains("回复 6 · 工具 1"),"tools are not replies");
            fixture("foreign",six.Replace(SampleId,OtherId),false,false);
            Test(inspect("foreign").code=="RAW_ID","mismatched metadata");
            fixture("duplicate",six,false,false);fixture("duplicate",six,true,true);
            Test(inspect("duplicate").code=="RAW_AMBIGUOUS","ambiguous copy");
            fixture("parts",six,false,false);
            File.WriteAllText(HistoryPath(Path.Combine(root,"parts"),SampleId)+".part2","unknown");
            Test(inspect("parts").code=="RAW_AMBIGUOUS","unrecognized split refused");
            fixture("badzip",six,false,true);
            using(var truncated=File.OpenWrite(HistoryPath(Path.Combine(root,"badzip"),SampleId,false,true)))
                truncated.SetLength(truncated.Length-5);
            Test(inspect("badzip").code=="RAW_ZSTD","incomplete compression frame");
            fixture("custom",six,false,false);
            File.WriteAllText(Path.Combine(root,"custom","config.toml"),"sqlite_home='other'");
            Test(inspect("custom").code=="INDEX_CUSTOM","custom database skipped");
            fixture("missing-parent",six,false,false);
            WriteHistory(HistoryPath(Path.Combine(root,"missing-parent"),OtherId),IO.Utf8.GetBytes(branch.Replace(SampleId,Guid.NewGuid().ToString("D"))));
            var missing=InspectFixture(Path.Combine(root,"missing-parent"),OtherId);
            Test(missing.code=="PARENT_MISSING" && missing.raw.Contains("回复 1") && missing.index.Contains("未找到"),
                "missing parent keeps local counts and still checks the local index");
            fixture("schema",six,false,false);
            File.WriteAllBytes(Path.Combine(root,"schema",ProjectReader.HistoryDatabase),new byte[128]);
            Test(inspect("schema").code=="INDEX_SCHEMA","unknown DB format");
            fixture("dedupe",six+six.Split('\n')[5].Replace("\"ordinal\":5","\"ordinal\":37")+"\n",false,false);
            Test(inspect("dedupe").raw.Contains("回复 6"),"response mirror is not another item");
            fixture("same-item",six+six.Split('\n')[4].Replace("\"ordinal\":4","\"ordinal\":37")+"\n",false,false);
            Test(inspect("same-item").raw.Contains("回复 6"),"repeated completed ID is counted once");
            fixture("different",six+six.Split('\n')[4].Replace("\"ordinal\":4","\"ordinal\":37").Replace("Whale reply","conflict")+"\n",false,false);
            Test(inspect("different").code=="RAW_CONFLICT","conflicting payloads for an ID");
            var metadata=TestLine("world_state",new{state="synthetic"},37)+
                TestLine("token_usage_record",new{tokens=2},38)+
                TestLine("inter_agent_communication_metadata",new{synthetic=true},39);
            var modern=six+metadata+TestLine("compacted",new{message="synthetic"},40)+
                TestLine("event_msg",new{type="task_started",turn_id="extra"},41)+
                TestLine("response_item",new{type="message",role="user"},42)+
                TestLine("event_msg",new{type="turn_aborted",turn_id="extra"},43)+
                TestLine("response_item",new{type="message",role="assistant",turn_id="not-local"},44);
            fixture("modern",modern,false,false);
            var modernReport=inspect("modern");
            Test(modernReport.code=="INDEX_ABSENT" && modernReport.raw.Contains("7 轮 · 提问 6 · 回复 6") &&
                modernReport.raw.Contains("中断 1") && modernReport.raw.Contains("未关联响应 1") &&
                modernReport.raw.Contains("上下文压缩 1"),"desktop metadata, context and unbound response mirrors are not extra chat messages");
            fixture("modern-branch",six+metadata,false,true);
            var linked=Segment(OtherId,"openai",folder,7,1,40,SampleId,IO.Utf8.GetByteCount(six+metadata));
            WriteHistory(HistoryPath(Path.Combine(root,"modern-branch"),OtherId),IO.Utf8.GetBytes(linked));
            Test(InspectFixture(Path.Combine(root,"modern-branch"),OtherId).raw.Contains("另继承 6 轮"),
                "metadata retains ordinal and byte position in compressed parent");
            fixture("broken-link",six,false,false);
            WriteHistory(HistoryPath(Path.Combine(root,"broken-link"),OtherId),IO.Utf8.GetBytes(linked));
            Test(InspectFixture(Path.Combine(root,"broken-link"),OtherId).code=="PARENT_BOUNDARY","invalid prefix boundary");
            fixture("new-event",six+TestLine("private-future-event",new{secret="private-marker"},37),false,false);
            var future=inspect("new-event");
            Test(future.code=="RAW_UNSUPPORTED" && future.raw.Contains("第 38 行") && future.raw.Contains("回复 6") &&
                !future.summary.Contains("private-") && future.index.Contains("未找到"),"unknown type preserves counts without echoing private data");
            fixture("ordinal",six+TestLine("world_state",new{},39),false,false);
            Test(inspect("ordinal").code=="RAW_ORDINAL","metadata still requires continuous ordinals");
            fixture("json-error",six+"{\"private-marker\":}\n",false,false);
            var syntax=inspect("json-error");
            Test(syntax.code=="RAW_JSON" && syntax.raw.Contains("第 38 行") && !syntax.summary.Contains("private-marker"),
                "redacted syntax failure");
            fixture("empty","",false,false);
            Test(inspect("empty").code=="RAW_EMPTY","empty source");
            fixture("big-line",six+new string(' ',8*1024*1024)+"\n",false,false);
            Test(inspect("big-line").code=="RAW_LIMIT","line over budget");
            fixture("bom","\uFEFF"+six,false,false);
            Test(inspect("bom").raw.Contains("回复 6"),"UTF-8 BOM before session metadata");
            fixture("locked",six,false,false);
            var lockedHome=Path.Combine(root,"locked");
            var locked=new DiagnosticCatalog(lockedHome,CancellationToken.None);
            using(var writer=new FileStream(HistoryPath(lockedHome,SampleId),FileMode.Open,FileAccess.Write,FileShare.ReadWrite)){
                var lockReport=HistoryDiagnostics.Check(locked,locked.Choices.Single().Key,()=>null,p=>{},CancellationToken.None);
                Test(lockReport.code=="RAW_LOCKED","source file lock is distinguished from parse errors");
            }
            File.AppendAllText(HistoryPath(lockedHome,SampleId),metadata,IO.Utf8);
            Test(HistoryDiagnostics.Check(locked,locked.Choices.Single().Key,()=>null,p=>{},CancellationToken.None).code=="CHANGED",
                "changed since selection");
            PagingFailures();
            var invalid=new DiagnosticCatalog(Path.Combine(root,"full"),CancellationToken.None);
            bool refused=false;
            try{HistoryDiagnostics.Check(invalid,@"..\other",()=>null,p=>{},CancellationToken.None);}
            catch(InvalidDataException){refused=true;}
            Test(refused,"arbitrary bridge paths rejected");
            var watch=Stopwatch.StartNew();
            var large=FolderIn(root,"large");
            using(var stream=new StreamWriter(HistoryPathForLarge(large),false,IO.Utf8)){
                stream.Write(six);
                string filler=new string('x',32768);
                for(int n=37;n<549;n++)stream.Write(TestLine("event_msg",new {type="token_count",padding=filler},n));
            }
            watch.Restart();
            var report=inspect("large");
            Test(report.raw.Contains("回复 6"),"streamed 16 MiB fixture");
            Console.WriteLine("Scan + watcher + fingerprints ms="+watch.ElapsedMilliseconds+" process peak MiB="+Process.GetCurrentProcess().PeakWorkingSet64/1048576);
            var big=new DiagnosticCatalog(large,CancellationToken.None);
            using(var stop=new CancellationTokenSource()){
                bool canceled=false;
                watch.Restart();
                stop.CancelAfter(10);
                try{HistoryDiagnostics.Check(big,big.Choices.Single().Key,()=>null,p=>{},stop.Token);}
                catch(OperationCanceledException){canceled=true;}
                Test(canceled && watch.ElapsedMilliseconds<3000,"cancel while scanning ms="+watch.ElapsedMilliseconds);
            }
            DiagnosticWindow(Path.Combine(root,"full"));
        }
        static string HistoryPathForLarge(string home){
            var path=HistoryPath(home,SampleId);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            return path;
        }
    }
}
