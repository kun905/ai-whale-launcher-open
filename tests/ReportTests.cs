// SPDX-License-Identifier: AGPL-3.0-only
// Only synthetic chat records in a newly allocated QA folder.
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.WinForms;

namespace AIWhale {
    internal static partial class Suite {
        static void ExportWindowTests(){
            var prior=Environment.GetEnvironmentVariable("CODEX_HOME");
            var scratch=SourceFolder();
            var home=FolderIn(scratch,"export-source");
            var output=FolderIn(scratch,"export-destination");
            string md=Path.Combine(output,"private-export.md"),txt=Path.Combine(output,"private-report.txt");
            var sample=Segment(SampleId,"openai",FolderIn(scratch,"private-project"),1,2);
            WriteHistory(HistoryPath(home,SampleId),IO.Utf8.GetBytes(sample));
            Environment.SetEnvironmentVariable("CODEX_HOME",home);
            try{
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using(var host=new MainForm(true)){
                    host.ShowInTaskbar=false;
                    host.StartPosition=FormStartPosition.Manual;
                    host.Location=new System.Drawing.Point(-9000,-9000);
                    int markdownPicks=0,reportPicks=0;
                    host.ExportPicker=markdown=>markdown?(++markdownPicks==1?null:md):(++reportPicks==1?null:txt);
                    var view=(WebView2)host.Controls[0];
                    Exception fault=null;
                    bool complete=false;
                    host.Shown+=async (s,e)=>{
                        try{
                            for(int i=0;i<100 && view.CoreWebView2==null;i++)await Task.Delay(100);
                            var web=view.CoreWebView2;
                            if(web==null)throw new Exception("WebView2 unavailable");
                            await WaitForControl(web,"document.querySelector('#wl-diag-choice').options.length===2");
                            await web.ExecuteScriptAsync(
                                "window.qaEl=x=>document.getElementById('wl-diag-'+x);window.qaEvents=[];"+
                                "window.chrome.webview.addEventListener('message',e=>{if(e.data.type==='diagnostic')qaEvents.push(e.data.data)});"+
                                "qaEl('choice').selectedIndex=1;qaEl('choice').dispatchEvent(new Event('change'))");
                            Func<string,Task<string>> click=name=>web.ExecuteScriptAsync("qaEl('"+name+"').click()");
                            const string canceled="qaEl('status').textContent.includes('已取消')";
                            const string saved="qaEl('status').textContent.includes('已保存')";
                            const string previewing="!qaEl('report-panel').hidden && !qaEl('save-report').disabled";
                            await click("export");
                            await WaitForControl(web,canceled);
                            Test(markdownPicks==1 && Directory.GetFileSystemEntries(output).Length==0,
                                "native picker cancellation leaves no partial Markdown");
                            await click("export");
                            await WaitForControl(web,saved);
                            string exported=File.ReadAllText(md,IO.Utf8);
                            Test(markdownPicks==2 && exported.Contains("Whale question 1") && exported.Contains("Whale reply 2"),
                                "WebView2 exports the selected synthetic chat before any diagnostic");
                            await click("run");
                            await WaitForControl(web,"!qaEl('result').hidden && !qaEl('report').disabled");
                            // Simulate a forged bridge request before a preview was created.
                            await web.ExecuteScriptAsync("window.chrome.webview.postMessage({action:'diag-save-report',serial:9001,value:qaEl('choice').value})");
                            await WaitForControl(web,"qaEvents.some(x=>x.serial===9001)");
                            Test(reportPicks==0 && !File.Exists(txt),"report save requires a host-side preview");
                            await click("report");
                            await WaitForControl(web,previewing);
                            string preview=IO.Parse<string>(await web.ExecuteScriptAsync("qaEl('report-preview').textContent"));
                            Test(reportPicks==0 && preview.Contains(Build.Version) && preview.Contains("INDEX_ABSENT") &&
                                preview.Contains("本段回复  2"),"report preview contains only diagnostic fields before manual save");
                            await click("report-cancel");
                            await WaitForControl(web,"qaEl('report-panel').hidden && !qaEl('report').disabled");
                            Test(reportPicks==0 && !File.Exists(txt),"cancel preview without invoking the native picker");
                            await click("report");
                            await WaitForControl(web,previewing);
                            await click("save-report");
                            await WaitForControl(web,canceled);
                            Test(reportPicks==1 && !File.Exists(txt),"cancel report destination without writing");
                            await click("save-report");
                            await WaitForControl(web,saved);
                            Test(reportPicks==2 && File.ReadAllBytes(txt).SequenceEqual(IO.Utf8.GetBytes(preview)) &&
                                Directory.GetFileSystemEntries(output).Length==2,"saved anonymous report equals the preview byte for byte");
                            string events=await web.ExecuteScriptAsync("JSON.stringify(qaEvents)");
                            Test(!new[]{SampleId,"whale-qa-","Whale question","Whale reply","private-export","private-report",
                                "private-project","export-source","export-destination"}.Any(events.Contains),
                                "WebView2 receives no raw ID, body, local path or export filename");
                            complete=true;
                        }catch(Exception ex){fault=ex;}
                        finally{host.Close();}
                    };
                    WatchPreview(home,()=>Application.Run(host));
                    if(fault!=null)throw fault;
                    Test(complete,"native export and report flows completed with an unchanged source");
                }
            }finally{Environment.SetEnvironmentVariable("CODEX_HOME",prior);}
        }

        static void ReportTests(){
            string version="启动器版本  "+Build.Version;
            const string secret="private@example.invalid\nD:\\private\\file\nsk-fixture\n2026-12-19\n";
            var injected=new DiagnosticReport{raw=secret,index=secret,project=secret,paging=secret};
            injected.Set("INDEX_GAP",secret,secret);
            string serialized=IO.Serialize(injected);
            injected.RecordIndex(4,4,3);
            injected.RecordGaps(0,1,0);
            string preview=AnonymousReport.Render(injected);
            Test(preview==version+"\n检查阶段  核对索引\n结果代码  INDEX_GAP"+
                "\n索引轮次  4\n索引提问  4\n索引回复  3\n缺少轮次条目  0\n缺少消息条目  1\n缺少首问引用  0",
                "report accepts only fixed fields, known codes and measured index counts");
            Test(serialized==IO.Serialize(injected) && injected.summary.Contains(secret) &&
                preview==AnonymousReport.Render(injected),"report counts stay off the bridge and clipboard summary is unchanged");
            foreach(var code in new[]{null,"","INDEX_GAP\n"+secret,"MATCH\0","RAW_CUSTOMER_ID","INDEX_GAP ","page_gap","1234"}){
                injected.Set(code,secret,secret);
                Test(AnonymousReport.Render(injected)==version+"\n检查阶段  对话检查\n结果代码  UNKNOWN",
                    "unclassified report codes cannot inject data or measurements");
            }
            injected.Set("CHANGED",secret,secret);
            Test(AnonymousReport.Render(injected)==version+"\n检查阶段  核对文件状态\n结果代码  CHANGED",
                "changed source never publishes stale measurements");
            bool refused=false;
            try{AnonymousReport.Render(null);}catch(InvalidOperationException){refused=true;}
            Test(refused,"no report without a diagnostic result");

            var scratch=SourceFolder();
            string cwd=FolderIn(scratch,"示例 @ private");
            string first=Segment(SampleId,"openai",cwd,1,2)+TestLine("response_item",
                new{type="function_call",call_id="private-tool",name="private-op",arguments=secret},13);
            string child=Segment(OtherId,"openai",cwd,3,1,14,SampleId,IO.Utf8.GetByteCount(first));
            var family=FolderIn(scratch,"branch");
            WriteHistory(HistoryPath(family,SampleId,false,true),IO.Utf8.GetBytes(first));
            WriteHistory(HistoryPath(family,OtherId,true),IO.Utf8.GetBytes(child));
            var broken=FolderIn(scratch,"broken");
            WriteHistory(HistoryPath(broken,SampleId),IO.Utf8.GetBytes(secret));
            WriteHistory(HistoryPath(broken,OtherId),IO.Utf8.GetBytes(child));
            var legacy=FolderIn(scratch,"legacy");
            WriteHistory(HistoryPath(legacy,SampleId),Example(SampleId,"openai",secret));
            var stop=CancellationToken.None;
            Func<string,string,string> render=(home,id)=>{
                var list=new DiagnosticCatalog(home,stop);
                string key=list.Choices.Single(entry=>entry.Value==id).Key;
                var result=HistoryDiagnostics.Check(list,key,()=>null,step=>{},stop);
                return AnonymousReport.Render(result);
            };
            WatchPreview(scratch,()=>{
                string noDb=version+"\n检查阶段  核对索引\n结果代码  INDEX_ABSENT";
                Test(render(family,SampleId)==noDb+"\n本段轮次  2\n本段提问  2\n本段回复  2\n本段已识别工具调用  1",
                    "compressed transcript reports deduplicated tool and message counts without paths or IDs");
                string local="\n本段轮次  1\n本段提问  1\n本段回复  1\n本段已识别工具调用  0";
                Test(render(family,OtherId)==noDb+local+"\n已核对父记录段数  1\n继承轮次  2\n继承提问  2\n继承回复  2",
                    "archived branch separates local and verified inherited counts");
                Test(render(broken,SampleId)==version+"\n检查阶段  读取原文\n结果代码  RAW_JSON",
                    "invalid source has no invented zero counts or parser details");
                Test(render(broken,OtherId)==version+"\n检查阶段  核对父记录\n结果代码  RAW_JSON"+local,
                    "broken ancestor preserves only verified local counts");
                Test(render(legacy,SampleId)==noDb+"\n本段轮次  1\n本段提问  1\n本段已识别工具调用  0",
                    "legacy event estimates are excluded instead of reported as measured counts");
            });
        }
    }
}
