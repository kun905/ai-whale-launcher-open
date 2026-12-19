using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace AIWhale {
    internal sealed partial class MainForm {
        // AGPL-3.0-only · BigPizzaV3/CodexPlusPlus 52538d9
        // NativeAuthControls.tsx + GatewayProviders.tsx, ported 2026-12-19.
        // Cancellation or changing the selection invalidates older results.
        int officialAttempt;
        async Task CheckOfficial(){
            var request=++officialAttempt;
            signedHome=null;
            if(prefs.mode!="direct" || desktop.Version==null)return;
            string home=prefs.SelectedHome();
            if(!Directory.Exists(home))return;
            var target=desktop;
            try {
                var cancel=System.Threading.CancellationToken.None;
                var signed=await Task.Run(()=>{Packages.RequireTrusted(target);return Official.Status(target.CLI,home,cancel);});
                if(IsDisposed || request!=officialAttempt || officialLogin!=null || prefs.SelectedHome()!=home || prefs.mode!="direct")return;
                if(signed)signedHome=home;
                var summary=signed?await Task.Run(()=>Official.Describe(target.CLI,home,cancel)):null;
                if(!IsDisposed && request==officialAttempt && prefs.SelectedHome()==home && prefs.mode=="direct")
                    prefs.Remember(summary);
            }catch(Exception){}
            Render();
        }
        async Task AuthorizeOfficial(Profile pending){
            if(!Ready)throw new Notice("请先安装 Codex 桌面端。");
            var request=++officialAttempt;
            var source=prefs.selected;
            var current=prefs.profiles.FirstOrDefault(x=>x.id==prefs.selected);
            var home=pending!=null?Preferences.ProfileHome(pending.id):prefs.SelectedHome();
            using(var cancel=new System.Threading.CancellationTokenSource()){
                officialLogin=cancel;
                authTitle=pending!=null?pending.title:current==null?"默认账号":current.title;
                Render();
                try{
                    await Task.Run(()=>{Packages.RequireTrusted(desktop);Official.Login(desktop.CLI,home,cancel.Token);});
                    cancel.Token.ThrowIfCancellationRequested();
                    var summary=await Task.Run(()=>Official.Describe(desktop.CLI,home,cancel.Token));
                    cancel.Token.ThrowIfCancellationRequested();
                    if(IsDisposed || request!=officialAttempt || prefs.selected!=source || prefs.mode!="direct")throw new OperationCanceledException();
                    if(pending!=null){pending.summary=summary;prefs.Add(pending);}
                    else prefs.Remember(summary);
                    signedHome=home;
                    Tip("已记住「"+authTitle+"」。下次可直接选择这个账号。");
                } finally {
                    authTitle="";officialLogin=null;Render();
                }
            }
        }
        async Task Start(){
            if(!Ready)throw new Notice("请先安装 Codex 桌面端。");
            bool relay=prefs.mode=="relay";
            await Task.Run(()=>Packages.RequireTrusted(desktop));
            string home=prefs.ActiveHome();
            if(relay){
                var selected=account==null?0:account.group_id;
                if(!Group.IsTier(selected)) throw new Notice("请先为这台电脑选择 GPT 分组。");
                await Fetch();
                if(account.group_id!=selected)throw new Notice("本机分组已变化，请核对新分组后再次启动。");
                if(!account.enabled)throw new Notice("本机授权或分组不可用，请检查限额和有效期。");
                Group g=(account.groups??new Group[0]).FirstOrDefault(x=>x.id==account.group_id);
                if(g==null || (!g.subscription && account.balance<=0))throw new Notice("该分组或余额不可用，请检查账号。");
                await Task.Run(()=>{Net.Credential();});
            } else {
                signedHome=null;
                if(!await Task.Run(()=>Official.Status(desktop.CLI,home,System.Threading.CancellationToken.None)))
                    await AuthorizeOfficial(null);
                signedHome=home;
            }
            StoreApp.RequireClosed();
            Provider.PrepareHome(home,relay);
            await Task.Run(()=>desktop.Start(home));
            Tip(relay?"已启动 Codex，当前使用 AI Whale 独立目录。":"已启动 Codex，请核对官方账号和工作区。");
        }
        async void Receive(object sender,CoreWebView2WebMessageReceivedEventArgs args){
            if(args.Source!="about:blank")return;
            Request r;
            try {
                if(args.WebMessageAsJson.Length>2048)return;
                r=IO.Parse<Request>(args.WebMessageAsJson);
                if(r==null)return;
            }catch{return;}
            bool owns=false;
            try{
                switch(r.action){
                    case "ready":
                        if(initialized)return;
                        initialized=true;busy=true;owns=true;Render();periodic.Start();refresh.Start();
                        var startupCheck=Check(false);
                        await Probe(true,null);
                        await ResumeAccount();
                        busy=false;owns=false;Render();
                        await startupCheck;
                        return;
                    case "theme":prefs.dark=!prefs.dark;prefs.Save();Render();return;
                    case "cancel":
                        if(pairing!=null)pairing.Cancel();
                        if(officialLogin!=null){officialAttempt++;officialLogin.Cancel();}
                        if(packageTask!=null && packageProgress!=null && packageProgress.cancellable)packageTask.Cancel();
                        return;
                    case "pair-browser":OpenPairBrowser();return;
                    case "pair-inside":await OpenSignIn();return;
                    case "check":await Check(true);return;
                    case "releases":StoreApp.OpenURL(Updates.Releases);return;
                    case "source":StoreApp.OpenURL(Build.Source);return;
                }
                if(busy || !initialized)return;
                busy=true;owns=true;Render();
                if(r.action=="detect"){await Recheck();return;}
                if(r.action=="install"){await InstallDesktop(r.value);return;}
                if(r.action=="channel"){
                    if(r.value!="msix" && r.value!="portable")return;
                    await Probe(true,r.value);
                    await ResumeAccount();
                    Tip("已选择 "+(desktop.Portable?"便携版":"MSIX 版")+"。下次启动生效。");
                    return;
                }
                if(r.action!="download"){
                    if(!Ready)return;
                    if(desktop.Stamp()!=visibleStamp){await Recheck();return;}
                }
                switch(r.action){
                    case "devices":StoreApp.OpenURL(Net.Site+"/launcher");return;
                    case "recharge":StoreApp.OpenURL(Net.Site+"/purchase");lastUpdate=DateTime.MinValue;return;
                    case "mode":
                        if(r.value!="relay" && r.value!="direct")return;
                        prefs.mode=r.value;prefs.Save();
                        if(prefs.mode=="relay" && hasSession)await Fetch();
                        if(prefs.mode=="direct")await CheckOfficial();
                        break;
                    case "select":
                        if(prefs.mode!="direct")return;
                        prefs.Select(r.value);
                        signedHome=null;Render();
                        await CheckOfficial();
                        if(StoreApp.Running())Tip("已选择下次启动使用的账号。切换前请先保存任务并退出已打开的 Codex。");
                        break;
                    case "add":if(prefs.mode=="direct")await AuthorizeOfficial(prefs.Prepare(r.value));break;
                    case "official":if(prefs.mode=="direct")await AuthorizeOfficial(null);break;
                    case "rename":
                        if(r.value!=null && r.value.Length>32)prefs.Rename(r.value.Substring(0,32),r.value.Substring(32));
                        break;
                    case "remove":
                        if(prefs.mode!="direct" || !prefs.profiles.Any(x=>x.id==r.value))return;
                        prefs.Remove(r.value);await CheckOfficial();
                        Tip("已移除备注，原本机目录和官方登录保持不变。");break;
                    case "login":case "login-browser":
                        if(prefs.mode=="relay")await Login(r.action=="login-browser");
                        break;
                    case "refresh":await Fetch();Tip("账户数据已刷新。");break;
                    case "logout":
                        try {await Task.Run(()=>Net.Call<object>("logout",null,IO.ReadSession()));}
                        catch(Notice ex){if(ex.Status!=401)throw;}
                        File.Delete(IO.SessionFile);account=null;
                        Tip("本机授权已撤销。");
                        break;
                    case "group":
                        long gid;
                        if(!long.TryParse(r.value,out gid) || !Group.IsTier(gid) || account==null || account.groups==null ||
                            !account.groups.Any(g=>g.id==gid))throw new Notice("请重新选择可用分组。");
                        await Task.Run(()=>Net.Call<object>("group",new {group_id=gid},IO.ReadSession()));
                        await Fetch();
                        if(account.group_id!=gid)throw new Notice("分组已变动，请核对最新结果。");
                        Tip("本机已换组，从下一次请求开始按新分组计费。");break;
                    case "launch":await Start();break;
                    case "restore":
                        StoreApp.RequireClosed();
                        if(Provider.LegacyState()!="relay")throw new Notice("没有可恢复的旧版配置。");
                        new Provider(Provider.DefaultHome()).Set(false);
                        provider="direct";Tip("已恢复官方提供商配置。");break;
                    case "language":
                    case "scan":
                    case "repair":
                    case "repair-catalog":
                        await RunTool(r);break;
                    case "download":
                        string tag=latest;
                        if(String.IsNullOrEmpty(tag))break;
                        Tip("正在下载并验证签名和文件完整性…");
                        var dir=await Task.Run(()=>Updates.Download(tag,Updates.IsPortable));
                        Process.Start(new ProcessStartInfo(dir){UseShellExecute=true});
                        Tip("下载已验证。请退出启动器，再打开新版安装包或解压便携版。");
                        break;
                }
            }catch(OperationCanceledException){Tip("已取消操作。");}
            catch(Notice ex){Tip(ex.Message);}
            catch(Exception){Tip("操作未完成，请检查网络、目录权限和应用状态。");}
            finally {if(owns){busy=false;Render();}}
        }
        async Task RunTool(Request r){
            string home=prefs.ActiveHome();
            bool relay=prefs.mode=="relay";
            var target=desktop;
            var isLanguage=r.action=="language";
            if(isLanguage && r.value!="chinese" && r.value!="restore")return;
            string message=null;
            toolProgress=isLanguage?"正在保存语言设置…":r.action=="repair-catalog"?"正在下载官方插件目录…":
                r.action=="repair"?"正在刷新 Git 来源…":"正在检测插件市场…";
            Render();
            IProgress<string> progress=new Progress<string>(text=>{
                if(!IsDisposed && toolProgress!=""){toolProgress=text;Render();}
            });
            try{
                var list=await Task.Run(()=>{
                    Packages.RequireTrusted(target);
                    Provider.PrepareTools(home,relay);
                    if(isLanguage){
                        message=Language.Sync(target.CLI,home,relay,r.value=="chinese");
                        return null;
                    }
                    if(r.action=="repair"){
                        Markets.Repair(target.CLI,home,r.value);
                        message="已完成 Git 来源刷新，请查看新的检测结果。";
                    }
                    if(r.action=="repair-catalog"){
                        var bytes=CuratedMarket.Download();
                        var saved=CuratedMarket.Install(home,bytes,()=>Markets.Registered(target.CLI,home),progress.Report);
                        message=saved?"已修复并验证，旧目录保留在本账号的 .tmp 文件夹。":"官方插件目录已就绪，请重新打开 Codex 查看。";
                    }
                    return Markets.Scan(target.CLI,home);
                });
                if(list!=null)Send("markets",list);
                if(message!=null)Tip(message);
            }finally{toolProgress="";}
        }
    }
}
