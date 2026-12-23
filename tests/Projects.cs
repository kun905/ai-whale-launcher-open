// SPDX-License-Identifier: AGPL-3.0-only
// Only disposable test homes and synthetic project paths.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace AIWhale {
    internal sealed partial class CodexAppServer {
        internal void DetachForTest(string id){
            Call<DialogRead>("thread/metadata/update",new {threadId=id,projectId=""});
        }
        internal void RemoveForTest(string id){
            Call<EmptyResponse>("project/delete",new {projectId=id});
        }
        internal string ProjectForTest(string thread){
            return Call<DialogRead>("thread/read",new {threadId=thread,includeTurns=false}).thread.projectId;
        }
        internal bool ContainsForTest(string thread,string project){
            return Call<LocalList>("thread/list",new {projectId=project,limit=40,archived=false,
                useStateDbOnly=true}).data.Any(x=>x.id==thread && x.projectId==project);
        }
    }

    internal static partial class Suite {
        static string SourceFolder(){
            string scratch=Path.Combine(Path.GetTempPath(),"whale-qa-original-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            return scratch;
        }
        static string FolderIn(string root,string sub){
            return Directory.CreateDirectory(Path.Combine(root,sub)).FullName;
        }
        static void SampleAt(string home,string id,string folder,bool zipped=false,bool archive=false){
            var bytes=Example(id,"openai","Whale sample "+id.Substring(32));
            var text=IO.Utf8.GetString(bytes);
            text=text.Replace(IO.Serialize(IO.Root),IO.Serialize(folder));
            WriteHistory(HistoryPath(home,id,archive,zipped),IO.Utf8.GetBytes(text));
        }
        static string Fingerprint(string home){
            return String.Join(";",Directory.GetFiles(home,"*",SearchOption.AllDirectories)
                .OrderBy(x=>x).Select(x=>x+IO.HashFile(x)+File.GetLastWriteTimeUtc(x).Ticks));
        }
        static HistoryResult RunProjects(Preferences prefs,StoreApp desktop){
            var result=HistorySync.Run(prefs,desktop.CLI,Console.WriteLine,CancellationToken.None);
            Console.WriteLine(IO.Serialize(result));
            return result;
        }
        static void ProjectTests(StoreApp desktop){
            var scratch=SourceFolder();
            string original=FolderIn(scratch,"原来的 .codex");
            var first=FolderIn(scratch,"Whale 文件夹");
            var second=FolderIn(first,"第二个项目");
            var sub=FolderIn(second,"lib");
            var extra=FolderIn(scratch,"另一个工作目录");
            var empty=FolderIn(scratch,"空项目");
            var named=FolderIn(scratch,@"不同父目录\Whale 文件夹");
            var pending=Path.Combine(scratch,"不存在");
            string loose=Guid.NewGuid().ToString("D"),moved=Guid.NewGuid().ToString("D"),
                remote=Guid.NewGuid().ToString("D"),archived=Guid.NewGuid().ToString("D");
            SampleAt(original,SampleId,sub);
            SampleAt(original,OtherId,extra,true);
            SampleAt(original,loose,first);
            SampleAt(original,moved,sub);
            SampleAt(original,remote,first);
            SampleAt(original,archived,first,false,true);
            string sidebar=Path.Combine(original,".codex-global-state.json");
            var doc=new JObject{
                {"local-projects",new JObject{
                    {"main",EntryForTest("鲸鱼项目",first,extra,first.Replace('\\','/')+"/")},
                    {"child",EntryForTest("嵌套项目",second)},
                    {"empty",EntryForTest("空项目测试",empty)},
                    {"same",EntryForTest("鲸鱼项目",named)},
                    {"missing",EntryForTest("不可用",pending)}
                }},
                {"project-order",new JArray("main","empty","child","same","missing")},
                {"projectless-thread-ids",new JArray(loose)},
                {"thread-project-assignments",new JObject{
                    {moved,new JObject{{"projectKind","local"},{"projectId","main"}}},
                    {remote,new JObject{{"projectKind","remote"},{"projectId","main"}}}
                }},
                {"unrelated",new JObject{{"marker","do not import"}}}
            };
            File.WriteAllText(sidebar,doc.ToString(),IO.Utf8);
            HistorySources.DefaultRoots=()=>new[]{original,original+"\\"};
            var prefs=Preferences.Load();
            Test(prefs.syncProjects && prefs.historySync,"project sync defaults on for existing profiles");
            prefs.mode="relay";
            string target=prefs.ActiveHome();
            Provider.PrepareHome(target,true);
            var config=File.ReadAllBytes(Path.Combine(target,"config.toml"));
            Console.WriteLine("Project fixture "+Path.GetFileName(IO.Root));
            var summary=HistorySources.Inspect(prefs,CancellationToken.None);
            Test(summary.found==6 && summary.projects==5 && summary.projectIssues==0,
                "source inspection counts folder entries independently of thread count");
            string before=Fingerprint(original);
            prefs.SetProjectSync(false);
            Test(!Preferences.Load().syncProjects,"disable project sync separately");
            var noProjects=RunProjects(prefs,desktop);
            Test(noProjects.added==6 && noProjects.projects==0 && noProjects.warnings==0,"simulate beta 3 with all conversations already copied");
            var indexFile=IO.Data(Path.Combine("LocalHistory","index.dpapi"));
            var oldIndex=JObject.Parse(IO.Utf8.GetString(IO.Unprotect(indexFile)));
            oldIndex.Remove("projects");
            IO.Protect(indexFile,IO.Utf8.GetBytes(oldIndex.ToString()));
            using(var rpc=new CodexAppServer(desktop.CLI,target,CancellationToken.None,true))
                Test(rpc.ListProjects().Count==0 && rpc.ProjectForTest(SampleId)==null,"before upgrade sidebar and memberships are empty");
            var savedRollout=File.ReadAllBytes(HistoryPath(target,SampleId));
            prefs.SetProjectSync(true);
            var sync=RunProjects(prefs,desktop);
            Test(sync.indexed==0 && sync.added==0 && sync.updated==0 && sync.projectsAdded==4 && sync.projects==4 &&
                sync.missingProjects==1 && sync.projectIssues==0,"cached history is backfilled including multi-root and empty projects");
            Test(sync.grouped==4,"backfill three conversations plus archived chat");
            WatchPreview(target,()=>{
                var token=CancellationToken.None;
                var preview=new ProjectPreview(target,token,x=>{});
                var list=PreviewMessage(preview.Page("",0));
                var wal=new FileInfo(Path.Combine(target,"state_5.sqlite-wal"));
                bool logPending=wal.Exists && wal.Length>0;
                Test((int)list["unknown"]==0 && (int)list["total"]==5 &&
                    list["items"].Any(x=>(string)x["label"]=="空项目" && (int)x["count"]==0),
                    "M5 CLI fixture retains five roots including two roots of one project and the empty project");
                Test(logPending==list["warning"].ToString().Contains("本机项目索引"),
                    "M5 CLI preview marks native project WAL explicitly when present, pending="+logPending);
                var entry=list["items"].Single(x=>(string)x["label"]=="第二个项目");
                var detail=PreviewMessage(preview.Select((string)entry["key"],token));
                Test(detail["items"].Any(x=>(string)x["code"]==SampleId.Substring(28)),
                    "M5 CLI preview finds nested chat even when project index is busy");
            });
            string primary,child,blank;
            using(var rpc=new CodexAppServer(desktop.CLI,target,CancellationToken.None,true)){
                var projects=rpc.ListProjects();
                Test(projects.Count==4 && projects[0].name=="鲸鱼项目" && projects[1].name=="空项目测试" &&
                    projects[2].name=="嵌套项目" && projects[3].name=="鲸鱼项目","native sidebar order, labels and different paths with the same name");
                primary=projects[0].id;child=projects[2].id;blank=projects[1].id;
                Test(projects[0].roots.Length==2 && projects[0].roots[0].path==first && projects[0].roots[1].path==extra,
                    "primary and secondary folders preserved in order without duplicate paths");
                Test(rpc.ProjectForTest(SampleId)==child && rpc.ContainsForTest(SampleId,child),"native project filter includes nested directory thread");
                Test(rpc.ProjectForTest(OtherId)==primary && rpc.ProjectForTest(moved)==primary &&
                    rpc.ContainsForTest(moved,primary),"secondary root and explicit project assignment beat cwd");
                Test(rpc.ProjectForTest(loose)==null && rpc.ProjectForTest(remote)==null,"unassigned or remote stays unassigned");
                Test(rpc.ProjectForTest(archived)==primary && !rpc.ContainsForTest(archived,primary),"archive stays outside live list");
            }
            Test(File.ReadAllBytes(HistoryPath(target,SampleId)).SequenceEqual(savedRollout) &&
                config.SequenceEqual(File.ReadAllBytes(Path.Combine(target,"config.toml"))) &&
                before==Fingerprint(original) && !Directory.Exists(pending),"preserve rollout bytes, trust settings, original home and missing folders");
            var repeat=RunProjects(prefs,desktop);
            Test(repeat.projectsAdded==0 && repeat.grouped==0 && repeat.projects==4,"repeat is idempotent");
            using(var rpc=new CodexAppServer(desktop.CLI,target,CancellationToken.None,true)){
                rpc.AssignProject(moved,child);
                rpc.DetachForTest(SampleId);
                rpc.RemoveForTest(blank);
            }
            var again=RunProjects(prefs,desktop);
            Test(again.projectsRemoved==1 && again.projectsAdded==0 && again.grouped==0,"do not re-create removed project or reassign detached chat");
            using(var rpc=new CodexAppServer(desktop.CLI,target,CancellationToken.None,true))
                Test(rpc.ListProjects().Count==3 && rpc.ProjectForTest(SampleId)==null &&
                    rpc.ProjectForTest(moved)==child,"manual changes at destination take priority after restart");
            prefs.SetHistorySource(false,null);
            prefs.mode="direct";
            Provider.PrepareHome(prefs.ActiveHome(),false);
            var configFile=Path.Combine(target,"config.toml");
            var reformatted=File.ReadAllText(configFile).Replace(Provider.End,"[desktop]\nlocaleOverride = 'zh-CN'\n"+Provider.End);
            File.WriteAllText(configFile,reformatted,IO.Utf8);
            Test(new Provider(target).State()=="external" && new Provider(target).IsRelaySource(reformatted),
                "inactive relay profile with a moved marker is recognized by content");
            var official=RunProjects(prefs,desktop);
            Test(File.ReadAllText(configFile)==reformatted,"no repairs or writes to the inactive profile");
            Test(official.projects==3 && official.projectsAdded==3 && official.grouped==3 && official.projectIssues==0,
                "another managed profile imports only the existing native projects when original import is off");
            using(var rpc=new CodexAppServer(desktop.CLI,prefs.ActiveHome(),CancellationToken.None,true)){
                var list=rpc.ListProjects();
                Test(list[0].id!=primary && rpc.ProjectForTest(moved)==list[1].id,
                    "local project ids are remapped between independent homes");
            }
            Test(before==Fingerprint(original),"all tests leave original files unchanged");
            Test(!new Provider(target).IsRelaySource(reformatted.Replace(Net.Site,"https://example.invalid")),
                "never accept an altered relay route as a trusted inactive source");
        }
        static JObject EntryForTest(string label,params string[] roots){
            return new JObject{{"name",label},{"rootPaths",new JArray(roots)}};
        }
        // Native system SQLite creates only synthetic settings in the test sandbox.
        [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_open(byte[] name,out IntPtr db);
        [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_exec(IntPtr db,byte[] sql,IntPtr callback,IntPtr arg,IntPtr error);
        [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_close(IntPtr db);
        static void DesktopFixture(string home,JObject values){
            if(!home.StartsWith(Path.Combine(Path.GetTempPath(),"whale-qa-original-")) &&
               !(IO.Root.StartsWith(Path.Combine(Path.GetTempPath(),"whale-qa-")) && home==IO.Data("Relay")))
                throw new InvalidOperationException();
            string path=Path.Combine(home,".codex-global-state.sqlite");
            IntPtr db;
            if(sqlite3_open(IO.Utf8.GetBytes(path+"\0"),out db)!=0)throw new IOException();
            try{
                string sql="PRAGMA user_version=1;CREATE TABLE settings(scope TEXT NOT NULL,key TEXT NOT NULL,value TEXT NOT NULL,PRIMARY KEY(scope,key)) WITHOUT ROWID;";
                foreach(var item in values.Properties()){
                    sql+="INSERT INTO settings VALUES('global','"+item.Name.Replace("'","''")+"','"+
                        item.Value.ToString(Newtonsoft.Json.Formatting.None).Replace("'","''")+"');";
                }
                if(sqlite3_exec(db,IO.Utf8.GetBytes(sql+"\0"),IntPtr.Zero,IntPtr.Zero,IntPtr.Zero)!=0)throw new IOException();
            }finally{sqlite3_close(db);}
        }
        static void ProjectDatabase(StoreApp desktop){
            var source=SourceFolder();
            var original=FolderIn(source,"本机 #1");
            var root=FolderIn(source,"工程");
            var second=FolderIn(source,"第二个");
            var solo=FolderIn(source,"额外");
            var emptyHome=FolderIn(source,"旁路");
            var third=Guid.NewGuid().ToString("D");
            SampleAt(original,SampleId,root);
            SampleAt(original,OtherId,root);
            SampleAt(original,third,second);
            string nativeId;
            using(var rpc=new CodexAppServer(desktop.CLI,original,CancellationToken.None,true)){
                rpc.IndexHistory(SampleId,HistoryPath(original,SampleId),"openai");
                nativeId=rpc.ImportProject(LocalProject.Make("原生项目",new[]{root}),new[]{SampleId}).id;
                rpc.ImportProject(LocalProject.Make("空项目测试",new[]{second}),new string[0]);
            }
            var old=new JObject{
                {"local-projects",new JObject{
                    {"legacy",EntryForTest("旧名",root)},{"legacy-2",EntryForTest("空项目测试",second)}}},
                {"app-server-project-id-by-legacy-project-id-by-host",new JObject{
                    {"local:"+original,new JObject{{"legacy",nativeId}}}}},
                {"thread-project-assignments",new JObject{
                    {OtherId,new JObject{{"projectKind","local"},{"projectId","legacy-2"}}}}},
                {"project-order",new JArray("legacy","legacy-2")},
                {"projectless-thread-ids",new JArray(third)},
                {"unrelated",new JObject{{"test-only",true}}}
            };
            DesktopFixture(original,old);
            File.WriteAllText(Path.Combine(original,".codex-global-state.json"),"incomplete [");
            var legacy=new JObject{
                {"electron-saved-workspace-roots",new JArray("\\\\?\\"+solo,solo.Replace('\\','/')+"/")},
                {"electron-workspace-root-labels",new JObject{{solo,"旧版项目"}}},
                {"project-order",new JArray(solo)}
            };
            File.WriteAllText(Path.Combine(emptyHome,".codex-global-state.json"),legacy.ToString());
            Test(HistorySources.Selected(emptyHome)==emptyHome,"select a projects-only profile without sessions");
            HistorySources.DefaultRoots=()=>new[]{original,emptyHome};
            var prefs=Preferences.Load();prefs.mode="relay";
            Provider.PrepareHome(prefs.ActiveHome(),true);
            DesktopFixture(prefs.ActiveHome(),new JObject{
                {"local-projects",new JObject()},{"project-order",new JArray()},
                {"unrelated",new JObject{{"settings","untouched"}}}
            });
            string before=Fingerprint(source);
            var detected=HistorySources.Inspect(prefs,CancellationToken.None);
            Console.WriteLine("Original sources "+IO.Serialize(detected));
            Test(detected.projects==3 && detected.found==3 && detected.projectIssues==0,"SQLite and legacy JSON roots, use active state instead of stale JSON");
            var first=RunProjects(prefs,desktop);
            Test(first.projectsAdded==3 && first.grouped==2 && first.projectIssues==0,"native db and desktop-only assignments imported");
            var stored=new Dictionary<string,JToken>();
            using(var db=new ProjectReader(prefs.ActiveHome(),null,true,CancellationToken.None))
                db.Sidebar(r=>stored[r[0]]=ProjectSource.Parse(r[1]));
            Test(((JObject)stored["local-projects"]).Count==3 && ((JArray)stored["project-order"]).Count==3 &&
                ((JObject)stored["thread-project-assignments"]).Count==2 &&
                stored["thread-project-membership-host-ids"][SampleId].ToString()=="local" &&
                ((JObject)stored["app-server-project-id-by-legacy-project-id-by-host"]["local:"+prefs.ActiveHome()]).Count==3,
                "existing desktop SQLite now includes all five sidebar fields and mappings");
            Test(!File.Exists(Path.Combine(prefs.ActiveHome(),ProjectSidebar.JsonFile)),"never write stale JSON over active desktop sqlite");
            string current=IO.HashFile(Path.Combine(prefs.ActiveHome(),ProjectSidebar.Database));
            var next=RunProjects(prefs,desktop);
            Test(next.projects==3 && next.projectsAdded==0 && next.grouped==0 &&
                current==IO.HashFile(Path.Combine(prefs.ActiveHome(),ProjectSidebar.Database)),"second launch leaves sidebar unchanged");
            using(var rpc=new CodexAppServer(desktop.CLI,prefs.ActiveHome(),CancellationToken.None,true)){
                var list=rpc.ListProjects();
                Test(list[0].name=="原生项目" && list[2].name=="旧版项目" && list[0].id!=nativeId,"deduplicate aliases and keep native project name");
                Test(rpc.ContainsForTest(SampleId,list[0].id) && rpc.ContainsForTest(OtherId,list[1].id) &&
                    rpc.ProjectForTest(third)==null,"native assignment, renderer-only assignment and projectless retained");
            }
            Test(before==Fingerprint(source),"no SQL writes, journal edits or new sidecars at source");
            Test(!Directory.GetDirectories(IO.Data("LocalHistory"),"scan-*").Any(),"temporary snapshots are removed");
            Test(LocalProject.Normalize(@"\\server\share")==null && LocalProject.Normalize(@"D:\")==null &&
                LocalProject.Normalize(@"C:\data\..\other")==null && LocalProject.Normalize(@"\\?\UNC\server\share")==null &&
                LocalProject.Normalize(@"C:\temp:stream")==null && LocalProject.Normalize("foo")==null,
                "network, device, traversal, drive and relative paths rejected");
            Test(!LocalProject.Usable(IO.Root,new string[0]),"never offer managed directories as workspace roots");
            Test(LocalProject.Make("冲突",new[]{root,@"\\host\share"})==null,"refuse incomplete multiple roots");
            var damaged=FolderIn(source,"damaged");
            File.WriteAllText(Path.Combine(damaged,".codex-global-state.json"),"{\"thread-project-assignments\":{\"test\":{}}}");
            Test(ProjectSource.Read(damaged,damaged,CancellationToken.None).Issues==1,"partial sidebar data rejected");
            HistorySources.DefaultRoots=()=>new[]{damaged};
            var partial=RunProjects(prefs,desktop);
            Test(partial.projectIssues==1 && partial.available==3,"incomplete project file does not hide healthy conversations");
            var cancel=new CancellationTokenSource();cancel.Cancel();
            bool cancelled=false;
            try{ProjectSource.Read(original,original,cancel.Token);}catch(OperationCanceledException){cancelled=true;}
            Test(cancelled,"allow cancellation before reading any database");
            ProjectionGuards(prefs.ActiveHome(),original,root);
        }
        static void ProjectionGuards(string target,string external,string folder){
            var token=CancellationToken.None;
            var database=Path.Combine(target,ProjectSidebar.Database);
            string previous=IO.HashFile(database);
            bool refused=false;
            try{ProjectSidebar.CheckTarget(external);}
            catch(Notice){refused=true;}
            Test(refused,"an original profile can never be a sidebar write destination");
            refused=false;
            try{
                ProjectReader.Commit(target,x=>{},new Dictionary<string,string>{
                    {"project-order","[]"},{"unrelated","{}"}},token);
            }catch(InvalidDataException){refused=true;}
            Test(refused && IO.HashFile(database)==previous,
                "nonproject key aborts the entire transaction including earlier writes");
            var local=IO.Data("Official");
            Directory.CreateDirectory(local);
            var initial=new JObject{{"keep",new JObject{{"prop","unrelated"}}},
                {"local-projects",new JObject()},{"project-order",new JArray()}};
            var json=Path.Combine(local,ProjectSidebar.JsonFile);
            File.WriteAllText(json,initial.ToString());
            var demo=new CodexAppServer.Project{id=Guid.NewGuid().ToString("D"),name="来源测试",
                roots=new[]{new CodexAppServer.Folder{path=folder}}};
            var staged=new ProjectSidebar(local,token);
            staged.Include(demo);
            var changed=initial.DeepClone();
            changed["keep"]["prop"]="changed after read";
            File.WriteAllText(json,changed.ToString());
            Test(Denied(()=>staged.Commit(token,null)) && File.ReadAllText(json)==changed.ToString(),
                "racing JSON change survives instead of being overwritten");
            var retry=new ProjectSidebar(local,token);
            retry.Include(demo);
            retry.Commit(token,null);
            var result=JObject.Parse(File.ReadAllText(json));
            Test(JToken.DeepEquals(result["keep"],changed["keep"]) && ((JObject)result["local-projects"]).Count==1,
                "fresh attempt adds only project keys and preserves unrelated settings");
            var backup=IO.Data(Path.Combine("LocalHistory","before-projects-"+LocalProject.Digest(local).Substring(0,16)+".dpapi"));
            var original=JObject.Parse(IO.Utf8.GetString(IO.Unprotect(backup)));
            Test(original["keep"]==null && !original["local-projects"].HasValues,"encrypted backup contains previous sidebar values only");
            var first=new ProjectSidebar(target,token);
            var late=new ProjectSidebar(target,token);
            var extra=FolderIn(Path.GetDirectoryName(folder),"new folder");
            demo.roots[0].path=extra;
            first.Include(demo);
            first.Commit(token,null);
            string latest=IO.HashFile(database);
            demo.id=Guid.NewGuid().ToString("D");
            demo.roots[0].path=FolderIn(Path.GetDirectoryName(folder),"newer folder");
            late.Include(demo);
            bool changedAgain=false;
            try{late.Commit(token,null);}catch(IOException){changedAgain=true;}
            Test(changedAgain && latest!=previous && latest==IO.HashFile(database),
                "concurrent project update aborts stale SQLite projection");
            var pending=new ProjectSidebar(target,token);
            pending.Include(demo);
            var cts=new CancellationTokenSource();
            bool cancelled=false;
            try{pending.Commit(cts.Token,cts.Cancel);}catch(OperationCanceledException){cancelled=true;}
            Test(cancelled && IO.HashFile(database)==latest,"stop before applying pending project changes");
        }
        // Reproducible offline desktop fixture. Test data only, no accounts.
        // With 'fresh' the desktop creates the SQLite settings store after
        // seeing JSON. With 'existing' it should prefer the v1 SQLite store.
        static void WindowProjects(StoreApp desktop,bool fresh){
            string scratch=SourceFolder();
            var original=FolderIn(scratch,".codex");
            var first=FolderIn(scratch,"Work folder");
            var second=FolderIn(scratch,"另一个目录");
            var empty=FolderIn(scratch,"空白");
            SampleAt(original,SampleId,first);
            SampleAt(original,OtherId,second);
            DesktopFixture(original,new JObject{
                {"local-projects",new JObject{
                    {"one",EntryForTest("鲸鱼项目",first,second)},
                    {"two",EntryForTest("空项目测试",empty)}}},
                {"project-order",new JArray("one","two")}
            });
            HistorySources.DefaultRoots=()=>new[]{original};
            var prefs=new Preferences{mode="relay"};
            string home=prefs.ActiveHome();
            if(!IO.Root.StartsWith(Path.Combine(Path.GetTempPath(),"whale-qa-")) || File.Exists(Path.Combine(home,"auth.json")))
                throw new InvalidOperationException();
            Provider.PrepareHome(home,true);
            if(!fresh){
                DesktopFixture(home,new JObject{{"local-projects",new JObject()},{"project-order",new JArray()}});
                File.WriteAllText(Path.Combine(home,ProjectSidebar.JsonFile),"{\"local-projects\":{}}");
            }
            prefs.syncProjects=false;
            Test(RunProjects(prefs,desktop).added==2,"prepare two synthetic chats with no projects");
            prefs.syncProjects=true;
            var result=RunProjects(prefs,desktop);
            Test(result.projects==2 && result.grouped==2 && result.indexed==0 && result.warnings==0,
                "desktop fixture projects backfilled without touching transcript contents");
            using(var server=new CodexAppServer(desktop.CLI,home,CancellationToken.None,true)){
                var list=server.ListProjects();
                Test(list.Count==2 && list[0].roots.Length==2 && server.ContainsForTest(SampleId,list[0].id) &&
                    server.ContainsForTest(OtherId,list[0].id),"both threads in multi-root project");
            }
            IO.Write(Path.Combine(home,"config.toml"),IO.Utf8.GetBytes(
                "model_provider = 'ai-whale'\n[model_providers.ai-whale]\nname = 'Whale QA'\n"+
                "base_url = 'http://127.0.0.1:1/v1'\nwire_api = 'responses'\n[analytics]\nenabled = false\n"));
            Console.WriteLine("Desktop fixture "+Path.GetFileName(IO.Root));
        }
    }
}
