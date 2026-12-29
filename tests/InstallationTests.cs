// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace AIWhale {
    internal static partial class Suite {
        // Inert synthetic layouts. No test helper executes them, registers a
        // package or reads the operator's actual installation preferences.
        static void FixtureArchive(string file,string name,string version){
            var json=IO.Utf8.GetBytes(IO.Serialize(new {name,version,main="main.js"}));
            var files=new Dictionary<string,object>{
                {"package.json",new{size=json.Length,offset="0"}},
                {"main.js",new{size=1,offset=json.Length.ToString()}}
            };
            var index=IO.Utf8.GetBytes(IO.Serialize(new {files}));
            using(var writer=new BinaryWriter(File.Create(file))){
                writer.Write(4);writer.Write(index.Length+8);writer.Write(index.Length+4);
                writer.Write(index.Length);writer.Write(index);writer.Write(json);writer.Write((byte)0);
            }
        }
        static void FixtureFlatArchive(string file,string name,string version){
            var json=IO.Utf8.GetBytes(IO.Serialize(new {name,version,main=".vite/build/main.js"}));
            var files=new Dictionary<string,object>{
                {"package.json",new{size=json.Length,offset="0"}},
                {".vite/build/main.js",new{size=1,offset=json.Length.ToString()}}
            };
            var index=IO.Utf8.GetBytes(IO.Serialize(new {files}));
            using(var writer=new BinaryWriter(File.Create(file))){
                writer.Write(4);writer.Write(index.Length+8);writer.Write(index.Length+4);
                writer.Write(index.Length);writer.Write(index);writer.Write(json);writer.Write((byte)0);
            }
        }
        static StoreApp FixtureInstallation(string root,string name,string version){
            var dir=FolderIn(root,name);
            var bin=FolderIn(dir,"app");
            var resources=FolderIn(bin,"resources");
            File.WriteAllText(Path.Combine(bin,"ChatGPT.exe"),"fixture");
            File.WriteAllText(Path.Combine(resources,"codex.exe"),"fixture");
            FixtureArchive(Path.Combine(resources,"app.asar"),"openai-codex-electron",version);
            return Packages.InstalledAt(dir);
        }
        static Installation FixtureCandidate(StoreApp app){
            return new Installation{App=app,Channel=app.Channel,PathName=app.PathName,Version=app.Version};
        }
        static void ConfirmedPackageTests(){
            const string current="26.12.9.0",target="26.12.10.0";
            Packages.RequireUpdateTarget(current,null,target);
            Packages.RequirePackageVersion(target,target);
            Test(Denied(()=>Packages.RequireUpdateTarget(current,"local.msix",target)) &&
                Denied(()=>Packages.RequireUpdateTarget(null,null,target)) &&
                Denied(()=>Packages.RequireUpdateTarget("invalid",null,target)),
                "confirmed update requires an existing version and the official online source");
            foreach(var invalid in new[]{"",current,"26.12.8.0","26.12.10","26.12.65536.0","26.12.010.0"})
                Test(Denied(()=>Packages.RequireUpdateTarget(current,null,invalid)),
                    "confirmed update rejects malformed, unchanged or older targets");
            foreach(var changed in new[]{null,current,"26.12.10.1","26.12.010.0"})
                Test(Denied(()=>Packages.RequirePackageVersion(target,changed)),
                    "confirmed version cannot drift or fall back to a full download without metadata");
            Packages.RequireUpdateTarget(null,null,null);
            Packages.RequireUpdateTarget(null,"local.msix",null);
            Packages.RequirePackageVersion(null,null);
            Test(Denied(()=>Packages.RequirePackageVersion(current,target)),
                "first install accepts absent metadata but still rejects a changed package when available");
        }
        static void InstallationTests(){
            ConfirmedPackageTests();
            var root=FolderIn(SourceFolder(),"程序 安装 🐳");
            var broken=FixtureInstallation(root,"26.12.03","26.12.3");
            var first=FixtureInstallation(root,"26.12.02","26.12.71434");
            var second=FixtureInstallation(root,"26.12.01","26.12.1");
            var flatRoot=FolderIn(root,"flat-asar");
            var flatBin=FolderIn(flatRoot,"app");
            var flatResources=FolderIn(flatBin,"resources");
            File.WriteAllText(Path.Combine(flatBin,"ChatGPT.exe"),"fixture");
            File.WriteAllText(Path.Combine(flatResources,"codex.exe"),"fixture");
            FixtureFlatArchive(Path.Combine(flatResources,"app.asar"),"openai-codex-electron","26.1218.102019");
            var flat=Packages.InstalledAt(flatRoot);
            Test(flat!=null && flat.Version=="26.1218.102019.0",
                "new flat ASAR index and six-digit build resolve the Codex version");
            var webview=Path.Combine(Path.GetDirectoryName(first.CLI),"webview.asar");
            Test(first.Portable && !OfflineChinese.Supported(first),"legacy portable layout defaults to ordinary launch");
            FixtureArchive(webview,"webview","26.12.71434");
            Test(OfflineChinese.Supported(first) && !OfflineChinese.Supported(second),
                "offline language capability is checked for each installation separately");
            File.WriteAllBytes(webview,new byte[0]);
            Test(!OfflineChinese.Supported(first),"missing resources after upgrade cannot reuse a past capability check");
            Test(first.Version=="26.12.71434.0" && first.PathName.Contains("程序 安装") &&
                Packages.SameDesktop(first,Packages.ResolveSelected(first.CLI)),
                "loose desktop uses embedded version even above MSIX range in Unicode paths");
            var sibling=Path.Combine(Path.GetDirectoryName(first.PathName),"Codex.exe");
            File.WriteAllText(sibling,"second fixture");
            Test(Packages.InstalledAt(sibling,exactFile:true).PathName==sibling &&
                Packages.InstalledAt(first.PathName,exactFile:true).PathName==first.PathName,
                "selecting an executable cannot silently switch to its sibling");
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(broken.CLI),"app.asar"),"broken");
            var results=Installations.Evaluate(new[]{FixtureCandidate(broken),FixtureCandidate(first),
                FixtureCandidate(second),FixtureCandidate(first)},"local",second.PathName,Packages.ValidateLayout);
            Test(results.Items.Count==3 && !results.Items[0].Valid && !results.Items[0].Issue.Contains(root) &&
                results.Active.App==second && results.Active.Preferred && results.Active.ValidatedStamp==second.Stamp(),
                "bad releases cannot hide another version or replace an explicit local selection");
            var stale=new Installation{Channel="local",PathName=first.PathName,Issue="失效"};
            results=Installations.Evaluate(new[]{stale,FixtureCandidate(first)},null,null,Packages.ValidateLayout);
            Test(results.Items.Count==1 && results.Active.App==first,
                "a stale duplicate does not hide a working candidate from the same source");
            var failedPackage=new Installation{Channel="msix",PathName=first.PathName,Issue="包身份失效"};
            bool probedLocal=false;
            results=Installations.Evaluate(new[]{FixtureCandidate(first),failedPackage},null,null,app=>probedLocal=true);
            Test(results.Items.Single()==failedPackage && results.Active==null && !probedLocal,
                "a failed registered package is never probed again as a local binary");
            var missing=Path.Combine(root,"missing","ChatGPT.exe");
            results=Installations.Evaluate(new[]{FixtureCandidate(first),FixtureCandidate(second)},"local",missing,Packages.ValidateLayout);
            Test(results.Active.App==first && !results.Active.Preferred && results.Items.Count(x=>x.Preferred && !x.Valid)==1,
                "an unavailable exact selection remains visible beside the available fallback");
            results=Installations.Evaluate(new[]{FixtureCandidate(broken),FixtureCandidate(first)},"local",broken.PathName,Packages.ValidateLayout);
            Test(results.Active.App==first && results.Items.First().Preferred && !results.Items.First().Valid,
                "an invalid preferred entry is distinguished from an available alternative");
            var unknown=Installations.Selected(broken.PathName);
            Test(!unknown.Valid && unknown.Issue.Contains("资源") &&
                !Installations.Selected(@"\\server\share\Codex.exe").Valid &&
                !Installations.Selected(@"..\Codex.exe").Valid,"malformed resources and nonlocal selection rejected before execution");
            var isolated=Installations.Scan(()=>{throw new IOException(root);},()=>broken,false,null,null,null);
            Test(isolated.Active==null && isolated.Items.Count==2 && isolated.Items.All(x=>!x.Issue.Contains(root)),
                "discovery isolates failures and redacts raw filesystem errors");
            FixtureArchive(Path.Combine(Path.GetDirectoryName(broken.CLI),"app.asar"),"unrelated-app","26.12.3");
            Test(Denied(()=>Packages.ValidateLayout(broken)),"same filename with unrelated Electron product rejected");
            var before=first.Stamp();
            var swapped=Installations.Evaluate(new[]{FixtureCandidate(first)},null,null,app=>File.AppendAllText(app.CLI,"edit"));
            Test(swapped.Active==null && swapped.Items.Single().Issue.Contains("变化") && before!=first.Stamp(),
                "file replacement during candidate validation invalidates the observed stamp");
            var registeredRoot=Path.GetDirectoryName(Path.GetDirectoryName(second.PathName));
            var manifest=Path.Combine(registeredRoot,"AppxManifest.xml");
            var xml="<Package xmlns='http://schemas.microsoft.com/appx/manifest/foundation/windows10'>"+
                "<Identity Name='OpenAI.Codex' Publisher='"+Packages.Publisher+"' ProcessorArchitecture='x64' Version='26.12.1.0'/>"+
                "<Applications><Application Executable='app/ChatGPT.exe'/></Applications></Package>";
            File.WriteAllText(manifest,xml);
            var msix=Packages.InstalledAt(registeredRoot,"26.12.1.0","OpenAI.Codex");
            Packages.ValidateLayout(msix);
            foreach(var invalid in new[]{xml.Replace(Packages.Publisher,"other"),xml.Replace("x64","arm64"),
                xml.Replace("26.12.1.0","26.12.9.0"),xml.Replace("OpenAI.Codex","Other"),xml.Replace("app/ChatGPT.exe","other.exe")}){
                File.WriteAllText(manifest,invalid);
                Test(Denied(()=>Packages.ValidateLayout(msix)),"mismatched manifest identity, version or entry refused");
            }
            var now=DateTime.UtcNow;
            Test(StoreApp.MatchesLaunch(first.PathName,first.PathName.ToUpperInvariant(),now,now.AddSeconds(1)) &&
                !StoreApp.MatchesLaunch(first.PathName,second.PathName,now,now.AddSeconds(1)) &&
                !StoreApp.MatchesLaunch(first.PathName,first.PathName,now,now.AddSeconds(-1)),
                "launch confirmation checks full executable path and creation time");
        }
    }
}
