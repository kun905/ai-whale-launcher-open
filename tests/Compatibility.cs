// SPDX-License-Identifier: AGPL-3.0-only
// Test homes and packages are disposable. Never change an existing desktop.
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace AIWhale {
    internal static partial class Suite {
        static void Recognition(StoreApp desktop,string path){
            var pkg=StoreApp.FindPackage(true);
            Test(pkg.Version!=null && pkg.PackageName=="OpenAI.Codex","native package discovery");
            var alias=pkg.PackageAlias();
            Test(alias==null || (Path.GetFileName(alias)=="chatgpt-desktop.exe" && Path.GetFileName(Path.GetDirectoryName(alias))==StoreApp.Family),
                "only the declared package-specific desktop alias may be used");
            Console.WriteLine("Package execution alias registered: "+(alias!=null));
            var fallback=Packages.RegisteredFallback(true);
            Test(Packages.SameDesktop(pkg,fallback) && pkg.Version==fallback.Version,"Get-AppxPackage fallback matches registered Windows package");
            if(Packages.DesktopCli()!=null){
                var fromStore=new StoreApp{PackageName=pkg.PackageName,PathName=pkg.PathName,Version=pkg.Version,
                    CLI=IO.Data("simulate-restricted-cli.exe")};
                fromStore.CheckReady();
                Test(fromStore.SeparateCli && fromStore.CLI==Packages.DesktopCli() && fromStore.Stamp()!="",
                    "signed desktop-managed CLI fallback after Store access failure");
            }
            var bin=Path.GetDirectoryName(desktop.PathName);
            var root=Path.GetDirectoryName(bin);
            foreach(var value in new[]{desktop.PathName,bin,root,Path.Combine(bin,"resources"),desktop.CLI,Path.Combine(bin,"Codex.exe")}){
                var app=Packages.ResolveSelected(value);
                Test(Packages.SameDesktop(app,desktop) && app.CLI==desktop.CLI && app.Version==desktop.Version,"file, alias, app folder or resources resolve to the same native desktop");
            }
            var picked=Packages.ResolveSelected(path);
            Test(picked!=null && picked.External && picked.Channel=="local" && picked.Version.StartsWith("26."),
                "real alternate desktop recognized with bundled version instead of Chromium");
            picked.CheckReady();
            var scan=Installations.Scan(StoreApp.FindPackage,Packages.Managed,true,picked.PathName,"local",picked.PathName);
            Test(scan.Items.Any(i=>i.Valid && i.Channel=="msix" && Packages.SameDesktop(i.App,pkg)) &&
                scan.Active!=null && scan.Active.Preferred && Packages.SameDesktop(scan.Active.App,picked),
                "real registered and alternate installations coexist and respect the chosen desktop");
            var choices=new ProgramChoices(scan.Items,scan.Active,"local",picked.PathName);
            Test(choices.Active==scan.Active && !IO.Serialize(choices.View()).Contains(":\\"),
                "real dual desktop choice keeps private directories outside the message bridge");
            Test(Packages.SameDesktop(picked,Packages.FindLocal(picked.PathName,pkg)),"favorite desktop is restored");
            var prefs=new Preferences{channel="local",desktopPath=picked.PathName};prefs.Save();
            Test(Preferences.Load().desktopPath==picked.PathName && Preferences.Load().channel=="local","manual desktop selection persists");
            var sample=IO.Data("synthetic");
            var flat=Path.Combine(sample,"app-1.2.3");
            Directory.CreateDirectory(Path.Combine(flat,"resources"));
            foreach(var name in new[]{"ChatGPT.exe","Codex.exe",@"resources\codex.exe",@"resources\app.asar"})
                File.WriteAllText(Path.Combine(flat,name),"inert test file");
            var candidate=Packages.ResolveSelected(sample);
            Test(candidate!=null && Path.GetFileName(candidate.PathName)=="ChatGPT.exe" && Denied(()=>candidate.CheckReady()),
                "unsigned lookalike found in a versioned flat layout is never run");
            File.WriteAllText(Path.Combine(flat,"AppxManifest.xml"),
                "<Package><Applications><Application Executable='Codex.exe'/></Applications></Package>");
            Test(Path.GetFileName(Packages.ResolveSelected(flat).PathName)=="Codex.exe","manifest entry takes precedence");
            File.WriteAllText(Path.Combine(flat,"AppxManifest.xml"),
                "<Package><Applications><Application Executable='../not-an-entry/Codex.exe'/></Applications></Package>");
            Test(Path.GetFileName(Packages.ResolveSelected(flat).PathName)=="ChatGPT.exe","unsafe manifest path ignored");
            File.Delete(Path.Combine(flat,"resources","app.asar"));
            Test(Packages.ResolveSelected(flat)==null && Packages.ResolveSelected(@"\\server\share\Codex.exe")==null &&
                Packages.ResolveSelected(@"..\relative")==null,"partial desktop, remote or relative path refused");
            Test(Packages.ResolveSelected(Path.Combine(Environment.SystemDirectory,"cmd.exe"))==null,"unrelated executable rejected");
        }
        static void CheckMsix(StoreApp desktop,string msix){
            string hash=IO.HashFile(msix);
            var local=Path.Combine(Packages.Root,"Codex-verified.msix");
            Directory.CreateDirectory(Packages.Root);
            File.Copy(msix,local);
            var version=Packages.PendingVersion();
            Test(Packages.Numeric(desktop.Version)>=Packages.Numeric(version),"verified local MSIX is equal to or older than the registered version");
            var test=Packages.Register(local,version,true);
            Console.WriteLine("Windows WhatIf "+test.success+" "+test.code);
            Test(test.success && test.whatIf,"native Windows Appx command accepts signed MSIX in WhatIf mode");
            Test(Packages.ExplainDeployment("0x80073D06").Contains("更高") && Packages.ExplainDeployment("0x80073D02").Contains("正在使用") &&
                Packages.ExplainDeployment("0x80073CF3").Contains("依赖") && Packages.ExplainDeployment("0x80070005").Contains("权限") &&
                !Packages.ExplainDeployment("untrusted output").Contains("untrusted"),"Windows error code mapping and redaction");
            string result=Packages.Install(false,desktop.Version,msix,CancellationToken.None,new Progress<PackageStep>());
            Test(result.Contains(desktop.Version) && hash==IO.HashFile(msix),"local installer reuses newer registered copy, original package intact");
            Test(Packages.ResolveSelected(msix)==null,"MSIX file is never treated as a runnable executable");
        }
        static void OriginalHistory(StoreApp desktop){
            var prefs=Preferences.Load();
            string scratch=Path.Combine(Path.GetTempPath(),"whale-qa-original-"+Guid.NewGuid().ToString("N"));
            var original=Path.Combine(scratch,".codex");
            var custom=Path.Combine(scratch,"第三方 本机目录");
            var extra=Path.Combine(scratch,"自定义");
            var relay=IO.Data("Relay");
            Provider.PrepareHome(relay,true);prefs.mode="relay";
            var official=IO.Data("Official");Provider.PrepareHome(official,false);
            string third=Guid.NewGuid().ToString("D");
            WriteHistory(HistoryPath(original,SampleId),Example(SampleId,"openai"));
            WriteHistory(HistoryPath(custom,OtherId,true,true),Example(OtherId,"legacy-codex"));
            WriteHistory(HistoryPath(extra,third),IO.Utf8.GetBytes(IO.Utf8.GetString(Example(third,"openai")).Replace("\"model_provider\":\"openai\",","")));
            IO.Write(Path.Combine(original,"session_index.jsonl"),IO.Utf8.GetBytes(IO.Serialize(new {id=SampleId,
                thread_name="旧桌面的对话",updated_at="2026-12-19T01:00:00Z"})+"\n"));
            File.WriteAllText(Path.Combine(original,"config.toml"),"invalid and never used [");
            File.WriteAllText(Path.Combine(original,"auth.json"),"synthetic marker");
            File.WriteAllText(Path.Combine(original,"state_5.sqlite"),"placeholder");
            Func<string> all=()=>String.Join(";",Directory.GetFiles(scratch,"*",SearchOption.AllDirectories)
                .OrderBy(x=>x).Select(x=>x+IO.HashFile(x)+File.GetLastWriteTimeUtc(x).Ticks));
            string before=all();
            HistorySources.DefaultRoots=()=>new[]{original,original+"\\",custom,relay,null,@"\\server\share","relative",IO.Root};
            Test(HistorySources.Roots(prefs).Count==2 && prefs.importOriginals,"deduplicate original home and CODEX_HOME, reject unsafe roots");
            Test(HistorySources.Selected(Path.Combine(extra,"sessions"))==extra &&
                 Denied(()=>HistorySources.Selected(relay)) && Denied(()=>HistorySources.Selected(scratch)),"explicit sessions picker validates history roots");
            var detected=HistorySources.Inspect(prefs,CancellationToken.None);
            Test(detected.roots==2 && detected.found==2 && detected.skipped==0 && before==all(),"read-only discovery counts standard and custom histories");
            prefs.SetHistorySource(false,null);
            Func<HistoryResult> sync=()=>HistorySync.Run(prefs,desktop.CLI,Console.WriteLine,CancellationToken.None);
            Test(!Preferences.Load().importOriginals && sync().originals==0 && !File.Exists(HistoryPath(relay,SampleId)),"opt out before first import");
            prefs.SetHistorySource(true,extra);
            Test(Preferences.Load().historyFolder==extra && HistorySources.Inspect(prefs,CancellationToken.None).found==3,"save explicitly chosen root");
            HistoryResult first;
            using(var auth=new FileStream(Path.Combine(original,"auth.json"),FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            using(var settings=new FileStream(Path.Combine(original,"config.toml"),FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                first=sync();
            Console.WriteLine(IO.Serialize(first));
            Test(first.originals==3 && first.added==3 && first.available==3 && first.warnings==0 && all()==before,
                "old native, custom and legacy provider-less history imported without touching source files");
            Test(!File.Exists(Path.Combine(relay,"auth.json")) && File.Exists(HistoryPath(relay,OtherId,true)) &&
                 File.ReadAllText(HistoryPath(relay,third)).Contains("\"model_provider\":\"ai-whale\""),"no credentials copied, archive and route preserved");
            var list=HistorySync.Recent(relay,true,desktop.CLI,CancellationToken.None);
            Test(list.Count==2 && list.Any(t=>t.id==SampleId && t.title=="旧桌面的对话"),"original desktop conversation visible by title on AI Whale");
            using(var server=new CodexAppServer(desktop.CLI,relay,CancellationToken.None))
                Test(server.TestResume(SampleId,Provider.Id,"first question"),"resume originally native Codex chat on selected route");
            prefs.mode="direct";
            var back=sync();
            Test(back.available==3 && back.added==3 && back.warnings==0 && all()==before,"copy to next official login without writing back to original");
            var again=sync();
            Test(again.added==0 && again.updated==0 && again.available==3 && again.originals==3 && before==all(),"zero changes still reports existing records");
            prefs.SetHistorySource(false,null);
            Test(sync().originals==0 && File.Exists(HistoryPath(official,SampleId)) && before==all(),"turning import off keeps existing history");
        }
        static void Reopen(StoreApp desktop){
            string relay=IO.Data("Relay");
            string baseConfig="model = 'gpt-5.4'\n[features]\n# keep this setting\nshell_tool = true\n"+
                "[projects.'example']\ntrust_level = 'untrusted'\n[model_providers.other]\nname = 'Other'\n";
            var cfg=new Provider(relay);
            IO.Write(cfg.FileName,IO.Utf8.GetBytes(baseConfig));
            Provider.PrepareHome(relay,true);
            using(var server=new CodexAppServer(desktop.CLI,relay,CancellationToken.None))
                server.SetLocale("zh-CN",server.UserVersion());
            var changed=cfg.Read();
            bool moved=cfg.State()!="relay";
            Provider.PrepareHome(relay,true);
            string fixedText=IO.Utf8.GetString(cfg.Read());
            Test(cfg.State()=="relay" && Language.Status(relay).chinese && fixedText.Contains("keep this setting")
                && fixedText.Contains("trust_level = 'untrusted'"),"relaunch preserves real Codex desktop locale and project settings");
            if(moved)Test(IO.Unprotect(IO.Data("relay-before-repair.dpapi")).SequenceEqual(changed),"original config preserved before automatic repair");
            var clean=Provider.Restore(fixedText);
            var cases=new[]{
                fixedText.Replace("\n","\r\n"),
                fixedText.Replace(Provider.End,"[mcp_servers.example]\ncommand = \"example\"\n"+Provider.End),
                fixedText.Replace("https://sub.aigcwhale.top/v1","https://example.invalid/v1").Replace("provider-token","changed"),
                fixedText.Replace(Provider.Start,"").Replace(Provider.End,"").Replace(Provider.SelectStart,"").Replace(Provider.SelectEnd,""),
                fixedText.Replace("model_providers.ai-whale","model_providers.'ai-whale'").Replace("model_provider = \"ai-whale\"","model_provider='openai'"),
                "model_provider='ai-whale'\n"+clean,
                "model_provider='other'\n"+clean,
                "model_provider='ai-whale'\nmodel_providers.ai-whale.name='old'\n"+clean,
                "\uFEFFmodel_provider='ai-whale'\n"+clean+"[model_providers.'ai-whale']\nname='Test'\n"
            };
            foreach(var input in cases){
                var before=IO.Utf8.GetBytes(input);
                IO.Write(cfg.FileName,before);
                Provider.PrepareHome(relay,true);
                var newBytes=cfg.Read();
                var first=IO.Utf8.GetString(newBytes);
                var parsed=Provider.Parse(first);
                Test(cfg.State()=="relay" && first.Contains(Provider.Block()) && first.Contains("keep this setting") &&
                     Language.Status(relay).chinese && (input.Contains("mcp_servers")==parsed.ContainsKey("mcp_servers")) &&
                     first.Contains("[model_providers.other]") && first.Contains("trust_level = 'untrusted'") &&
                     IO.Unprotect(IO.Data("relay-before-repair.dpapi")).SequenceEqual(before),"repair managed route only, keep unrelated tables and backup");
                Provider.PrepareHome(relay,true);
                Test(cfg.Read().SequenceEqual(newBytes),"repeated launch does not rewrite repaired file");
            }
            var invalid=IO.Utf8.GetBytes("broken = [");
            IO.Write(cfg.FileName,invalid);
            Test(Denied(()=>Provider.PrepareHome(relay,true)) && invalid.SequenceEqual(cfg.Read()),"invalid TOML is preserved");
            Test(Denied(()=>cfg.Rebuild("stale")) && invalid.SequenceEqual(cfg.Read()),"outdated rebuild prompt cannot overwrite new settings");
            cfg.Rebuild(IO.Hash(invalid));
            var rebuilt=cfg.Read();
            Test(Provider.CanUndo && cfg.State()=="relay","confirmed rebuild restores AI Whale route");
            File.AppendAllText(cfg.FileName,"\n# edited after rebuild");
            Test(Denied(()=>cfg.UndoRebuild()) && Provider.CanUndo,"undo cannot overwrite later edits");
            IO.Write(cfg.FileName,rebuilt);
            cfg.UndoRebuild();
            Test(cfg.Read().SequenceEqual(invalid) && !Provider.CanUndo,"encrypted snapshot undo restores the exact previous bytes");
            var legacy=new Provider(IO.Data("original"));
            IO.Write(legacy.FileName,changed);
            if(moved)Test(Denied(()=>legacy.Set(true)) && legacy.Read().SequenceEqual(changed),"never auto-repair an external Codex directory");
        }
    }
}
