// SPDX-License-Identifier: AGPL-3.0-only
// Synthetic homes only. Observe transient writes as well as final bytes.
using System;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace AIWhale {
    internal static partial class Suite {
        static JObject PreviewMessage(object value){
            string json=IO.Serialize(value);
            if(new[]{"whale-qa-","Whale question","Whale reply",SampleId,OtherId,":\\","@","private-key",
                "do not rewrite","private-project-title","private-body","private-server"}.Any(json.Contains))
                throw new InvalidDataException("unexpected private data in preview");
            return JObject.Parse(json);
        }
        static void WatchPreview(string root,Action action){
            int changes=0;
            var prior=Fingerprint(root);
            using(var watcher=new FileSystemWatcher(root)){
                watcher.IncludeSubdirectories=true;
                watcher.NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.Size|NotifyFilters.LastWrite;
                watcher.Changed+=(s,e)=>Interlocked.Increment(ref changes);
                watcher.Created+=(s,e)=>Interlocked.Increment(ref changes);
                watcher.Deleted+=(s,e)=>Interlocked.Increment(ref changes);
                watcher.Renamed+=(s,e)=>Interlocked.Increment(ref changes);
                watcher.Error+=(s,e)=>Interlocked.Increment(ref changes);
                watcher.EnableRaisingEvents=true;
                action();
                Thread.Sleep(90);
                Test(changes==0 && prior==Fingerprint(root),"preview generates no writes, including temporary files");
            }
        }
        static void PreviewTests(){
            var token=CancellationToken.None;
            string scratch=SourceFolder(),home=FolderIn(scratch,"source");
            string first=FolderIn(scratch,"项目一"),child=FolderIn(first,"lib");
            string target=FolderIn(scratch,"新位置"),next=FolderIn(scratch,"项目一备份");
            string other=FolderIn(scratch,@"other\项目一"),nested=FolderIn(first,"嵌套");
            string unc=@"\\private-server.invalid\private-share\NET";
            string drive=Enumerable.Range(68,23).Select(n=>(char)n+@":\旧盘").
                First(x=>!Environment.GetLogicalDrives().Contains(x.Substring(0,3)));
            Test(ProjectPreview.Clean(@"\\")==null && ProjectPreview.Clean(@"C:\Demo ")==null &&
                ProjectPreview.Clean(@"C:\..\Demo")==null && ProjectPreview.Clean(@"\\?\UNC\host\share\item")==@"\\host\share\item",
                "malformed paths cannot abort or silently redirect a preview");
            var projects=new JObject{
                {"a",EntryForTest("private-project-title",first,first.ToUpperInvariant(),first.Replace('\\','/'))},
                {"b",EntryForTest("private-project-title",other)},
                {"c",EntryForTest("nested",nested)},
                {"d",EntryForTest("offline",drive)},
                {"e",EntryForTest("unc",unc)},
                {"f",EntryForTest("secret",Path.Combine(scratch,"someone@example.test"))},
                {"g",EntryForTest("secret",Path.Combine(scratch,"sk-private-key"))},
                {"h",EntryForTest("missing",Path.Combine(scratch,"不存在"))}
            };
            for(int i=0;i<23;i++)projects["p"+i]=EntryForTest("title",Path.Combine(scratch,"批次"+i));
            var sidebar=Path.Combine(home,ProjectSidebar.JsonFile);
            File.WriteAllText(sidebar,new JObject{{"local-projects",projects}}.ToString(),IO.Utf8);
            var parent=Segment(SampleId,"openai",child,1,1);
            var branch=Segment(OtherId,"openai",next,2,1,7,SampleId,IO.Utf8.GetByteCount(parent));
            WriteHistory(HistoryPath(home,SampleId,false,true),IO.Utf8.GetBytes(parent));
            WriteHistory(HistoryPath(home,OtherId,true),IO.Utf8.GetBytes(branch));
            string third=Guid.NewGuid().ToString("D");
            WriteHistory(HistoryPath(home,third),IO.Utf8.GetBytes(TestLine("session_meta",
                new{id=third,cwd=next,forked_from_id=OtherId},0)+"private-body\n"));
            SampleAt(home,Guid.NewGuid().ToString("D"),nested);
            SampleAt(home,Guid.NewGuid().ToString("D"),drive+@"\src");
            SampleAt(home,Guid.NewGuid().ToString("D"),unc+@"\src");
            for(int i=0;i<24;i++)SampleAt(home,Guid.NewGuid().ToString("D"),other);
            Func<string,ProjectPreview> scan=root=>new ProjectPreview(root,token,x=>{});
            ProjectPreview catalog=null;
            string selected=null,row=null;
            WatchPreview(scratch,()=>{
                catalog=scan(home);
                var page=PreviewMessage(catalog.Page("",-1));
                Test((int)page["page"]==0 && page["items"].Count()==20 && (int)page["total"]==32 &&
                    (int)page["unknown"]==0 && (string)page["warning"]=="","paged project inventory deduplicates case and separators");
                Test(PreviewMessage(catalog.Page("",Int32.MaxValue))["items"].Count()==12 &&
                    (int)PreviewMessage(catalog.Page("private",0))["total"]==0,"search only sanitized labels and clamp large pages");
                var net=PreviewMessage(catalog.Page("net",0))["items"].Single();
                Test((int)net["count"]==1 && net["status"].ToString().Contains("未探测"),"UNC metadata grouped without contacting network shares");
                Test(PreviewMessage(catalog.Page("旧盘",0))["items"].Single()["status"].ToString()=="未连接" &&
                    PreviewMessage(catalog.Page("不存在",0))["items"].Single()["status"].ToString()=="找不到",
                    "offline volume and missing local folder are distinct");
                Test((int)PreviewMessage(catalog.Page("嵌套",0))["items"].Single()["count"]==1,
                    "deepest explicit project wins over ancestor");
                var search=PreviewMessage(catalog.Page("项目一",0))["items"];
                Test(search.Count()==3 && search.Count(i=>(string)i["label"]=="项目一")==2,"same names stay separate and prefix siblings are not merged");
                string many=(string)search.Single(i=>(int)i["count"]==24)["key"];
                Test(PreviewMessage(catalog.Select(many,token))["items"].Count()==20 &&
                    PreviewMessage(catalog.Detail(many,99,token))["items"].Count()==4,"thread list keeps independent page limits");
                selected=(string)search.Single(i=>(int)i["count"]==1)["key"];
                var detail=PreviewMessage(catalog.Select(selected,token));
                Test((int)detail["affected"]==1 && (int)detail["related"]==2 && (int)detail["compressed"]==1 &&
                    (int)detail["archived"]==1 && detail["warnings"].ToString().Contains("同名") &&
                    detail["warnings"].ToString().Contains("嵌套"),"read compressed header, archived branch and grandchild across projects");
                row=(string)detail["items"][0]["key"];
                Test((int)detail["items"][0]["children"]==1 && detail["items"].Any(i=>(string)i["parent"]==SampleId.Substring(28)),
                    "parent/child identifiers reduced to suffixes");
                Test(PreviewMessage(catalog.Pick(selected,first.ToUpperInvariant(),token))["warnings"].ToString().Contains("大小写") &&
                    PreviewMessage(catalog.Pick(selected,nested,token))["warnings"].ToString().Contains("原目录重叠") &&
                    PreviewMessage(catalog.Pick(selected,other,token))["warnings"].ToString().Contains("其他项目") &&
                    PreviewMessage(catalog.Pick(selected,home,token))["warnings"].ToString().Contains("本机记录"),
                    "case-only, nested, other project and source overlap warnings");
                var picked=PreviewMessage(catalog.Pick(selected,target,token));
                Test((string)picked["candidate"]=="新位置" && catalog.LocalPaths(row).Contains(Path.Combine(target,"lib")) &&
                    !catalog.LocalPaths((string)picked["items"][1]["key"]).Contains("预计工作目录"),
                    "only matching subfolders map in native dialog");
                bool invalid=false;
                try{catalog.Pick(selected,@"C:\",token);}catch(InvalidDataException){invalid=true;}
                Test(invalid && catalog.LocalPaths(selected).Contains(target),"invalid picker result leaves the prior preview intact");
                var oldDrive=(string)PreviewMessage(catalog.Page("旧盘",0))["items"][0]["key"];
                bool stale=false;
                try{catalog.LocalPaths(row);}catch(InvalidDataException){stale=true;}
                Test(stale,"list navigation revokes row handles");
                var previous=PreviewMessage(catalog.Select(oldDrive,token));
                PreviewMessage(catalog.Pick(oldDrive,target,token));
                Test(catalog.LocalPaths((string)previous["items"][0]["key"]).Contains(Path.Combine(target,"src")),
                    "drive relocation preserves a descendant path");
                bool rejected=false;
                try{catalog.Select(first,token);}catch(System.Collections.Generic.KeyNotFoundException){rejected=true;}
                Test(rejected,"bridge cannot inject a raw path instead of a handle");
                using(var cancel=new CancellationTokenSource()){
                    bool stopped=false;
                    try{new ProjectPreview(home,cancel.Token,p=>cancel.Cancel());}catch(OperationCanceledException){stopped=true;}
                    Test(stopped,"cancel mid-inventory");
                }
            });
            catalog.Select(selected,token);
            catalog.Pick(selected,target,token);
            File.AppendAllText(sidebar," ");
            Test(catalog.LocalPaths(row).Contains("重新扫描") && !catalog.LocalPaths(row).Contains("预计工作目录"),
                "changed sidebar invalidates path mapping");
            catalog=scan(home);
            selected=(string)PreviewMessage(catalog.Page("项目一",0))["items"].Single(i=>(int)i["count"]==1)["key"];
            catalog.Select(selected,token);
            File.AppendAllText(HistoryPath(home,SampleId,false,true),"x");
            var staleDetail=PreviewMessage(catalog.Pick(selected,target,token));
            Test(staleDetail["items"][0]["issue"].ToString().Contains("已变化") &&
                !catalog.LocalPaths((string)staleDetail["items"][0]["key"]).Contains("预计工作目录"),"changed compressed source suppresses mapping");
            PreviewIndexTests(scratch,first,other);
            PreviewConflictTests(scratch,first);
        }
        static void PreviewIndexTests(string scratch,string root,string other){
            var home=FolderIn(scratch,"db");
            SampleAt(home,SampleId,root);
            var path=Path.Combine(home,"state_5.sqlite");
            IntPtr db;
            if(sqlite3_open(IO.Utf8.GetBytes(path+"\0"),out db)!=0)throw new IOException();
            try{
                var sql="CREATE TABLE projects(id TEXT,name TEXT,position INTEGER);"+
                    "CREATE TABLE project_roots(project_id TEXT,path TEXT,position INTEGER);"+
                    "CREATE TABLE threads(id TEXT,cwd TEXT,archived INTEGER,project_id TEXT);"+
                    "CREATE TABLE thread_spawn_edges(child_thread_id TEXT,parent_thread_id TEXT);"+
                    "INSERT INTO projects VALUES('native','private-project-title',0);"+
                    "INSERT INTO project_roots VALUES('native','"+root.Replace("'","''")+"',0);"+
                    "INSERT INTO threads VALUES('"+SampleId+"','"+root.Replace("'","''")+"',0,'native');"+
                    "INSERT INTO threads VALUES('"+OtherId+"','"+other.Replace("'","''")+"',1,NULL);"+
                    "INSERT INTO thread_spawn_edges VALUES('"+OtherId+"','"+SampleId+"');";
                if(sqlite3_exec(db,IO.Utf8.GetBytes(sql+"\0"),IntPtr.Zero,IntPtr.Zero,IntPtr.Zero)!=0)throw new IOException();
            }finally{sqlite3_close(db);}
            DesktopFixture(home,new JObject{
                {"local-projects",new JObject{{"legacy",EntryForTest("old",other)},{"b",EntryForTest("different",other)}}},
                {"app-server-project-id-by-legacy-project-id-by-host",new JObject{{"local:"+home,new JObject{{"legacy","native"}}}}},
                {"thread-project-assignments",new JObject{{SampleId,new JObject{{"projectKind","local"},{"projectId","b"}}}}}
            });
            WatchPreview(home,()=>{
                var list=new ProjectPreview(home,CancellationToken.None,p=>{});
                var page=PreviewMessage(list.Page("",0));
                var item=page["items"].Single(x=>(int)x["conflicts"]==3);
                var detail=PreviewMessage(list.Select((string)item["key"],CancellationToken.None));
                Test((int)detail["affected"]==1 && (int)detail["related"]==1 && (int)detail["archived"]==1 &&
                    detail["items"][1]["issue"].ToString().Contains("原文"),"read-only SQLite graph retains indexed child even without original");
                Test(detail["warnings"].ToString().Contains("侧栏") && detail["items"][0]["issue"].ToString().Contains("侧栏"),
                    "alias root mismatch and explicit membership conflict are both flagged");
            });
            Action<string> partial=name=>{
                var page=PreviewMessage(new ProjectPreview(home,CancellationToken.None,p=>{}).Page("",0));
                Test(page["warning"].ToString().Contains("不全"),name);
            };
            WatchPreview(home,()=>{
                using(var locked=File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite))
                    partial("locked database flagged as partial");
            });
            File.WriteAllBytes(path+"-wal",new byte[64]);
            WatchPreview(home,()=>partial("nonempty WAL skipped with no sidecars or copies"));
            var alternate=FolderIn(scratch,"custom");
            File.Copy(path,Path.Combine(alternate,"state_5.sqlite"));
            File.WriteAllText(Path.Combine(alternate,"config.toml"),"sqlite_home = 'elsewhere'\n");
            home=alternate;
            WatchPreview(home,()=>partial("custom SQLite storage is not followed"));
        }
        static void PreviewConflictTests(string scratch,string root){
            string home=FolderIn(scratch,"conflicts");
            WriteHistory(HistoryPath(home,SampleId),IO.Utf8.GetBytes(Segment(SampleId,"openai",root,1,1,7,OtherId,21)));
            WriteHistory(HistoryPath(home,OtherId),IO.Utf8.GetBytes(Segment(OtherId,"openai",root,1,1,7,SampleId,21)));
            var id=Guid.NewGuid().ToString("D");
            WriteHistory(HistoryPath(home,id),IO.Utf8.GetBytes(Segment(id,"openai",root,1,1,7,Guid.NewGuid().ToString("D"),21)));
            string extra=Path.Combine(Path.GetDirectoryName(HistoryPath(home,id)),"rollout-fragment_"+id+".jsonl.zst");
            WriteHistory(extra,IO.Utf8.GetBytes(Segment(id,"openai",root,1,1)));
            WriteHistory(HistoryPath(home,Guid.NewGuid().ToString("D")),IO.Utf8.GetBytes("not-json\n"));
            WriteHistory(HistoryPath(home,Guid.NewGuid().ToString("D")),Example(OtherId,"openai"));
            File.WriteAllText(HistoryPath(home,id)+".part2","private-body");
            WatchPreview(home,()=>{
                var list=new ProjectPreview(home,CancellationToken.None,p=>{});
                var page=PreviewMessage(list.Page("",0));
                var detail=PreviewMessage(list.Select((string)page["items"].Single()["key"],CancellationToken.None));
                Test((int)page["unknown"]==3 && (int)detail["total"]==3 && (int)detail["compressed"]==1,
                    "malformed, mismatched, unknown shard and duplicate compressed files cannot inflate conversation count");
                Test(detail["items"].Count(x=>x["issue"].ToString().Contains("循环"))==2 &&
                    detail["items"].Any(x=>x["issue"].ToString().Contains("未找到父对话") && x["issue"].ToString().Contains("分片")),
                    "cyclic and missing parent references remain visible without recursion");
            });
        }
    }
}
