// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace AIWhale {
    internal static partial class Suite {
        static void UpdateTests(){
            var data=Enumerable.Repeat((byte)23,211234).ToArray();
            var steps=new List<Updates.ProgressInfo>();
            Func<int,int,byte[]> read=(total,limit)=>Updates.ReadBody(new MemoryStream(data),total,limit,
                CancellationToken.None,steps.Add);
            Test(read(data.Length,Updates.Limit).SequenceEqual(data) && steps.Count>=2 &&
                steps.All(x=>x.phase=="download" && x.total==data.Length && x.cancellable) &&
                steps.First().received==0 && steps.Last().received==data.Length &&
                steps.Select(s=>s.received).SequenceEqual(steps.Select(s=>s.received).OrderBy(n=>n)),
                "measured update progress starts at zero and finishes at the exact verified size");
            steps.Clear();
            Test(read(-1,Updates.Limit).SequenceEqual(data) && steps.All(x=>x.total==0) &&
                steps.Last().received==data.Length,"unknown-length progress reports bytes without a fake percentage");
            Test(Denied(()=>read(data.Length+1,Updates.Limit)) && Denied(()=>read(data.Length-1,Updates.Limit)) &&
                Denied(()=>read(-1,data.Length-1)) && Denied(()=>read(0,Updates.Limit)) &&
                Denied(()=>read(Updates.Limit+1,Updates.Limit)),"short, empty, overlong and oversized responses rejected");
            bool cancelled=false;
            using(var stop=new CancellationTokenSource())
            using(var stream=new MemoryStream(data)){
                try{Updates.ReadBody(stream,data.Length,Updates.Limit,stop.Token,step=>stop.Cancel());}
                catch(OperationCanceledException){cancelled=stream.Position==0;}
            }
            Test(cancelled && new Updates.ProgressInfo("prepare").cancellable &&
                new Updates.ProgressInfo("verify").cancellable && !new Updates.ProgressInfo("install").cancellable &&
                !new Updates.ProgressInfo("restart").cancellable,
                "cancel stops stream consumption and cannot interrupt replacement");
            Test(Updates.Allowed(new Uri(Updates.Base)) &&
                new[]{"http://github.com/a","https://github.com:8080/a","https://github.com.example.invalid",
                    "https://name@github.com/","file:///a"}.All(x=>!Updates.Allowed(new Uri(x))),
                "redirect hosts and transport restricted to release origins");
            const string tag="v42.2.1";
            var m=new Updates.Manifest{tag=tag,portable=IO.Hash(data),setup=new string('a',64)};
            Test(Denied(()=>Updates.SaveVerified(tag,false,data,m)) && Denied(()=>Updates.SaveVerified("v42.2.2",true,data,m)) &&
                Denied(()=>Updates.SaveVerified(tag,true,new byte[]{42},m)) &&
                Denied(()=>Updates.Download("v55.2.1-beta.3",true,CancellationToken.None,steps.Add)),
                "wrong channel, tag, hash or prerelease cannot start an update");
            string dir=Updates.SaveVerified(tag,true,data,m);
            Test(File.ReadAllBytes(Path.Combine(dir,Updates.FileName(tag,true))).SequenceEqual(data) &&
                UpdateTarget.Folder(Path.GetFileName(dir))==dir,"validated file lives only in its own update directory");
            Test(Denied(()=>UpdateTarget.Folder("../other")) &&
                new[]{@"\\host\share",@"\\?\C:\path","C:relative",dir+@"\..",dir+":data",dir+@"\NUL.txt"}
                .All(p=>Denied(()=>UpdateTarget.DirectoryPath(p))),"invalid handoff and unsafe destination paths rejected");
            var cancelDir=Updates.SaveVerified(tag,true,data,m);
            File.WriteAllText(Path.Combine(cancelDir,"manifest.json"),"test");
            File.WriteAllText(Path.Combine(cancelDir,"manifest.sig"),"test");
            Updates.DiscardDownload(cancelDir,tag,true);
            Test(!Directory.Exists(cancelDir)&&Directory.Exists(dir),"cancelled verification discards only its own cache");
            var preserved=Path.Combine(dir,"preserved.txt");
            File.WriteAllText(preserved,"my file");
            Updates.DiscardDownload(dir,tag,true);
            Test(File.ReadAllText(preserved)=="my file","cancellation cleanup leaves unrelated files intact");
            var helper=Embedded.Read("updater");
            Test(helper.Length>1024 && helper[0]=='M' && helper[1]=='Z',"update worker embedded in launcher");
            var bad=IO.Data("fake-update-host");
            Directory.CreateDirectory(bad);
            string exe=Path.Combine(bad,UpdateTarget.Launcher);
            File.Copy(typeof(Suite).Assembly.Location,exe);
            File.WriteAllText(Path.Combine(bad,"portable.txt"),"AI Whale Launcher "+Build.Version+" - Windows x64",IO.Utf8);
            Test(UpdateTarget.Destination(exe,true)==bad && Denied(()=>UpdateTarget.Destination(exe,false)),
                "portable identity explicitly tied to current executable and marker");
            File.WriteAllText(Path.Combine(bad,"portable.txt"),"wrong");
            Test(Denied(()=>UpdateTarget.Destination(exe,true)) &&
                Denied(()=>UpdateHandoff.Start(bad,tag,true,bad,CancellationToken.None)),
                "stale marker and foreign update folder cannot trigger the helper");
        }
    }
}
