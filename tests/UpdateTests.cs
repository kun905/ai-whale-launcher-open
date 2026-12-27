// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace AIWhale {
    internal static partial class Suite {
        // Run before the main suite sets up its profile. Never stage or execute a download.
        static void MirrorLive(string expected){
            Dictionary<string,string> index=null;
            Updates.Fetch direct=(url,limit,timeout,token,progress)=>{
                if(!Updates.AllowedMirror(new Uri(url)))throw new InvalidOperationException("Non-mirror request blocked.");
                var bytes=Updates.Get(url,limit,timeout,token,progress);
                if(url==Updates.Releases+"latest.json")index=IO.Parse<Dictionary<string,string>>(IO.Utf8.GetString(bytes));
                return bytes;
            };
            var release=Updates.Latest(direct);
            Test(index!=null && release.tag_name==expected,"mirror advertises signed stable "+expected);
            foreach(bool portable in new[]{false,true}){
                var pkg=Updates.FetchPackage(expected,portable,CancellationToken.None,null,direct);
                Test(Convert.ToBase64String(pkg.raw)==index["manifest"] && Convert.ToBase64String(pkg.sig)==index["signature"] &&
                    pkg.manifest.tag==expected && IO.Hash(pkg.data)==(portable?pkg.manifest.portable:pkg.manifest.setup),
                    "mirror matches signed index: "+Updates.FileName(expected,portable)+" ("+pkg.data.Length+" bytes)");
            }
        }

        static void UpdateMirrorTests(){
            const string tag="v0.4.5",site="https://sub.aigcwhale.top/launcher-updates/";
            const string index=site+"latest.json",primary=site+tag+"/",backup=Updates.Base+tag+"/";
            const string latest=Updates.GitHubLatest+"/download/";
            string setup=Updates.FileName(tag,false),zip=Updates.FileName(tag,true);
            Test(Updates.Releases==site && new[]{index,primary+"manifest.json",primary+"manifest.sig",primary+setup,primary+zip}
                .All(s=>Updates.AllowedMirror(new Uri(s)) && !Updates.Allowed(new Uri(s))),
                "only the mirror serves direct stable metadata and versioned packages");
            Test(new[]{index.Replace("https:","http:"),index.Replace("sub.","user@sub."),index.Replace(".top/",".top:8443/"),
                index.Replace(".top/",".top.invalid/"),index+"?q=1",index+"#hash",site+"../latest.json",site+"v0.4.5-beta.1/manifest.json",
                site+"v0.4.6/"+setup,site+"v00.4.5/"+zip,primary+"other.exe",primary+"sub/manifest.sig",primary+"manifest.json?x",
                "https://sub.aigcwhale.top/api/latest.json",backup+zip}.All(s=>!Updates.AllowedMirror(new Uri(s))),
                "mirror cannot direct updates to another route, host, transport, version or filename");

            var calls=new List<string>();
            var replies=new Dictionary<string,byte[]>();
            var steps=new List<Updates.ProgressInfo>();
            Updates.Fetch fake=(url,limit,timeout,token,progress)=>{
                calls.Add(url);
                byte[] bytes;
                if(!replies.TryGetValue(url,out bytes))throw new Updates.Unavailable();
                if(bytes.Length>limit)throw new Notice("fixture too large");
                return bytes;
            };
            foreach(string broken in new[]{"{","{}","{\"manifest\":\"!\",\"signature\":\"!\"}"}){
                calls.Clear();
                replies[index]=IO.Utf8.GetBytes(broken);
                Test(Denied(()=>Updates.Latest(fake)) && calls.SequenceEqual(new[]{index}),
                    "invalid mirror index stops discovery without fallback");
            }
            calls.Clear();
            Test(Denied(()=>Updates.FetchPackage(tag+"-beta.1",false,CancellationToken.None,steps.Add,fake)) && calls.Count==0,
                "prerelease rejected before transport");
            using(var stop=new CancellationTokenSource()){
                bool cancelled=false;
                try{
                    Updates.Fetch interrupted=(url,limit,timeout,token,progress)=>{
                        calls.Add(url);stop.Cancel();throw new Updates.Unavailable();
                    };
                    Updates.FetchPackage(tag,false,stop.Token,steps.Add,interrupted);
                }catch(OperationCanceledException){cancelled=true;}
                Test(cancelled && calls.SequenceEqual(new[]{primary+"manifest.json"}) && steps.Count==0,
                    "cancel during mirror outage prevents fallback");
            }

            // Only public metadata from v0.4.5. No release binaries or signing key in the fixture.
            if(IO.Hash(Embedded.Read("publicKey"))!="50cb0332746ee99d57de2123ff1f33e1c1abbc63e283673350927882b1f97f3a"){
                Console.WriteLine("SKIP v0.4.5 mirror signature fixture: different public key");
                return;
            }
            var raw=IO.Utf8.GetBytes("{\"tag\":\"v0.4.5\",\"setup\":\"696387b006b0da95a83aa28a74f8c0af36e2a7b321cef86fb59c4e685f45538a\","+
                "\"portable\":\"046c062359f282fdceecc193dd9654ee559d80907d6c83bf121e7dcfaf51fb5b\"}");
            var sig=Convert.FromBase64String(
                "JLp5TXhGcwzyuZ/vRPNvWNaLjpMhn9pIxk8/IbBicFR8b4XjYhNEIOxr7oUmRRr7IoYMEw0IExW5paIguAhInpxI"+
                "F/NTlPpBYknz7DCVUqXEzEDvJZ4znfN7+2tPLF1ZVqhFRVua09HY9mUrgJFOlg0nQ/yp7ZdG9EEa7fc8tNUsdzzA"+
                "oIn6snd3X80gVKD3MMz9iPytVoIStFBfm4v/qFBr37DIeDMkODfqiC/+O45EK1NmOCvKxVAjGqVuvnnUym2Fj+3U"+
                "CxR16xpUfk520GipzEycUocgQrSm5XI9tCGn3KAg22nFD/8odG5FTHTkzXg0F1uX+MbDZZ/tA4hYY0W8AZn//x9y"+
                "pAC/e/Ar0QRIeYUgp1mpVY81dln0jrLizXtKglAtXnOGQZoD4RLjANcMKSIAe0Uu3vsi5gT3hJLt18gjGASm9dPM"+
                "hEVIYbuWePGS5/9RL//6Na/QqrT1I0pIlcR3ghcrDzTPCNxoB0ZSEMoHDKDRIcKBz45vXkp7");
            var bad=(byte[])sig.Clone();bad[0]^=1;
            Func<byte[],byte[]> wrap=s=>IO.Utf8.GetBytes(IO.Serialize(new{manifest=Convert.ToBase64String(raw),signature=Convert.ToBase64String(s)}));
            calls.Clear();
            replies[index]=wrap(sig);
            Test(Updates.Latest(fake).tag_name==tag && calls.SequenceEqual(new[]{index}),"signed mirror discovery needs one request and no GitHub");
            calls.Clear();
            replies[index]=wrap(bad);
            Test(Denied(()=>Updates.Latest(fake)) && calls.SequenceEqual(new[]{index}),"bad index signature stops discovery");
            calls.Clear();
            replies.Remove(index);
            replies[latest+"manifest.json"]=raw;
            replies[latest+"manifest.sig"]=sig;
            Test(Updates.Latest(fake).tag_name==tag && calls.SequenceEqual(new[]{index,latest+"manifest.json",latest+"manifest.sig"}),
                "mirror outage falls back to the signed GitHub release");
            calls.Clear();
            replies[latest+"manifest.sig"]=bad;
            Test(Denied(()=>Updates.Latest(fake)) && calls.Count==3,"GitHub discovery also requires a valid signature");

            calls.Clear();
            replies[primary+"manifest.json"]=raw;
            replies[primary+"manifest.sig"]=bad;
            Test(Denied(()=>Updates.FetchPackage(tag,false,CancellationToken.None,steps.Add,fake)) &&
                calls.SequenceEqual(new[]{primary+"manifest.json",primary+"manifest.sig"}),"tampered versioned manifest stops before package or fallback");
            calls.Clear();
            replies[primary+"manifest.sig"]=sig;
            replies[primary+setup]=new byte[]{42};
            Test(Denied(()=>Updates.FetchPackage(tag,false,CancellationToken.None,steps.Add,fake)) &&
                calls.SequenceEqual(new[]{primary+"manifest.json",primary+"manifest.sig",primary+setup}),
                "bad setup digest never triggers fallback");
            calls.Clear();steps.Clear();
            replies[backup+"manifest.json"]=raw;
            replies[backup+"manifest.sig"]=sig;
            replies[backup+zip]=new byte[]{42};
            Test(Denied(()=>Updates.FetchPackage(tag,true,CancellationToken.None,steps.Add,fake)) &&
                calls.SequenceEqual(new[]{primary+"manifest.json",primary+"manifest.sig",primary+zip,
                    backup+"manifest.json",backup+"manifest.sig",backup+zip}) &&
                steps.Count(x=>x.phase=="fallback" && x.cancellable)==1 && steps.Last().phase=="verify",
                "missing zip restarts the same version on GitHub and rejects a bad fallback digest");
        }

        static void UpdateTests(){
            UpdateMirrorTests();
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
            bool interrupted=false;
            try{read(data.Length+1,Updates.Limit);}catch(Updates.Unavailable){interrupted=true;}
            Test(interrupted,"a truncated response is a transport failure");
            Test(Denied(()=>read(data.Length-1,Updates.Limit)) &&
                Denied(()=>read(-1,data.Length-1)) && Denied(()=>read(0,Updates.Limit)) &&
                Denied(()=>read(Updates.Limit+1,Updates.Limit)),"empty, overlong and oversized responses rejected");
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
