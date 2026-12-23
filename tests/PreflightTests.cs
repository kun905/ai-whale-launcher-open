// SPDX-License-Identifier: AGPL-3.0-only
// Disposable fixtures only. No calls to a user's desktop, auth or SQLite.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace AIWhale {
    internal static partial class Suite {
        [DllImport("kernel32.dll",EntryPoint="CreateHardLinkW",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        static extern bool PreflightHardLink(string name,string existing,IntPtr security);

        static void PreflightTests(){
            string priorRoot=IO.Root,priorHome=Environment.GetEnvironmentVariable("CODEX_HOME");
            string scratch=SourceFolder();
            try{
                IO.Root=FolderIn(scratch,"launcher");
                string home=FolderIn(scratch,"共用 Codex 🐳");
                Environment.SetEnvironmentVariable("CODEX_HOME",home);
                var stop=CancellationToken.None;
                const long MB=1024*1024;
                string route=Provider.SharedId;
                string config=Path.Combine(home,"config.toml"),db=Path.Combine(home,"state_5.sqlite");
                string live=HistoryPath(home,SampleId),archive=HistoryPath(home,OtherId,true);
                File.WriteAllText(config,"model_provider='third-party'\n",IO.Utf8);
                File.WriteAllBytes(db,new byte[4096]);
                WriteHistory(live,Example(SampleId,"openai"));
                WriteHistory(archive,Example(OtherId,"openai"));
                var before=Fingerprint(scratch);
                Func<SwitchPreflight> inspect=()=>SwitchPreflight.Inspect(home,route,false,stop);
                var plan=inspect();
                plan.Recheck(home,route,stop);
                Test(plan.Description.Contains("MB") && !plan.Description.Contains(home) &&
                    before==Fingerprint(scratch),"preflight accepts external routes without changing any file");
                File.WriteAllText(IO.Data("config-before-"+new string('a',100)+".dpapi"),"temporary fixture");
                File.WriteAllText(IO.Data("WhaleAuth.exe"),"fixture");
                File.WriteAllText(IO.Data("WhaleHistory.exe"),"fixture");
                plan.Recheck(home,route,stop);
                before=Fingerprint(scratch);
                Test(Denied(()=>plan.Recheck(home,"openai",stop)) &&
                    Denied(()=>plan.Recheck(IO.Root,route,stop)) &&
                    Denied(()=>SwitchPreflight.Inspect(home,"unsupported",false,stop)),
                    "preflight binds a single supported target and home");
                bool cancelled=false;
                try{plan.Recheck(home,route,new CancellationToken(true));}
                catch(OperationCanceledException){cancelled=true;}
                Test(cancelled && before==Fingerprint(scratch),"preflight cancellation leaves no artifacts");

                int calls=0;
                SwitchPreflight.CheckSpace("same","SAME",8*MB,3*MB,v=>{calls++;return 11*MB;});
                Test(calls==1 && Denied(()=>SwitchPreflight.CheckSpace("same","same",8*MB,3*MB,v=>10*MB)),
                    "single-volume budget combines launcher and Codex peaks exactly once");
                string shortage="";
                try{SwitchPreflight.CheckSpace("local","app",8*MB,5*MB,v=>v=="app"?2*MB:100*MB);}
                catch(Notice e){shortage=e.Message;}
                Test(shortage.Contains("3 MB") && shortage.Contains("启动器") &&
                    Denied(()=>SwitchPreflight.Inspect(home,route,false,stop,null,v=>-1)),
                    "separate-volume shortage identifies the deficit and unknown free space blocks writes");
                long free=256*MB;
                var changing=SwitchPreflight.Inspect(home,route,false,stop,null,v=>free);
                free=0;
                Test(Denied(()=>changing.Recheck(home,route,stop)) && before==Fingerprint(scratch),
                    "free space rechecked immediately before committing");
                foreach(string path in new[]{config,db,live,archive}){
                    using(var hold=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None)){
                        Test(Denied(()=>inspect()) && Denied(()=>plan.Recheck(home,route,stop)),
                            "locked input blocks inspection and commit");
                    }
                }
                File.SetAttributes(config,FileAttributes.ReadOnly);
                try{Test(Denied(()=>inspect()),"read-only settings block replacement during preflight");}
                finally{File.SetAttributes(config,FileAttributes.Normal);}
                plan=inspect();
                var originalStamp=File.GetLastWriteTimeUtc(config);
                var replacement=Path.Combine(home,"candidate.toml");
                File.WriteAllText(replacement,"model_provider='other-party'\n",IO.Utf8);
                File.Replace(replacement,config,null);
                File.SetLastWriteTimeUtc(config,originalStamp);
                Test(Denied(()=>plan.Recheck(home,route,stop)),
                    "file replacement detected despite equal length and restored modification time");
                plan=inspect();
                File.WriteAllBytes(db+"-wal",new byte[128]);
                Test(Denied(()=>plan.Recheck(home,route,stop)),"new SQLite sidecar invalidates the inspected snapshot");
                plan=inspect();
                File.AppendAllText(archive,"{}\n",IO.Utf8);
                Test(Denied(()=>plan.Recheck(home,route,stop)),"appending to an archive requires a fresh inspection");

                var prior=IO.Data("Relay");
                string old=HistoryPath(prior,Guid.NewGuid().ToString("D"),false,true);
                WriteHistory(old,new byte[2*MB]);
                var import=SwitchPreflight.Inspect(home,route,true,stop);
                import.Recheck(home,route,stop);
                Test(Denied(()=>SwitchPreflight.Inspect(home,route,true,stop,null,v=>24*MB)),
                    "compressed legacy import budgets expanded records and staging space");
                File.AppendAllText(config,"# switched\n",IO.Utf8);
                import.RecheckImportSources(stop);
                WriteHistory(HistoryPath(prior,SampleId),Example(SampleId,"openai"));
                Test(Denied(()=>import.RecheckImportSources(stop)),
                    "source-only check permits current route changes and rejects newly added legacy records");

                string link=Path.Combine(home,".codex-global-state.json");
                if(PreflightHardLink(link,live,IntPtr.Zero))
                    Test(Denied(()=>inspect()),"hard-linked files rejected without following aliases");
                else Console.WriteLine("SKIP preflight hard links unavailable on fixture volume");
            }finally{
                IO.Root=priorRoot;
                Environment.SetEnvironmentVariable("CODEX_HOME",priorHome);
            }
        }
    }
}
