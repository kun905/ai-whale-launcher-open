// SPDX-License-Identifier: AGPL-3.0-only
// Exercise the actual native provider switch and the official CLI viewer,
// using only generated fixtures, a temporary .codex and the suite's data root.
using System;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace AIWhale {
    internal static partial class Suite {
        // Simulate a conversation made after the first switch. Populate the
        // paginated store offline, just as the native client would. The viewer
        // checks below only list/read, never resume, repair or submit a turn.
        static void NewSharedChat(StoreApp desktop,string home,string folder,string id){
            if(!home.StartsWith(Path.Combine(Path.GetTempPath(),"whale-qa-original-")) ||
               home!=SharedConfig.Home(false))throw new InvalidOperationException();
            var stop=CancellationToken.None;
            var file=new HistoryFile{Id=id,Home=home,SharedRoot=home,PathName=HistoryPath(home,id),
                Target=true,Shape=new HistoryShape()};
            WriteHistory(file.PathName,IO.Utf8.GetBytes(Segment(id,Provider.SharedId,folder,7,3)));
            file.Refresh();
            foreach(var line in file.Read(Provider.SharedId,stop,file.Shape)){}
            using(var server=new CodexAppServer(desktop.CLI,home,stop,true))
                server.IndexHistory(id,file.PathName,Provider.SharedId);
            using(var workspace=new TimelineWorkspace(stop)){
                workspace.Stage(file);
                bool ready=false;
                CodexAppServer.HydrateCopies(desktop.CLI,workspace,new[]{file},Provider.SharedId,stop,f=>ready=true);
                Test(ready,"new conversation indexed offline on the shared relay route");
                using(var db=ProjectReader.OpenHistory(home,true,stop,true)){
                    db.AttachRebuilt(workspace);
                    db.FillTimeline(file,workspace.Validate(file),()=>{});
                }
            }
        }
        static void SharedHistory(StoreApp desktop){
            string previous=Environment.GetEnvironmentVariable("CODEX_HOME");
            string dbRoot=Environment.GetEnvironmentVariable("CODEX_SQLITE_HOME");
            var roots=HistorySources.DefaultRoots;
            try{
                var scratch=SourceFolder();
                string home=FolderIn(scratch,".codex"),folder=FolderIn(scratch,"共用项目 🐳");
                Environment.SetEnvironmentVariable("CODEX_HOME",home);
                Environment.SetEnvironmentVariable("CODEX_SQLITE_HOME",null);
                HistorySources.DefaultRoots=()=>{throw new InvalidOperationException("unexpected extra profile scan");};
                Test(SharedConfig.Home(false)==home && IO.Root.StartsWith(Path.Combine(Path.GetTempPath(),"whale-qa-")),
                    "shared provider fixture isolated from user profiles");
                var stop=CancellationToken.None;
                string cfg=Path.Combine(home,"config.toml");
                string plain="# 多轮对话\r\nmodel_provider = \"openai\"\r\n[analytics]\r\nenabled = false\r\n";
                File.WriteAllText(cfg,plain,IO.Utf8);
                string old=IO.Data("Relay");
                string third="01a28c09-1642-7771-bd37-8f5766bdc433",fresh="01a28c09-1642-7771-bd37-8f5766bdc434";
                string first=Segment(SampleId,Provider.Id,folder,1,4);
                string branch=Segment(OtherId,Provider.Id,folder,5,1,25,SampleId,IO.Utf8.GetByteCount(first));
                string nested=Segment(third,Provider.Id,folder,6,1,32,OtherId,IO.Utf8.GetByteCount(branch));
                WriteHistory(HistoryPath(old,SampleId,false,true),IO.Utf8.GetBytes(first));
                WriteHistory(HistoryPath(old,OtherId),IO.Utf8.GetBytes(branch));
                WriteHistory(HistoryPath(old,third),IO.Utf8.GetBytes(nested));
                string unchanged=Fingerprint(old);
                var prefs=new Preferences{mode="direct"};
                Func<HistoryResult> import=()=>HistorySync.ImportLegacy(prefs,desktop.CLI,Console.WriteLine,stop,()=>{});
                var added=import();
                Console.WriteLine(IO.Serialize(added));
                Test(added.added==3 && added.updated==0 && added.branches==2 && added.verifiedTurns==6,
                    "import compressed parent and two nested branches with six complete turns");
                string project;
                using(var viewer=new CodexAppServer(desktop.CLI,home,stop,true))
                    project=viewer.ImportProject(LocalProject.Make("鲸鱼项目",new[]{folder}),new[]{SampleId,third}).id;
                var state=new JObject{
                    {"local-projects",new JObject{{"one",EntryForTest("鲸鱼项目",folder)}}},
                    {"project-order",new JArray("one")},
                    {"thread-project-assignments",new JObject{
                        {third,new JObject{{"projectKind","local"},{"projectId","one"}}}}}
                };
                DesktopFixture(home,state);
                var sidebar=Path.Combine(home,ProjectSidebar.Database);
                var json=Path.Combine(home,ProjectSidebar.JsonFile);
                File.WriteAllText(json,state.ToString(),IO.Utf8);
                string sidebarHash=IO.HashFile(sidebar);
                var ids=new[]{SampleId,OtherId,third};
                var hashes=ids.Select(id=>IO.HashFile(HistoryPath(home,id))).ToArray();
                Action<string,bool> verify=(provider,withFresh)=>{
                    string description=provider+(withFresh?" after new chat":" before new chat");
                    Test(IO.HashFile(sidebar)==sidebarHash && JToken.DeepEquals(JObject.Parse(File.ReadAllText(json)),state),
                        "desktop project settings and folder order retained on "+description);
                    using(var viewer=new CodexAppServer(desktop.CLI,home,stop,true)){
                        Test(viewer.ListProjects().Any(p=>p.id==project && p.name=="鲸鱼项目") &&
                            viewer.ContainsForTest(SampleId,project) && viewer.ContainsForTest(third,project),
                            "native project identity and membership retained on "+description);
                        for(int i=0;i<ids.Length;i++){
                            Test(viewer.VisibleOnRoute(ids[i],provider) &&
                                viewer.DisplayedTurns(ids[i]).SequenceEqual(Enumerable.Range(1,4+i).Select(PairAt)),
                                (4+i)+" complete question/reply pairs visible on "+description);
                        }
                        if(withFresh)Test(viewer.VisibleOnRoute(fresh,provider) &&
                            viewer.DisplayedTurns(fresh).SequenceEqual(Enumerable.Range(7,3).Select(PairAt)),
                            "new conversation and replies survive switch on "+description);
                    }
                };
                verify("openai",false);
                var launch=desktop.LaunchInfo(home,third);
                Test(launch.EnvironmentVariables["CODEX_HOME"]==home &&
                    launch.EnvironmentVariables["CODEX_ELECTRON_USER_DATA_PATH"]==null &&
                    launch.EnvironmentVariables["CODEX_SQLITE_HOME"]==null &&
                    !launch.Arguments.Contains("--user-data-dir") && launch.Arguments.Contains("codex://threads/"+third),
                    "desktop uses the original profile, same conversation id and native SQLite home");
                Func<bool,bool,NativeHistoryReport> apply=(relay,restore)=>SharedConfig.Apply(relay,restore,()=>{},null,stop);
                var switched=apply(true,false);
                Console.WriteLine(IO.Serialize(switched));
                Test(switched.ok && switched.backup && switched.rows>=3 && !SharedConfig.Pending(home) &&
                    new Provider(home).State()=="relay","native worker backed up and switched all three conversation rows");
                verify(Provider.SharedId,false);
                var relayCfg=IO.HashFile(cfg);
                var profile=SharedAuth.List(desktop.CLI,home,stop);
                var chats=HistorySync.Recent(home,true,desktop.CLI,stop);
                Test(profile.current==null && chats.Any(c=>c.id==third) && IO.HashFile(cfg)==relayCfg,
                    "account check and browsing recent conversations leave the active route intact");
                HistorySync.VerifySelection(chats.First(c=>c.id==third),home,true,desktop.CLI);
                NewSharedChat(desktop,home,folder,fresh);
                var again=apply(true,false);
                Test(again.ok && again.changed==0,"reopen on the same route does not rewrite conversation files");
                verify(Provider.SharedId,true);
                Test(apply(false,false).ok && File.ReadAllText(cfg)==plain,"explicit switch restores original provider settings");
                verify("openai",true);
                Test(ids.Select(id=>IO.HashFile(HistoryPath(home,id))).SequenceEqual(hashes) && Fingerprint(old)==unchanged,
                    "round trip restores exact branch bytes and never modifies old copies");
                // A longer, divergent legacy copy must not replace a native thread.
                WriteHistory(HistoryPath(old,fresh),IO.Utf8.GetBytes(Segment(fresh,Provider.Id,folder,20,8)));
                var freshHash=IO.HashFile(HistoryPath(home,fresh));
                var repeat=import();
                Test(repeat.added==0 && repeat.updated==0 && repeat.preserved==4 &&
                    IO.HashFile(HistoryPath(home,fresh))==freshHash,"legacy reimport keeps newer native conversation authoritative");
                Test(apply(true,false).ok && apply(false,true).ok && File.ReadAllText(cfg)==plain &&
                    !SharedConfig.Pending(home) && !File.Exists(Path.Combine(home,"auth.json")),
                    "restore finishes without replacing new history or creating account files");
                verify("openai",true);
                // Simulate Codex opening between the config commit and the
                // first write to the index, then require explicit recovery.
                bool interrupted=false;
                try{
                    SharedConfig.Apply(true,false,()=>{
                        if(new Provider(home).State()=="relay"){
                            interrupted=true;
                            throw new OperationCanceledException();
                        }
                    },null,stop);
                }catch(OperationCanceledException){if(!interrupted)throw;}
                Test(interrupted && SharedConfig.Pending(home) && File.ReadAllText(cfg)==plain &&
                    Denied(()=>apply(true,false)),"interrupted switch reverts provider and blocks further switches");
                Test(apply(false,true).ok && !SharedConfig.Pending(home) &&
                    IO.HashFile(HistoryPath(home,fresh))==freshHash,"explicit recovery retains conversations created after first backup");
                apply(true,false);
                const string userEdit="# Preferences saved while using relay\r\n";
                File.AppendAllText(cfg,userEdit,IO.Utf8);
                Test(apply(false,true).ok && File.ReadAllText(cfg)==plain+userEdit,
                    "restore preserves unrelated config edits made after switching");
                const string foreign="model_provider='other'\nmodel='foreign-model'\nprofile='other'\n"+
                    "forced_login_method='api'\nopenai_base_url='https://example.invalid'\n"+
                    "[model_providers.'other']\nbase_url='https://example.invalid/v1'\n"+
                    "[model_providers.other.auth]\ncommand='foreign-login'\n"+
                    "[projects.'D:\\Demo']\ntrust_level='trusted'\n[analytics]\nenabled=false\n";
                var original=IO.Utf8.GetBytes(foreign);
                File.WriteAllBytes(cfg,original);
                Func<bool,NativeHistoryReport> force=relay=>SharedConfig.Apply(relay,false,()=>{},null,stop,true);
                Test(new Provider(home).State()=="external" && Denied(()=>apply(true,false)) &&
                    File.ReadAllBytes(cfg).SequenceEqual(original),"read and import do not take over a foreign provider");
                Test(force(true).ok && new Provider(home).State()=="relay" &&
                    IO.Unprotect(SharedConfig.ArchiveFor(home,original)).SequenceEqual(original),
                    "launch backs up the exact foreign config and replaces the route");
                var managed=File.ReadAllText(cfg);
                Test(managed.Contains(Provider.Block(Provider.SharedId)) && !managed.Contains("example.invalid") &&
                    !managed.Contains("foreign-") && !managed.Contains("profile=") && managed.Contains("trust_level") &&
                    managed.Contains("enabled=false"),"only the selected provider remains and project settings survive");
                verify(Provider.SharedId,true);
                Test(force(true).ok && File.ReadAllText(cfg)==managed,"relaunch produces identical config");
                File.WriteAllText(cfg,foreign.Replace("other",Provider.SharedId),IO.Utf8);
                Test(force(true).ok && File.ReadAllText(cfg)==managed,"relaunch replaces even a conflicting provider with the same name");
                File.WriteAllBytes(cfg,original);
                Test(force(false).ok && new Provider(home).State()=="direct" && !File.ReadAllText(cfg).Contains("example.invalid"),
                    "official launch also overwrites third party configuration");
                verify("openai",true);
                var malformed=IO.Utf8.GetBytes("model_provider = [");
                File.WriteAllBytes(cfg,malformed);
                Test(force(true).ok && IO.Unprotect(SharedConfig.ArchiveFor(home,malformed)).SequenceEqual(malformed) &&
                    File.ReadAllText(cfg)==Provider.EnableShared(""),"malformed TOML archived before starting fresh");
                Test(Provider.LaunchBase(new byte[]{0xff})=="" &&
                    Provider.LaunchBase(IO.Utf8.GetBytes("model_providers={other={name='x'}}\n\"model_provider\"='other'\n")).Trim()=="" &&
                    Denied(()=>Provider.LaunchBase(IO.Utf8.GetBytes("sqlite_home='other'\n"))),
                    "invalid UTF-8 and inline routes handled without crossing storage directories");
                File.WriteAllBytes(cfg,original);
                interrupted=false;
                try{
                    SharedConfig.Apply(true,false,()=>{
                        if(new Provider(home).State()=="relay"){
                            interrupted=true;
                            throw new OperationCanceledException();
                        }
                    },null,stop,true);
                }catch(OperationCanceledException){if(!interrupted)throw;}
                Test(interrupted && SharedConfig.Pending(home) && File.ReadAllBytes(cfg).SequenceEqual(original),
                    "interruption rolls back exact foreign bytes");
                Test(apply(false,true).ok && !SharedConfig.Pending(home) && new Provider(home).State()=="direct" &&
                    !File.Exists(Path.Combine(home,"auth.json")),"official recovery after interrupted takeover leaves auth alone");
                verify("openai",true);
            }finally{
                HistorySources.DefaultRoots=roots;
                Environment.SetEnvironmentVariable("CODEX_SQLITE_HOME",dbRoot);
                Environment.SetEnvironmentVariable("CODEX_HOME",previous);
            }
        }
    }
}
