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
        sealed class RepairRequired : Exception {}
        string repairDigest;
        void PrepareLaunch(string home,bool relay){
            try{Provider.PrepareHome(home,relay);}
            catch(Notice){
                if(!relay || home!=IO.Data("Relay"))throw;
                Provider.CheckDirectory(home);
                var existing=new Provider(home);
                if(existing.State()!="external")throw;
                repairDigest=IO.Hash(existing.Read());
                throw new RepairRequired();
            }
        }
        async Task Start(LocalConversation choice=null){
            if(!Ready)throw new Notice("请先安装 Codex 桌面端。");
            bool relay=prefs.mode=="relay";
            await Task.Run(()=>Packages.RequireTrusted(desktop));
            string home=prefs.ActiveHome();
            if(choice!=null && (!prefs.historySync || historyOwner!=home ||
                (relay?account==null || !hasSession:signedHome!=home)))
                throw new Notice("当前账号已变更，请重新选择本机对话。");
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
            PrepareLaunch(home,relay);
            string syncMessage="";
            if(prefs.historySync){
                syncMessage=await SyncHistory(false);
                if(IsDisposed)return;
                if(choice!=null){
                    await Task.Run(()=>HistorySync.VerifySelection(choice,home,relay,desktop.CLI));
                    if(IsDisposed)return;
                }
                StoreApp.RequireClosed();
                if(relay && new Provider(home).State()!="relay")PrepareLaunch(home,true);
                if(desktop.Stamp()!=visibleStamp || new Provider(home).State()!=(relay?"relay":"direct"))
                    throw new Notice("启动期间桌面端或账号配置发生变化，请重新检查后启动。");
            }
            await Task.Run(()=>desktop.Start(home,choice==null?null:choice.id));
            Tip(choice!=null?"已请求 Codex 打开所选对话，请核对账号后再发送消息。":
                syncMessage!=""?"已启动 Codex。"+syncMessage:relay?"已启动 Codex，当前使用 AI Whale 独立目录。":"已启动 Codex，请核对官方账号和工作区。");
        }
        async Task<string> SyncHistory(bool manual,bool browse=false){
            if(!prefs.historySync)return "";
            string home=prefs.ActiveHome();
            if(manual){
                if(prefs.mode=="relay"?account==null || !hasSession:signedHome!=home)
                    throw new Notice("请先登录要同步到的账号。");
                StoreApp.RequireClosed();
                await Task.Run(()=>Packages.RequireTrusted(desktop));
                PrepareLaunch(home,prefs.mode=="relay");
            }
            using(var stop=new System.Threading.CancellationTokenSource()){
                historyTask=stop;historyProgress="正在检查本机对话…";
                historyOwner=home;historyResult=null;
                historyFound=null;
                Render();
                IProgress<string> updates=new Progress<string>(value=>{
                    if(IsDisposed || historyTask!=stop || stop.IsCancellationRequested)return;
                    historyProgress=value;Render();
                });
                try{
                    var checkedAt=Stopwatch.StartNew();
                    bool first=true;
                    // Recheck for an external desktop launch during a long scan.
                    Action guard=()=>{
                        if(!first && checkedAt.ElapsedMilliseconds<850)return;
                        first=false;checkedAt.Restart();
                        if(StoreApp.Running()){
                            stop.Cancel();
                            stop.Token.ThrowIfCancellationRequested();
                        }
                    };
                    historyResult=await Task.Run(()=>HistorySync.Run(prefs,desktop.CLI,updates.Report,stop.Token,manual&&!browse,guard));
                    stop.Token.ThrowIfCancellationRequested();
                    if(historyResult.warnings!=0)return historyResult.summary+"。请在「本机工具」查看详情。";
                    return manual || historyResult.added+historyResult.updated+historyResult.projectsAdded+historyResult.grouped+historyResult.repaired>0?historyResult.summary+"。":"";
                }catch(OperationCanceledException){throw;}
                catch(Exception){
                    historyResult=new HistoryResult{pending=1};
                    return "本次对话同步未完成，原记录已保留。可在「本机工具」重试。";
                }finally{historyProgress="";historyTask=null;Render();}
            }
        }
        async Task BrowseHistory(){
            if(!prefs.historySync)return;
            await SyncHistory(true,true);
            if(IsDisposed)return;
            StoreApp.RequireClosed();
            string home=prefs.ActiveHome();
            bool relay=prefs.mode=="relay";
            using(var stop=new System.Threading.CancellationTokenSource()){
                historyTask=stop;historyProgress="正在读取本机对话列表…";Render();
                try{
                    var choices=await Task.Run(()=>HistorySync.Recent(home,relay,desktop.CLI,stop.Token));
                    stop.Token.ThrowIfCancellationRequested();
                    if(IsDisposed || historyOwner!=home || home!=prefs.ActiveHome())return;
                    historyChoices=choices;
                }catch(OperationCanceledException){throw;}
                catch(Exception){throw new Notice("未能读取本机对话，请退出 Codex，检查所选账号后重试。");}
                finally{historyProgress="";historyTask=null;Render();}
            }
            Send("history-list",historyChoices.Select(x=>new{x.id,x.title,x.date}).ToArray());
        }
        async Task InspectHistory(string value){
            if(!prefs.historySync)return;
            if(value=="choose"){
                var choice=LocalPicker.Directory(this,"选择原 Codex 的 .codex 或 sessions 文件夹",Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
                if(choice==null)return;
                prefs.SetHistorySource(true,HistorySources.Selected(choice));
            }else if(value=="reset")prefs.SetHistorySource(true,null);
            else if(value=="off" || value=="on")prefs.SetHistorySource(value=="on",prefs.historyFolder);
            else if(value!="check")return;
            if(value!="check"){historyResult=null;historyOwner="";}
            historyFound=null;
            if(prefs.importOriginals){
                using(var stop=new System.Threading.CancellationTokenSource()){
                    historyTask=stop;
                    try{historyFound=await Task.Run(()=>HistorySources.Inspect(prefs,stop.Token));}
                    finally{historyTask=null;}
                }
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
                var digest=repairDigest;repairDigest=null;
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
                    case "rebuild-relay":
                        if(prefs.mode!="relay" || digest==null)return;
                        StoreApp.RequireClosed();
                        new Provider(prefs.ActiveHome()).Rebuild(digest);
                        Tip("已备份并重建中转配置，可以再次启动 Codex。");
                        break;
                    case "undo-relay":
                        if(prefs.mode!="relay")return;
                        StoreApp.RequireClosed();
                        new Provider(prefs.ActiveHome()).UndoRebuild();
                        Tip("已恢复重建前的中转配置。");break;
                    case "history-list":await BrowseHistory();break;
                    case "history-open":
                        var choice=choices==null?null:choices.FirstOrDefault(x=>x.id==r.value);
                        if(choice==null || !HistorySync.ValidId(r.value))throw new Notice("请重新选择本机对话。");
                        await Start(choice);
                        break;
                    case "history-sync":
                        if(r.value!="on" && r.value!="off")return;
                        prefs.SetHistorySync(r.value=="on");
                        historyFound=null;historyResult=null;
                        Tip(prefs.historySync?"下次启动前会同步本机账号的对话。":"已关闭自动同步，已同步的对话会保留。");
                        break;
                    case "project-sync":
                        if(!prefs.historySync || (r.value!="on" && r.value!="off"))return;
                        prefs.SetProjectSync(r.value=="on");
                        historyFound=null;historyResult=null;
                        Tip(prefs.syncProjects?"下次同步会恢复项目和对话归属。":"已关闭项目同步，已有项目会保留。");
                        break;
                    case "history-source":
                        try{await InspectHistory(r.value);}
                        catch(Notice e){Send("history-problem",e.Message);}
                        break;
                    case "history-now":
                        if(prefs.historySync)Tip(await SyncHistory(true));
                        break;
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
            }catch(RepairRequired){Send("repair-choice",true);}
            catch(OperationCanceledException){Tip("已取消操作。");}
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
