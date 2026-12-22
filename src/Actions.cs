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
        SharedAuth.Snapshot identities=new SharedAuth.Snapshot();
        NativeHistoryReport nativeReport;
        string SelectedId {get{return prefs.nativeSelection??"";}}
        void SelectOfficial(string id){
            if(id!="" && !identities.profiles.Any(p=>p.id==id))throw new Notice("请重新选择本机官方账号。");
            var previous=prefs.nativeSelection;
            prefs.nativeSelection=id;
            try{prefs.Save();}catch{prefs.nativeSelection=previous;throw;}
            signedHome=null;
        }
        bool Verified {
            get{return prefs.mode=="direct" && signedHome!=null &&
                (SelectedId==""?identities.current!=null:identities.profiles.Any(p=>p.id==SelectedId));}
        }
        async Task CheckOfficial(){
            var request=++officialAttempt;
            signedHome=null;
            if(prefs.mode!="direct" || !Ready)return;
            var target=desktop;
            try{
                var home=SharedConfig.Home(false);
                if(!Directory.Exists(home) || SharedConfig.Pending(home) || new Provider(home).State()=="external")return;
                var snapshot=await Task.Run(()=>{
                    Packages.RequireTrusted(target);
                    return SharedAuth.List(target.CLI,home,System.Threading.CancellationToken.None);
                });
                if(IsDisposed || request!=officialAttempt || prefs.mode!="direct" || desktop!=target)return;
                identities=snapshot;
                signedHome=home;
            }catch(Exception){if(request==officialAttempt)identities=new SharedAuth.Snapshot();}
            Render();
        }
        async Task AuthorizeOfficial(string title){
            StoreApp.RequireClosed();
            if(!Ready || prefs.mode!="direct")throw new Notice("请先选择官方账号。");
            string home=SharedConfig.Home(true);
            if(SharedConfig.Pending(home))throw new Notice("请先在「对话与项目」还原设置。");
            Provider.SharedPlain(IO.Utf8.GetString(new Provider(home).Read()));
            using(var stop=new System.Threading.CancellationTokenSource()){
                officialLogin=stop;
                authTitle=String.IsNullOrWhiteSpace(title)?"ChatGPT":title;
                Render();
                try{
                    var selected=await Task.Run(()=>{
                        Packages.RequireTrusted(desktop);
                        return SharedAuth.Login(desktop.CLI,home,title,stop.Token);
                    });
                    stop.Token.ThrowIfCancellationRequested();
                    await CheckOfficial();
                    if(!String.IsNullOrEmpty(selected) && !identities.profiles.Any(p=>p.id==selected))
                        throw new Notice("未能确认新登录的官方账号，请在 Codex 中核对。");
                    SelectOfficial(selected??"");
                    signedHome=home;
                    Tip("官方授权已完成。");
                }finally{authTitle="";officialLogin=null;Render();}
            }
        }
        async Task CheckRelay(){
            var selected=account==null?0:account.group_id;
            if(!Group.IsTier(selected) || !hasSession)throw new Notice("请先登录 AI Whale 并选择本机分组。");
            await Fetch();
            if(account==null || account.group_id!=selected || !account.enabled)
                throw new Notice("本机分组或授权已变化，请核对后再启动。");
            Group group=(account.groups??new Group[0]).FirstOrDefault(x=>x.id==selected);
            if(group==null || (!group.subscription && account.balance<=0))throw new Notice("该分组或余额不可用，请检查账号。");
            await Task.Run(()=>{Net.Credential();});
        }
        async Task ShowConversations(){
            var target=desktop;
            var home=SharedConfig.Home(false);
            if(SharedConfig.Pending(home))throw new Notice("请先在「对话与项目」还原设置。");
            var current=new Provider(home).State();
            if(current=="external")throw new Notice("当前通道由其他配置管理，已保留原设置。");
            if(!Directory.Exists(home))throw new Notice("暂时没有本机对话。");
            using(var stop=new System.Threading.CancellationTokenSource()){
                historyTask=stop;
                historyProgress="正在读取本机对话…";
                Render();
                try{
                    var list=await Task.Run(()=>{
                        Packages.RequireTrusted(target);
                        return HistorySync.Recent(home,current=="relay",target.CLI,stop.Token);
                    });
                    stop.Token.ThrowIfCancellationRequested();
                    historyOwner=home;
                    historyChoices=list;
                    Send("history-list",list.Select(x=>new{x.id,x.title,x.date}).ToArray());
                }finally{historyProgress="";historyTask=null;}
            }
        }
        async Task ApplyChannel(string action,LocalConversation choice=null){
            var target=desktop;
            var relay=prefs.mode=="relay";
            var restore=action=="shared-restore";
            var home=SharedConfig.Home(false);
            StoreApp.RequireClosed();
            if(!restore){
                if(!Ready)throw new Notice("请先安装 Codex。");
                await Task.Run(()=>Packages.RequireTrusted(target));
                if(SharedConfig.Pending(home))throw new Notice("请先在「对话与项目」还原设置。");
                Provider.SharedPlain(IO.Utf8.GetString(new Provider(home).Read()));
                if(relay)await CheckRelay();
                else{
                    if(!Verified)await CheckOfficial();
                    if(!Verified && SelectedId!="")throw new Notice("所选官方账号已不可用，请重新选择或登录。");
                    if(!Verified)await AuthorizeOfficial("");
                    if(!Verified)throw new Notice("请完成官方登录后重试。");
                }
            }
            if(choice!=null && (historyOwner!=home || !HistorySync.ValidId(choice.id)))throw new Notice("请重新选择本机对话。");
            using(var stop=new System.Threading.CancellationTokenSource()){
                historyTask=stop;
                historyProgress="正在核对本机配置并备份…";
                Render();
                IProgress<string> progress=new Progress<string>(msg=>{
                    if(!IsDisposed && historyTask==stop && !stop.IsCancellationRequested){historyProgress=msg;Render();}
                });
                try{
                    Action guard=()=>{StoreApp.RequireClosed();if(!restore && target.Stamp()!=visibleStamp)throw new Notice("桌面端已更新，请重新检测。");};
                    nativeReport=null;
                    historyResult=null;
                    historyOwner=home;
                    nativeReport=await Task.Run(()=>SharedConfig.Apply(relay,restore,guard,progress,stop.Token));
                    provider=Provider.LegacyState();
                    if(restore){
                        prefs.mode="direct";prefs.Save();
                        if(Ready)await CheckOfficial();
                        Tip("已还原官方通道，保留本机对话和项目。");
                        return;
                    }
                    stop.Token.ThrowIfCancellationRequested();
                    guard();
                    if(!relay){
                        var id=SelectedId;
                        await Task.Run(()=>SharedAuth.Select(target.CLI,home,id,stop.Token));
                        await CheckOfficial();
                        if(!Verified || id!="" && identities.activeId!=id)throw new Notice("无法确认所选账号，已停止启动。");
                    }
                    if(action=="history-import"){
                        historyResult=await Task.Run(()=>HistorySync.ImportLegacy(prefs,target.CLI,progress.Report,stop.Token,guard));
                        Tip(historyResult.summary);
                    }else if(action=="launch"){
                        if(choice!=null)await Task.Run(()=>HistorySync.VerifySelection(choice,home,relay,target.CLI));
                        guard();
                        stop.Token.ThrowIfCancellationRequested();
                        if(new Provider(home).State()!=(relay?"relay":"direct"))throw new Notice("提供商已变化，请重新切换。");
                        await Task.Run(()=>target.Start(home,choice==null?null:choice.id));
                        Tip(nativeReport.missing>0?"已启动，部分记录缺少本地文件，详见「对话与项目」。":nativeReport.encrypted?"已启动。部分加密上下文可能需要切回原账号续聊。":"已通过"+(relay?" AI Whale ":"官方账号")+"启动 Codex。");
                    }else Tip("已应用所选通道，直接打开 Codex 也会使用它。");
                }finally{historyProgress="";historyTask=null;}
            }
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
                    case "history-dismiss":historyChoices=null;return;
                    case "cancel":
                        if(historyTask!=null){historyTask.Cancel();historyProgress="正在安全停止…";Render();}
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
                var choices=historyChoices;
                historyChoices=null;
                busy=true;owns=true;Render();
                if(r.action=="detect"){await Recheck();return;}
                if(r.action=="locate"){await SelectDesktop(r.value);return;}
                if(r.action=="install"){await InstallDesktop(r.value);return;}
                if(r.action=="channel"){
                    if(r.value!="msix" && r.value!="portable" && r.value!="local")return;
                    await Probe(true,r.value);
                    await ResumeAccount();
                    Send("installed",desktop.Channel);
                    Tip("已选择 "+(desktop.External?"本机已有版本":desktop.Portable?"便携版":"MSIX 版")+"。下次启动生效。");
                    return;
                }
                if(r.action=="shared-restore"){await ApplyChannel(r.action);return;}
                if(r.action!="download"){
                    if(!Ready)return;
                    if(desktop.Stamp()!=visibleStamp){await Recheck();return;}
                }
                switch(r.action){
                    case "devices":StoreApp.OpenURL(Net.Site+"/launcher");return;
                    case "recharge":StoreApp.OpenURL(Net.Site+"/purchase");lastUpdate=DateTime.MinValue;return;
                    case "mode":
                        historyResult=null;historyChoices=null;
                        if(r.value!="relay" && r.value!="direct")return;
                        prefs.mode=r.value;prefs.Save();
                        if(prefs.mode=="relay" && hasSession)await Fetch();
                        if(prefs.mode=="direct")await CheckOfficial();
                        break;
                    case "select":
                        if(prefs.mode!="direct")return;
                        SelectOfficial(r.value);
                        await CheckOfficial();break;
                    case "add":case "official":await AuthorizeOfficial(r.value??"");break;
                    case "rename":case "remove":
                        if(prefs.mode!="direct" || r.value==null || r.value.Length<32)return;
                        var id=r.value.Substring(0,32);
                        if(!identities.profiles.Any(x=>x.id==id))return;
                        if(r.action=="remove"){
                            SharedAuth.Hide(id);
                            if(SelectedId==id)SelectOfficial("");
                        }else SharedAuth.Rename(id,r.value.Substring(32));
                        await CheckOfficial();break;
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
                    case "history-list":await ShowConversations();break;
                    case "launch":case "history-import":case "history-now":
                        await ApplyChannel(r.action);break;
                    case "history-open":
                        var choice=choices==null?null:choices.FirstOrDefault(x=>x.id==r.value);
                        if(choice==null)throw new Notice("请重新选择本机对话。");
                        await ApplyChannel("launch",choice);break;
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
            }
            catch(OperationCanceledException){Tip("已停止后续操作，请在「对话与项目」核对当前通道。");}
            catch(Notice ex){Tip(ex.Message);}
            catch(Exception){Tip("操作未完成，请检查网络、目录权限和应用状态。");}
            finally {if(owns){busy=false;Render();}}
        }
        async Task RunTool(Request r){
            string home=SharedConfig.Home(true);
            bool relay=new Provider(home).State()=="relay";
            if(SharedConfig.Pending(home))throw new Notice("请先还原通道设置。");
            if(r.action!="scan")StoreApp.RequireClosed();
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
