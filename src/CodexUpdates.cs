// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AIWhale {
    // A remote version is only a hint. Bind each action to a verified local
    // installation. The WebView receives neither a path nor a download URL.
    internal sealed class CodexOffer {
        internal readonly string Id=Guid.NewGuid().ToString("N");
        internal readonly StoreApp App;
        internal readonly string Current,Latest,Stamp;
        internal CodexOffer(StoreApp app,string latest,string stamp){
            App=app;Current=app.Version;Latest=latest;Stamp=stamp;
        }
        internal void Verify(StoreApp target){
            if(target!=App || target.Version!=Current || Stamp=="" || target.Stamp()!=Stamp)
                throw new Notice("Codex 程序已变化，请重新检测后再检查更新。");
        }
    }

    internal sealed class CodexUpdates {
        CancellationTokenSource pending;
        internal string Latest {get;private set;}
        internal bool Failed {get;private set;}
        internal bool Checking {get{return pending!=null;}}
        internal CodexOffer Msix {get;private set;}
        internal CodexOffer Portable {get;private set;}
        internal static bool Managed(StoreApp app){
            return app!=null && !app.External && app.Version!=null &&
                (app.Portable || app.PackageName=="OpenAI.Codex");
        }
        internal static Installation FindUpdated(ProgramChoices choices,string channel,string expected){
            return choices.Verified.FirstOrDefault(i=>i.Channel==channel && Managed(i.App) &&
                (expected==null || i.App.Version==expected));
        }
        internal static bool Deferred(Preferences prefs,string version,DateTimeOffset now){
            return !String.IsNullOrEmpty(version) && prefs.deferredCodexVersion==version &&
                prefs.deferredCodexUntil>now.ToUnixTimeSeconds();
        }
        internal static void Defer(Preferences prefs,string version,DateTimeOffset now){
            var prior=prefs.deferredCodexVersion;
            long until=prefs.deferredCodexUntil;
            prefs.deferredCodexVersion=version;
            prefs.deferredCodexUntil=now.AddDays(1).ToUnixTimeSeconds();
            try{prefs.Save();}
            catch{prefs.deferredCodexVersion=prior;prefs.deferredCodexUntil=until;throw;}
        }
        internal void Reset(){
            var prior=pending;
            pending=null;Msix=null;Portable=null;Latest=null;Failed=false;
            if(prior!=null)prior.Cancel();
        }
        CodexOffer Offer(StoreApp app,ProgramChoices programs){
            if(!Managed(app) || Latest==null || Packages.Numeric(Latest)<=Packages.Numeric(app.Version))return null;
            var item=programs.Verified.FirstOrDefault(i=>i.App==app);
            return item==null?null:new CodexOffer(app,Latest,item.ValidatedStamp);
        }
        // Invalidate old buttons and discard any outstanding response when
        // a scan replaced the installation objects, even at the same version.
        internal void Bind(ProgramChoices programs,StoreApp msix,StoreApp portable){
            if(Checking)Reset();
            Msix=Offer(msix,programs);
            Portable=Offer(portable,programs);
        }
        internal CodexOffer Resolve(string id){
            if(!Checking && !String.IsNullOrEmpty(id)){
                if(Msix!=null && Msix.Id==id)return Msix;
                if(Portable!=null && Portable.Id==id)return Portable;
            }
            throw new Notice("版本信息已变化，请重新检查 Codex 更新。");
        }
        internal async Task<bool> Refresh(Func<CancellationToken,string> query){
            if(Checking)return false;
            using(var stop=new CancellationTokenSource(TimeSpan.FromSeconds(25))){
                pending=stop;
                var token=stop.Token;
                string version=null;
                try{
                    var value=await Task.Run(()=>query(token),token);
                    version=Packages.Numeric(value).ToString();
                }catch(Exception){/* Keep network errors out of the UI. */}
                if(stop!=pending)return false;
                pending=null;
                Latest=token.IsCancellationRequested?null:version;
                Failed=Latest==null;
                Msix=null;Portable=null;
                return true;
            }
        }
        internal object View(Preferences prefs){
            return new {enabled=!prefs.manualCodexUpdates,checking=Checking,latest=Latest,failed=Failed,
                deferred=Deferred(prefs,Latest,DateTimeOffset.UtcNow),
                msix=Msix==null?null:Msix.Id,portable=Portable==null?null:Portable.Id};
        }
    }

    internal sealed partial class MainForm {
        readonly CodexUpdates codexUpdates=new CodexUpdates();
        Func<CancellationToken,Packages.Remote> queryCodexPackage=Packages.Latest;
        string codexTarget;

        async Task CheckCodex(bool manual){
            if(!initialized || IsDisposed || Disposing || diagnosticOnly || diagnosticOpen || previewOnly || previewOpen ||
               packageTask!=null || updateTask!=null || codexTarget!=null || codexUpdates.Checking || restartQuestion!=null)return;
            if(!manual && (!autoDiscovery || prefs.manualCodexUpdates || !Ready || !CodexUpdates.Managed(desktop)))return;
            if(!CodexUpdates.Managed(installed) && !CodexUpdates.Managed(unpacked))return;
            var inventory=programs;
            var task=codexUpdates.Refresh(Packages.Check);
            Render();
            if(!await task || IsDisposed || Disposing || inventory!=programs)return;
            codexUpdates.Bind(programs,installed,unpacked);
            Render();
            if(manual && codexUpdates.Failed)Tip("未能查到 Codex 官方版本。请检查网络后重试。");
        }
        async Task SetCodexAuto(string value){
            if(value!="on" && value!="off")return;
            bool old=prefs.manualCodexUpdates;
            prefs.manualCodexUpdates=value=="off";
            try{prefs.Save();}
            catch{prefs.manualCodexUpdates=old;throw;}
            codexUpdates.Reset();Render();
            if(!prefs.manualCodexUpdates)await CheckCodex(false);
        }
        void DeferCodex(string id){
            var offer=codexUpdates.Resolve(id);
            if(offer.App!=desktop)return;
            CodexUpdates.Defer(prefs,offer.Latest,DateTimeOffset.UtcNow);
            Tip("24 小时后再提醒此版本。仍可在「本机工具」中手动更新。");
        }
        // Do not ask a running editor to exit for a stale or unreachable
        // release. Reuse the same ETag for the subsequent ranged download.
        async Task<Packages.Remote> BeforeCodexExit(string expected){
            using(var stop=new CancellationTokenSource())
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop.Token)){
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                packageTask=stop;
                packageProgress=new PackageStep("prepare","正在核对官方版本，核对成功后才会请求 Codex 退出");
                Render();
                try{
                    Packages.Remote remote=null;
                    try{remote=await Task.Run(()=>queryCodexPackage(timeout.Token),timeout.Token);}
                    catch(Exception){/* No server details in user-facing messages. */}
                    if(stop.IsCancellationRequested)throw new Notice("已取消更新，未请求 Codex 退出。");
                    if(remote==null || timeout.IsCancellationRequested){
                        codexUpdates.Reset();
                        throw new Notice("未能核对官方版本，未请求 Codex 退出。请检查网络后重试。");
                    }
                    if(remote.Version!=expected){
                        codexUpdates.Reset();
                        throw new Notice("官方版本已变化，未请求 Codex 退出。请重新检查更新。");
                    }
                    return remote;
                }finally{packageTask=null;packageProgress=null;}
            }
        }
        async Task UpdateCodex(string id){
            var offer=codexUpdates.Resolve(id);
            string channel=offer.App.Channel;
            var target=channel=="msix"?installed:unpacked;
            offer.Verify(target);
            var close=await Task.Run(()=>RunningDesktop());
            if(IsDisposed || Disposing)return;
            if(close==null)StoreApp.RequireClosed();
            if(!await AskRestart(null,null,offer,close!=null,desktop!=target) || IsDisposed || Disposing)return;
            if(codexUpdates.Resolve(id)!=offer)return;
            offer.Verify(target);
            codexTarget=offer.Latest;
            try{
                var existing=CodexUpdates.FindUpdated(programs,channel,offer.Latest);
                Packages.Remote confirmed=null;
                if(existing!=null){
                    ProgramChoices.Verify(existing);
                    await Task.Run(()=>Packages.RequireTrusted(existing.App));
                }else if(close!=null)confirmed=await BeforeCodexExit(offer.Latest);
                if(IsDisposed || Disposing)return;
                offer.Verify(target);
                if(close!=null){
                    packageProgress=new PackageStep("close","正在等待 Codex 正常退出，请处理未保存的工作",false);
                    Render();
                    await Task.Run(()=>close(CancellationToken.None));
                }
                if(IsDisposed || Disposing)return;
                StoreApp.RequireClosed();
                offer.Verify(target);
                if(existing!=null){
                    // Another retained portable installation may already be current.
                    ProgramChoices.Verify(existing);
                    await Task.Run(()=>Packages.RequireTrusted(existing.App));
                    programs.Choose(existing,prefs);
                    ApplyPrograms(programs);
                    lastScan="";
                    Send("installed",desktop.Channel);
                    await ResumeAccount();
                    Send("codex-updated",desktop.Version);
                }else await InstallDesktop(channel,offer.Latest,confirmed);
            }finally{
                codexTarget=null;
                packageProgress=null;
            }
        }
    }
}
