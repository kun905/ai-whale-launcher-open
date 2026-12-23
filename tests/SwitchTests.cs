// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace AIWhale {
    internal static partial class Suite {
        sealed class Steps:IProgress<SwitchStep> {
            internal readonly List<SwitchStep> events=new List<SwitchStep>();
            internal Action<SwitchStep> hook;
            public void Report(SwitchStep step){
                events.Add(step);
                if(hook!=null)hook(step);
            }
        }
        static void SwitchTests(){
            string previous=Environment.GetEnvironmentVariable("CODEX_HOME"),root=IO.Root;
            string scratch=SourceFolder();
            var home=FolderIn(scratch,"test-home");
            try{
                IO.Root=FolderIn(scratch,"launcher");
                Environment.SetEnvironmentVariable("CODEX_HOME",home);
                var stop=CancellationToken.None;
                using(var current=Process.GetCurrentProcess()){
                    var path=current.MainModule.FileName;
                    var start=current.StartTime.ToUniversalTime().Ticks;
                    SwitchProcesses.Track(current,path);
                    SwitchProcesses.Check(current.Id,start,path);
                    Test(Denied(()=>SwitchProcesses.Check(current.Id,start+1,path)) &&
                         Denied(()=>SwitchProcesses.Check(current.Id,start,path+".old")) &&
                         Denied(()=>SwitchProcesses.Check(current.Id,0,null)),
                         "only an owned process with matching birth and executable can pass");
                    SwitchProcesses.Forget(current);
                    Test(Denied(()=>SwitchProcesses.Check(current.Id,start,path)) && !current.HasExited,
                        "unknown and reappearing processes refused without terminating them");
                }
                const string original="model_provider='another'\n[features]\n";
                var config=Path.Combine(home,"config.toml");
                File.WriteAllText(config,original,IO.Utf8);
                var live=HistoryPath(home,SampleId);
                var archive=HistoryPath(home,OtherId,true);
                var tool=TestLine("response_item",new {type="function_call",name="sample",call_id="fixture",arguments="{}"},7);
                WriteHistory(live,IO.Utf8.GetBytes(IO.Utf8.GetString(Example(SampleId,"openai"))+tool));
                WriteHistory(archive,Example(OtherId,"openai","fixture archived"));
                var hashes=new[]{IO.HashFile(live),IO.HashFile(archive)};
                string owner=Path.Combine(FolderIn(home,@"tmp\provider-sync.lock"),"owner.json");
                using(var current=Process.GetCurrentProcess())
                    File.WriteAllText(owner,IO.Serialize(new{pid=current.Id,startedAt=DateTimeOffset.UtcNow.ToUnixTimeSeconds()}),IO.Utf8);
                Test(Denied(()=>SharedConfig.Apply(true,false,()=>{},null,stop,true)) &&
                    File.ReadAllText(config)==original && !SharedConfig.Pending(home) && File.Exists(owner),
                    "a live manager lock blocks launch before config changes");
                File.WriteAllText(owner,IO.Serialize(new{pid=0,startedAt=0}),IO.Utf8);
                var steps=new Steps();
                var op=new SwitchOperation(steps);
                steps.hook=e=>{if(e.phase=="backup" && e.canCancel)op.RequestStop();};
                bool cancelled=false;
                try{SharedConfig.Apply(true,false,()=>{},op,stop,true);}
                catch(OperationCanceledException){cancelled=true;}
                Test(cancelled && !SharedConfig.Pending(home) && File.ReadAllText(config)==original &&
                    IO.HashFile(live)==hashes[0],"cancel before commit leaves channel and history unchanged");
                steps=new Steps();op=new SwitchOperation(steps);
                bool latched=false;
                steps.hook=e=>{if(!e.canCancel)latched=!op.RequestStop();};
                var report=SharedConfig.Apply(true,false,()=>{},op,stop,true);
                Test(op.Applied && latched && op.CanCancel && report.changed==2 &&
                    steps.events.Any(e=>e.phase=="sync" && e.total==2 && e.done==2) &&
                    new[]{"preflight","backup","sync","index","verify"}.All(p=>steps.events.Any(e=>e.phase==p)),
                    "embedded worker reports real phases and counts, commit declines cancellation until verified");
                Test(!IO.Serialize(SharedConfig.View(report)).Contains("test-home") &&
                    steps.events.All(e=>!IO.Serialize(e).Contains("test-home") && !IO.Serialize(e).Contains("fixture")),
                    "progress contains no paths or source text");
                Test(SharedConfig.Apply(false,false,()=>{},null,stop,true).ok &&
                    IO.HashFile(live)==hashes[0] && IO.HashFile(archive)==hashes[1],
                    "round trip preserves tool events and archived replies byte for byte");
                bool blocked=false;
                Action guard=()=>{
                    if(blocked || File.ReadAllText(live).Contains("\"model_provider\":\"whale1\"")){
                        blocked=true;
                        throw new Notice("simulated process reappeared");
                    }
                };
                Test(Denied(()=>SharedConfig.Apply(true,false,guard,null,stop,true)) && blocked &&
                    SharedConfig.CheckRecovery() && Denied(()=>SharedConfig.Apply(true,false,()=>{},null,stop,true)),
                    "new writer interrupts native commit and restart blocks another switch");
                var marker=Directory.GetFiles(IO.Root,"channel-*.dpapi").Single();
                File.Move(marker,Path.Combine(scratch,"saved-marker.dpapi"));
                Test(SharedConfig.CheckRecovery() && SharedConfig.Pending(home) &&
                    Denied(()=>SharedConfig.Apply(false,false,()=>{},null,stop,true)),
                    "startup locates an orphan worker journal and denies new writes");
                var freshId=Guid.NewGuid().ToString("D");
                var fresh=HistoryPath(home,freshId);
                WriteHistory(fresh,Example(freshId,"openai","new recovery fixture"));
                string added=IO.HashFile(fresh);
                steps=new Steps();op=new SwitchOperation(steps);
                bool denyRecovery=false;
                steps.hook=e=>{if(e.phase=="recover")denyRecovery=true;};
                Test(Denied(()=>SharedConfig.Apply(false,true,()=>{if(denyRecovery)throw new Notice("recovery refused");},op,stop)) &&
                    SharedConfig.Pending(home) && IO.HashFile(fresh)==added,"failed recovery retains the journal and new records");
                Test(SharedConfig.Apply(false,true,()=>{},null,stop).ok && !SharedConfig.CheckRecovery() &&
                    !SharedConfig.Pending(home) && IO.HashFile(fresh)==added && IO.HashFile(live)==hashes[0] &&
                    IO.HashFile(archive)==hashes[1],"retry verifies recovery and retains conversations added after interruption");
            }finally{
                IO.Root=root;
                Environment.SetEnvironmentVariable("CODEX_HOME",previous);
            }
        }
    }
}
