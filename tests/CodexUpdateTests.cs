// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace AIWhale {
    internal sealed partial class MainForm {
        // Test assembly only. Exercise the real WebView and confirmation
        // receiver, but never close the user's desktop or request a package.
        internal async Task SeedCodexOffer(string version="99.1231.9999.0"){
            if(!Ready || !CodexUpdates.Managed(desktop) || autoDiscovery)throw new InvalidOperationException();
            queryCodexPackage=t=>{
                if(version==null)throw new IOException("mock offline");
                return new Packages.Remote{Version=version};
            };
            await codexUpdates.Refresh(t=>"99.1231.9999.0");
            codexUpdates.Bind(programs,installed,unpacked);
            Render();
        }
    }
    internal static partial class Suite {
        static async Task CodexWindowChecks(MainForm form,Microsoft.Web.WebView2.Core.CoreWebView2 web){
            int attempts=0;
            form.RestartProbe=()=>token=>{
                Interlocked.Increment(ref attempts);
                throw new Notice("模拟退出未完成");
            };
            await form.SeedCodexOffer();
            const string available="document.querySelector('#wl-codex-notice:not([hidden]) #wl-codex-apply:enabled')";
            const string ask="document.querySelector('#wl-dialog[open][data-codex]') && document.querySelector('#wl-detail').textContent.includes('99.1231.9999.0')";
            await WaitForControl(web,available);
            await web.ExecuteScriptAsync("document.querySelector('#wl-codex-apply').click()");
            await WaitForControl(web,ask);
            await web.ExecuteScriptAsync("window.chrome.webview.postMessage({action:'restart-now',value:'stale'});document.querySelector('#wl-stay').click()");
            await WaitForControl(web,available);
            Test(attempts==0,"stale reply and cancellation do not close Codex or install");
            foreach(string version in new string[]{null,"99.1231.9999.1"}){
                await form.SeedCodexOffer(version);
                await WaitForControl(web,available);
                await web.ExecuteScriptAsync("document.querySelector('#wl-codex-apply').click()");
                await WaitForControl(web,ask);
                await web.ExecuteScriptAsync("document.querySelector('#wl-accept').click()");
                var expected=version==null?"未能核对官方版本":"官方版本已变化";
                await WaitForControl(web,"document.querySelector('#wl-codex-notice').hidden && document.querySelector('#wl-toast').textContent.includes('"+expected+"')");
                Test(attempts==0 && !Directory.Exists(IO.Data("Codex")),
                    version==null?"offline check keeps the editor open":"a new release invalidates consent before exit");
            }
            await form.SeedCodexOffer();
            await WaitForControl(web,available);
            await web.ExecuteScriptAsync("document.querySelector('#wl-codex-apply').click()");
            await WaitForControl(web,ask);
            await web.ExecuteScriptAsync("document.querySelector('#wl-accept').click()");
            await WaitForControl(web,available+" && document.querySelector('#wl-toast').textContent.includes('模拟退出未完成')");
            Test(attempts==1 && !Directory.Exists(IO.Data("Codex")),"failed graceful close stops before creating an installation stage");
            await web.ExecuteScriptAsync("document.querySelector('#wl-codex-later').click()");
            await WaitForControl(web,"document.querySelector('#wl-codex-notice').hidden");
            Test(Preferences.Load().deferredCodexVersion=="99.1231.9999.0","WebView snooze saved for this release only");
            form.RestartProbe=null;
        }
        static void CodexUpdateChecks(){
            var prior=IO.Root;
            try{
                IO.Root=FolderIn(prior,"codex-update-tests");
                Task.Run((Func<Task>)CheckCodexCatalog).GetAwaiter().GetResult();
            }finally{IO.Root=prior;}
        }
        static async Task CheckCodexCatalog(){
            const string old="26.12.9.0",next="26.12.10.0";
            var now=new DateTimeOffset(2026,12,28,8,0,0,TimeSpan.Zero);
            var prefs=Preferences.Load();
            Test(!prefs.manualCodexUpdates,"Codex checks default on");
            prefs.manualCodexUpdates=true;
            prefs.Save();
            CodexUpdates.Defer(prefs,next,now);
            var saved=Preferences.Load();
            Test(!saved.manualUpdates && saved.manualCodexUpdates && CodexUpdates.Deferred(saved,next,now.AddHours(23))
                && !CodexUpdates.Deferred(saved,next,now.AddHours(24))
                && !CodexUpdates.Deferred(saved,"26.12.11.0",now),"independent switch, reminder expiry and newer-version bypass");
            var msix=FixtureInstallation(IO.Root,"store",old);
            Test(!CodexUpdates.Managed(msix),"local programs never become managed update targets");
            msix.External=false;msix.Portable=false;
            foreach(string name in new[]{"OpenAI.ChatGPT-Desktop","OpenAI.CodexBeta",null}){
                msix.PackageName=name;
                Test(!CodexUpdates.Managed(msix),"exclude other MSIX identities");
            }
            msix.PackageName="OpenAI.Codex";
            var portable=FixtureInstallation(IO.Root,"portable",old);
            portable.External=false;portable.Portable=true;
            var first=FixtureCandidate(msix);
            first.ValidatedStamp=msix.Stamp();
            var second=FixtureCandidate(portable);
            second.ValidatedStamp=portable.Stamp();
            var choices=new ProgramChoices(new[]{first,second},first,null,null);
            var catalog=new CodexUpdates();
            Test(await catalog.Refresh(t=>next),"Codex version lookup");
            catalog.Bind(choices,msix,portable);
            var id=catalog.Msix.Id;
            var offer=catalog.Resolve(id);
            offer.Verify(msix);
            Test(catalog.Portable.Id!=id && Denied(()=>catalog.Resolve("msix")) && Denied(()=>offer.Verify(portable)),
                "opaque update actions cannot switch channels or supply a target");
            Test(CodexUpdates.FindUpdated(choices,"portable",next)==null &&
                CodexUpdates.FindUpdated(choices,"portable",old)==second,"do not claim an older retained copy as the new installation");
            catalog.Bind(choices,msix,portable);
            Test(Denied(()=>catalog.Resolve(id)),"rescan expires previous update actions");
            File.AppendAllText(msix.PathName,"modified");
            Test(Denied(()=>offer.Verify(msix)),"changed desktop after confirmation is refused");
            foreach(string ver in new[]{old,"26.12.8.0"}){
                await catalog.Refresh(t=>ver);
                catalog.Bind(choices,msix,portable);
                Test(catalog.Msix==null && catalog.Portable==null,"no update action for equal or older versions");
            }
            using(var gate=new ManualResetEventSlim(false)){
                var slow=catalog.Refresh(t=>{gate.Wait(3000);return next;});
                Test(catalog.Checking && !await catalog.Refresh(t=>old),"background and manual checks coalesce");
                catalog.Reset();
                await catalog.Refresh(t=>old);
                gate.Set();
                Test(!await slow && catalog.Latest==old && !catalog.Checking,"late cancelled result cannot replace a new check");
            }
            await catalog.Refresh(t=>{throw new IOException("private");});
            Test(catalog.Failed && catalog.Latest==null && catalog.Msix==null && catalog.Portable==null,
                "unreachable server never impersonates a current or installable version");
            await catalog.Refresh(t=>"malformed");
            Test(catalog.Failed && catalog.Latest==null,"invalid catalog inputs fail closed");
        }
    }
}
