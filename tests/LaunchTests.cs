// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace AIWhale {
    // Test-only host setup. The production receiver and WebView must keep
    // the confirmed login intact while updating a pending selection.
    internal sealed partial class MainForm {
        internal void DisplayTestLogins(SharedAuth.Snapshot snapshot,string home){
            ResetOfficial();
            signedHome=home;
            identities=snapshot;
            Render();
        }
    }
    internal static partial class Suite {
        static async System.Threading.Tasks.Task AccountPreview(MainForm form,
            Microsoft.Web.WebView2.Core.CoreWebView2 web,string home){
            var scratch=FolderIn(SourceFolder(),"account-preview");
            File.WriteAllText(Path.Combine(scratch,"shared-auth.case"),"list");
            var snapshot=SharedAuth.List(System.Windows.Forms.Application.ExecutablePath,scratch,
                System.Threading.CancellationToken.None);
            var cfg=Path.Combine(home,"config.toml");
            File.WriteAllText(cfg,"# keep this configuration\n",IO.Utf8);
            string before=IO.HashFile(cfg);
            var active=snapshot.activeId;
            int closeRequests=0;
            form.RestartProbe=()=>token=>closeRequests++;
            form.DisplayTestLogins(snapshot,home);
            await WaitForControl(web,"document.querySelectorAll('#wl-list .wl-profile:enabled').length===3");
            await web.ExecuteScriptAsync("document.querySelectorAll('#wl-list .wl-profile')[2].click()");
            await WaitForControl(web,"document.querySelector('#wl-dialog[open][data-restart]') && document.querySelector('#wl-detail').textContent.includes('官方账号')");
            Test(await web.ExecuteScriptAsync("document.querySelector('#wl-stay').textContent==='稍后手动重启' && document.querySelector('#wl-accept').textContent==='立即重启'")=="true",
                "switching the selected official login offers both restart choices");
            await web.ExecuteScriptAsync("window.chrome.webview.postMessage({action:'restart-now',value:'stale'}); document.querySelector('#wl-stay').click()");
            await WaitForControl(web,"!document.querySelector('#wl-dialog').open && document.querySelector('#wl-list .wl-profile:enabled')");
            await WaitForControl(web,"document.querySelector('#wl-target').textContent.includes('Team two')");
            Test(Preferences.Load().nativeSelection==snapshot.profiles[1].id && snapshot.activeId==active &&
                await web.ExecuteScriptAsync("document.querySelector('#wl-official-help').textContent.includes('Team one') && document.querySelector('#wl-list').textContent.includes('待应用')")=="true",
                "real WebView click changes pending choice without claiming an account switch");
            Test(closeRequests==0 && IO.HashFile(cfg)==before && !File.Exists(Path.Combine(home,"auth.json")) && !SharedConfig.Pending(home),
                "selecting the second account through the native receiver leaves Codex settings untouched");
            await web.ExecuteScriptAsync("document.querySelector('#wl-list .wl-profile').click()");
            await WaitForControl(web,"document.querySelector('#wl-target').textContent.includes('本机 Codex')");
            Test(await web.ExecuteScriptAsync("!document.querySelector('#wl-dialog').open")=="true" && closeRequests==0,
                "returning to the actual login does not request another restart");
            form.RestartProbe=null;
        }
        static void LaunchTests(){
            string prior=IO.Root,oldHome=Environment.GetEnvironmentVariable("CODEX_HOME");
            var root=SourceFolder();
            try{
                IO.Root=FolderIn(root,"test-launcher");
                var home=FolderIn(root,"用户 数据");
                Environment.SetEnvironmentVariable("CODEX_HOME",home);
                var cfg=Path.Combine(home,"config.toml");
                File.WriteAllText(cfg,"# unchanged\n",IO.Utf8);
                var hash=IO.HashFile(cfg);
                var first=FixtureInstallation(root,"程序 甲","26.12.1");
                var other=FixtureInstallation(root,"程序 乙","26.12.1");
                var lost=Path.Combine(root,"以前的位置","ChatGPT.exe");
                var prefs=new Preferences{desktopPath=lost,channel="local"};
                Func<ProgramChoices> scan=()=>{
                    var found=Installations.Evaluate(new[]{FixtureCandidate(first),FixtureCandidate(other)},
                        prefs.channel,prefs.PreferredProgram,Packages.ValidateLayout);
                    return new ProgramChoices(found.Items,found.Active,prefs.channel,prefs.PreferredProgram);
                };
                var list=scan();
                var json=IO.Serialize(list.View());
                var view=JArray.Parse(json);
                Test(list.Required && list.Active==null && list.AnyValid && view.Count==3 &&
                    !json.Contains("程序 甲") && !json.Contains("以前的位置") && !json.Contains("用户 数据"),
                    "an unavailable favorite needs a deliberate replacement without exposing paths");
                string key=view[1].Value<string>("key");
                Test(Denied(()=>list.Find(first.PathName)) && Denied(()=>scan().Find(key)),
                    "only the current scan's opaque keys may select a program");
                list.Choose(list.Find(key),prefs);
                var saved=Preferences.Load();
                Test(!list.Required && list.Active.App==other && saved.PreferredProgram==other.PathName &&
                    saved.channel=="local" && scan().Active.App==other && IO.HashFile(cfg)==hash,
                    "same-version exact path survives rescan and selecting does not rewrite Codex");
                File.AppendAllText(first.PathName,"changed",IO.Utf8);
                Test(Denied(()=>list.Choose(list.Find(view[0].Value<string>("key")),prefs)) &&
                    prefs.PreferredProgram==other.PathName,"binary changed after inspection cannot replace the saved choice");
                var current=new SharedAuth.Expected("active","fixture-user","sample@example.org","team-a","Team");
                var requested=new SharedAuth.Expected("pending","fixture-user","sample@example.org","team-b","Team");
                var active=new SharedAuth.Snapshot{activeId="active",active=current,supportsSwitching=true,
                    current=OfficialSummary.From("sample@example.org","team","Team")};
                active.candidates.Add("pending",requested);
                LaunchIdentity.RequireSelection(active,"pending",requested,true);
                var identity=IO.Serialize(LaunchIdentity.View(active,true,"pending",""));
                Test(JObject.Parse(identity).Value<string>("activeId")=="active" &&
                    !identity.Contains("fixture-user") && !identity.Contains("sample@example") &&
                    Denied(()=>LaunchIdentity.RequireActive(active,requested,true)),
                    "a pending account and same-name workspace cannot stand in for the verified current login");
                var legacy=new SharedAuth.Expected("","old-user","sample@example.org",null,null);
                var single=new SharedAuth.Snapshot{singleAccount=true,current=active.current,active=legacy};
                LaunchIdentity.RequireActive(single,legacy,false);
                Test(Denied(()=>LaunchIdentity.RequireActive(single,legacy,true)) &&
                    Denied(()=>LaunchIdentity.RequireSelection(new SharedAuth.Snapshot(),"pending",requested,false)),
                    "allow normal single-account launch but deny unverified continuation or a disappeared session");
                var device=new Account{device_id=21,enabled=true,group_id=6,balance=10,groups=new[]{new Group{id=6,subscription=false}}};
                device.email=device.name="fixture.account@example.org";
                var relayView=IO.Serialize(RelaySelection.View(device));
                Test(!relayView.Contains("device_id") && !relayView.Contains(device.email) && relayView.Contains("@example.org"),
                    "the device marker and raw login address stay outside the bridge");
                var binding=new RelaySelection(device,"fixture-session");
                binding.Check(device,"fixture-session");
                device.device_id=22;
                Test(Denied(()=>binding.Check(device,"fixture-session")),"a different device in the same group must be confirmed again");
                device.device_id=21;device.group_id=3;
                Test(Denied(()=>binding.Check(device,"fixture-session")) && Denied(()=>binding.CheckSession("another")),
                    "changed group or session file prevents launching on stale relay credentials");
                Test(IO.HashFile(cfg)==hash && Directory.GetFiles(home).Length==1,
                    "previewing program and account choices leaves configuration and login files intact");
            }finally{
                IO.Root=prior;Environment.SetEnvironmentVariable("CODEX_HOME",oldHome);
            }
        }
    }
}
