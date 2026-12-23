// SPDX-License-Identifier: AGPL-3.0-only
// Explicit old-launcher migration. Synthetic fixtures and a disposable home.
using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace AIWhale {
    internal static partial class Suite {
        static void LegacyImport(StoreApp desktop){
            string previous=Environment.GetEnvironmentVariable("CODEX_HOME");
            var roots=HistorySources.DefaultRoots;
            try{
                string scratch=SourceFolder();
                string home=FolderIn(scratch,"native");
                string ignored=FolderIn(scratch,"user-selected");
                Environment.SetEnvironmentVariable("CODEX_HOME",home);
                var prefs=new Preferences{historySync=false,historyFolder=ignored};
                string registered=Guid.NewGuid().ToString("N");
                prefs.profiles.Add(new Profile{id=registered,title="test"});
                string official=IO.Data("Official"),relay=IO.Data("Relay"),profile=Preferences.ProfileHome(registered);
                HistorySources.DefaultRoots=()=>{throw new Exception("should never scan extra sources");};
                string onlyProfile=Guid.NewGuid().ToString(),onlyIgnored=Guid.NewGuid().ToString();
                string conflict=Guid.NewGuid().ToString(),tomb=Guid.NewGuid().ToString();
                string onlyIndex=Guid.NewGuid().ToString(),otherProfile=Guid.NewGuid().ToString();
                string cfg=Path.Combine(home,"config.toml");
                File.WriteAllText(cfg,"# native test\n",IO.Utf8);
                string auth=Path.Combine(home,"auth.json");
                string nativeFile=HistoryPath(home,SampleId);
                string text=Segment(SampleId,"openai",scratch,1,4);
                WriteHistory(nativeFile,IO.Utf8.GetBytes(text));
                WriteHistory(HistoryPath(official,SampleId),IO.Utf8.GetBytes(Segment(SampleId,"openai",scratch,1,7)));
                string branch=Segment(OtherId,Provider.Id,scratch,5,1,25,SampleId,
                    IO.Utf8.GetByteCount(Segment(SampleId,Provider.Id,scratch,1,4)));
                WriteHistory(HistoryPath(relay,SampleId),IO.Utf8.GetBytes(Segment(SampleId,Provider.Id,scratch,1,4)));
                WriteHistory(HistoryPath(relay,OtherId),IO.Utf8.GetBytes(branch));
                WriteHistory(HistoryPath(profile,onlyProfile,false,true),IO.Utf8.GetBytes(Segment(onlyProfile,"openai",scratch,10,3)));
                WriteHistory(HistoryPath(ignored,onlyIgnored),Example(onlyIgnored,"openai"));
                WriteHistory(HistoryPath(Preferences.ProfileHome(Guid.NewGuid().ToString("N")),otherProfile),Example(otherProfile,"openai"));
                WriteHistory(HistoryPath(official,conflict),Example(conflict,"openai","different on official"));
                WriteHistory(HistoryPath(relay,conflict),Example(conflict,Provider.Id,"different on relay"));
                WriteHistory(HistoryPath(relay,tomb),Example(tomb,Provider.Id));
                WriteHistory(HistoryPath(relay,onlyIndex),Example(onlyIndex,Provider.Id));
                File.WriteAllText(Path.Combine(FolderIn(home,"tmp"),"provider-sync-tombstones.json"),IO.Serialize(new[]{tomb}),IO.Utf8);
                File.WriteAllText(Path.Combine(home,"session_index.jsonl"),IO.Serialize(new {id=onlyIndex,thread_name="reserved"})+"\n",IO.Utf8);
                File.WriteAllText(Path.Combine(relay,"config.toml"),"invalid legacy data\n",IO.Utf8);
                File.WriteAllText(Path.Combine(profile,"auth.json"),"test-only",IO.Utf8);
                string sidebar=Path.Combine(home,".codex-global-state.json");
                File.WriteAllText(sidebar,"{\"project-order\":[\"unchanged\"]}",IO.Utf8);
                var stop=CancellationToken.None;
                using(var native=new CodexAppServer(desktop.CLI,home,stop,true)){
                    native.IndexHistory(SampleId,nativeFile,"openai");
                }
                string untouched=IO.HashFile(nativeFile),settings=IO.HashFile(cfg),projects=IO.HashFile(sidebar);
                string sources=Fingerprint(official)+Fingerprint(relay)+Fingerprint(profile);
                int guarded=0;
                Func<HistoryResult> import=()=>HistorySync.ImportLegacy(prefs,desktop.CLI,Console.WriteLine,stop,()=>guarded++);
                bool cancelled=false;
                try{HistorySync.ImportLegacy(prefs,desktop.CLI,Console.WriteLine,new CancellationToken(true),()=>guarded++);}
                catch(OperationCanceledException){cancelled=true;}
                Test(cancelled && guarded==0 && !File.Exists(HistoryPath(home,OtherId)),"cancelled migration has no writes");
                int checks=0;
                Test(Denied(()=>HistorySync.ImportLegacy(prefs,desktop.CLI,Console.WriteLine,stop,()=>{
                    if(++checks==2)throw new Notice("simulated returning desktop");
                })) && checks==2 && !File.Exists(HistoryPath(home,OtherId)) &&
                    !File.Exists(HistoryPath(home,onlyProfile)) && IO.HashFile(nativeFile)==untouched,
                    "legacy import propagates a rejected write guard instead of skipping to the next record");
                var report=import();
                Console.WriteLine(IO.Serialize(report));
                Test(guarded>1 && report.legacyImport && report.added==2 && report.updated==0 &&
                     report.preserved==3 && report.conflicts==1 && report.summary.Contains("不覆盖"),"migration is explicit, additive and reports conflicts");
                Test(!File.Exists(HistoryPath(home,onlyIgnored)) && !File.Exists(HistoryPath(home,otherProfile)) &&
                     !File.Exists(HistoryPath(home,tomb)) && !File.Exists(HistoryPath(home,onlyIndex)) &&
                     !File.Exists(HistoryPath(home,conflict)),"ignore arbitrary roots, unregistered profiles, deletions and collisions");
                Test(untouched==IO.HashFile(nativeFile) && projects==IO.HashFile(sidebar) && settings==IO.HashFile(cfg) &&
                     !File.Exists(auth) && sources==Fingerprint(official)+Fingerprint(relay)+Fingerprint(profile),
                     "native continuation, project state, config and all source data unchanged");
                using(var native=new CodexAppServer(desktop.CLI,home,stop,true)){
                    Test(native.DisplayedTurns(onlyProfile).SequenceEqual(Enumerable.Range(10,3).Select(PairAt)),
                        "all three turns and assistant replies imported before resume");
                }
                var recent=HistorySync.Recent(home,false,desktop.CLI,stop);
                var selected=recent.Single(t=>t.id==onlyProfile);
                HistorySync.VerifySelection(selected,home,false,desktop.CLI);
                Test(recent.Any(t=>t.id==SampleId),"native home listings and safe selection");
                string imported=IO.HashFile(HistoryPath(home,onlyProfile));
                var repeat=import();
                Test(repeat.added==0 && repeat.updated==0 && repeat.preserved==5 &&
                     IO.HashFile(HistoryPath(home,onlyProfile))==imported,"repeat migration never overwrites existing conversation");
                string whale=Guid.NewGuid().ToString();
                File.WriteAllText(cfg,Provider.EnableShared("# native test\n"),IO.Utf8);
                prefs.mode="relay";
                WriteHistory(HistoryPath(relay,whale),IO.Utf8.GetBytes(Segment(whale,Provider.Id,scratch,15,4)));
                var third=import();
                Test(third.added==1 && third.updated==0 && untouched==IO.HashFile(nativeFile),"new relay route imports only old relay additions");
                var choice=HistorySync.Recent(home,true,desktop.CLI,stop).Single(t=>t.id==whale);
                HistorySync.VerifySelection(choice,home,true,desktop.CLI);
                using(var native=new CodexAppServer(desktop.CLI,home,stop,true))
                    Test(native.DisplayedTurns(whale).SequenceEqual(Enumerable.Range(15,4).Select(PairAt)),
                        "shared relay route preserves multi-turn answers");
            }finally{
                HistorySources.DefaultRoots=roots;
                Environment.SetEnvironmentVariable("CODEX_HOME",previous);
            }
        }
    }
}
