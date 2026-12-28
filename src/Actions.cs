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
        string officialIssue="";
        SharedAuth.Expected historyLogin;
        RelaySelection historyDevice;
        void ResetOfficial(string reason=""){
            officialAttempt++;
            signedHome=null;
            identities=new SharedAuth.Snapshot();
            officialIssue=reason;
            historyLogin=null;
        }
        void SelectOfficial(string id){
            if(id==null || id!="" && identities.ExpectedFor(id)==null)
                throw new Notice("请重新选择本机官方账号。");
            var previous=prefs.nativeSelection;
            prefs.nativeSelection=id;
            try{prefs.Save();}catch{prefs.nativeSelection=previous;throw;}
            // This is a preference only. Do not ask the CLI to switch or
            // replace the currently confirmed account on a single click.
        }
        bool Verified {
            get{return prefs.mode=="direct" && signedHome!=null && identities.ExpectedFor(SelectedId)!=null;}
        }
        async Task CheckOfficial(){
            ResetOfficial();
            var request=officialAttempt;
            if(prefs.mode!="direct" || !Ready)return;
            var target=desktop;
            var stamp=visibleStamp;
            try{
                var home=SharedConfig.Home(false);
                if(!Directory.Exists(home)){officialIssue="本机尚未登录官方账号。";return;}
                if(SharedConfig.Pending(home)){officialIssue="请先还原设置，再核对账号。";return;}
                if(new Provider(home).State()=="external"){
                    officialIssue="启动时将覆盖旧通道，再核对官方登录。";return;
                }
                var snapshot=await Task.Run(()=>{
                    Packages.RequireTrusted(target);
                    if(target.Stamp()!=stamp)throw new Notice("程序已更新，请重新检测。");
                    return SharedAuth.List(target.CLI,home,System.Threading.CancellationToken.None);
                });
                if(IsDisposed || request!=officialAttempt || prefs.mode!="direct" || desktop!=target)return;
                if(home!=SharedConfig.Home(false) || target.Stamp()!=stamp){
                    officialIssue="程序或数据目录已变化，请重新检测。";return;
                }
                identities=snapshot;
                signedHome=home;
                if(snapshot.current==null)officialIssue="本机尚未确认官方登录。";
            }catch(Exception){
                if(request==officialAttempt)ResetOfficial("无法核对官方账号或工作区，请重新检测。");
            }finally{if(!IsDisposed && request==officialAttempt)Render();}
        }
        async Task<SharedAuth.Expected> AuthorizeOfficial(string title){
            StoreApp.RequireClosed();
            if(!Ready || prefs.mode!="direct")throw new Notice("请先选择官方账号。");
            var target=desktop;
            string home=SharedConfig.Home(true);
            if(SharedConfig.Pending(home))throw new Notice("请先在「对话与项目」还原设置。");
            Provider.SharedPlain(IO.Utf8.GetString(new Provider(home).Read()));
            using(var stop=new System.Threading.CancellationTokenSource()){
                officialLogin=stop;
                authTitle=String.IsNullOrWhiteSpace(title)?"ChatGPT":title;
                ResetOfficial("正在等待浏览器授权。");
                Render();
                try{
                    var selected=await Task.Run(()=>{
                        Packages.RequireTrusted(target);
                        if(target.Stamp()!=visibleStamp)throw new Notice("程序已更新，请重新检测。");
                        return SharedAuth.LoginVerified(target.CLI,home,title,stop.Token);
                    });
                    stop.Token.ThrowIfCancellationRequested();
                    await CheckOfficial();
                    stop.Token.ThrowIfCancellationRequested();
                    LaunchIdentity.RequireActive(identities,selected,false);
                    SelectOfficial(identities.supportsSwitching?selected.Id:"");
                    Tip("官方授权已完成。");
                    return selected;
                }catch{
                    ResetOfficial("授权未确认，请重新核对本机登录。");
                    throw;
                }finally{authTitle="";officialLogin=null;Render();}
            }
        }

        async Task ShowConversations(){
            var target=desktop;
            var home=SharedConfig.Home(false);
            bool relay=prefs.mode=="relay";
            var selected=relay?null:identities.ExpectedFor(SelectedId);
            var device=relay?new RelaySelection(account,accountStamp):null;
            if(!relay)LaunchIdentity.RequireSelection(identities,SelectedId,selected,true);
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
                    historyLogin=selected;
                    historyDevice=device;
                    historyChoices=list;
                    // Project names are optional. Keep the bounded list available even
                    // when escaping many unusual names exceeds the WebView message limit.
                    try{Send("history-list",list.Select(x=>new{x.id,x.title,x.date,x.project}).ToArray());}
                    catch(InvalidOperationException){Send("history-list",list.Select(x=>new{x.id,x.title,x.date}).ToArray());}
                }finally{historyProgress="";historyTask=null;}
            }
        }
        SwitchStep switching;
        SwitchOperation activeSwitch;

        void StopHistory(){
            if(historyTask==null)return;
            if(activeSwitch!=null && !activeSwitch.RequestStop()){
                Tip("正在写入或校验，请等待完成。");
                return;
            }
            historyTask.Cancel();
            if(officialLogin!=null)officialLogin.Cancel();
            historyProgress="正在安全停止…";Render();
        }
        async Task ApplyChannel(string action,LocalConversation choice=null,bool defaultImages=false,
            Action<System.Threading.CancellationToken> restart=null){
            var target=desktop;
            bool relay=prefs.mode=="relay",restore=action=="shared-restore",importing=action=="history-import";
            bool replaceRoute=action=="launch" || action=="history-now";
            var route=relay && !restore?"AI Whale":"官方";
            string id=SelectedId;
            var expected=choice!=null?historyLogin:identities.ExpectedFor(id);
            RelaySelection device=choice!=null?historyDevice:null;
            using(var images=new ImageLaunch())
            using(var stop=new System.Threading.CancellationTokenSource()){
                var sink=new Progress<SwitchStep>(step=>{
                    if(IsDisposed || historyTask!=stop || stop.IsCancellationRequested || officialLogin!=null)return;
                    switching=step;historyProgress=step.Heading;
                    Send("switch-progress",new{historyProgress,switching});
                });
                var op=new SwitchOperation(sink,importing);
                if(importing)op.Profiles=prefs.profiles.Select(profile=>profile.id).ToArray();
                activeSwitch=op;
                historyTask=stop;
                switching=new SwitchStep{phase="preflight",detail="",canCancel=true,message=""};
                historyProgress="正在检查 Codex 进程和所选通道";
                historyResult=null;nativeReport=null;
                bool handedOff=false;
                Render();
                try{
                    var home=SharedConfig.Home(false);
                    string stamp=visibleStamp;
                    Action guard=()=>{
                        SwitchProcesses.RequireIdle();
                        if(home!=SharedConfig.Home(false))throw new Notice("Codex 目录已改变，请重新检查。");
                        if(!restore && target.Stamp()!=stamp)throw new Notice("桌面端已更新，请重新检测。");
                    };
                    if(restart==null)guard();
                    if(choice!=null && (historyOwner!=home || !HistorySync.ValidId(choice.id)))
                        throw new Notice("请重新选择本机对话。");
                    if(!restore){
                        if(!Ready)throw new Notice("请先安装 Codex。");
                        if(SharedConfig.Pending(home))throw new Notice("请先在「对话与项目」还原设置。");
                        await Task.Run(()=>Packages.RequireTrusted(target));
                        stop.Token.ThrowIfCancellationRequested();
                        if(!relay && expected!=null){
                            if(home!=signedHome)throw new Notice("数据目录已变化，请重新核对登录。");
                            op.Report("preflight","正在核对待选账号和工作区");
                            await CheckOfficial();
                            LaunchIdentity.RequireSelection(identities,id,expected,choice!=null);
                        }else if(!relay && (importing || choice!=null || id!="")){
                            throw new Notice("未能确认所选官方账号，请重新选择本机登录。");
                        }
                        var shown=account;
                        if(relay){
                            if(choice==null)device=new RelaySelection(account,accountStamp);
                            if(device==null)throw new Notice("请重新选择要打开的对话。");
                            await CheckRelay(device,true);
                        }
                        // Validate the target and login before asking the old
                        // desktop to quit. All writes still require a full idle check.
                        if(restart!=null){
                            op.Report("preflight","正在等待 Codex 正常退出，请处理未保存的工作");
                            await Task.Run(()=>restart(stop.Token));
                            guard();
                            stop.Token.ThrowIfCancellationRequested();
                        }
                        if(relay){
                            if(defaultImages && action=="launch" && choice==null && !ImageAccount.Enabled(account)){
                                var current=account;
                                var pairingStamp=accountStamp;
                                var session=SessionFor(pairingStamp);
                                Action checkImage=()=>{
                                    stop.Token.ThrowIfCancellationRequested();
                                    guard();
                                    device.CheckSession(SessionStamp());
                                };
                                op.Report("preflight","正在准备本机 AI 生图");
                                var activated=await Task.Run(()=>images.EnableDefault(relayApi,shown,current,session,home,checkImage));
                                checkImage();
                                if(activated!=null){
                                    device.Check(activated,pairingStamp);
                                    var ticket=usage.Begin(pairingStamp,DateTimeOffset.UtcNow);
                                    if(!usage.Complete(ticket,SessionStamp(),activated,DateTimeOffset.UtcNow))throw ChangedSession();
                                    usage.RequireLaunch();
                                }
                            }
                            if(ImageAccount.Enabled(account) || VideoPolicy.Enabled(account))images.Select(account,SessionFor(accountStamp));
                        }
                    }
                    stop.Token.ThrowIfCancellationRequested();
                    historyOwner=home;
                    var language=action=="launch"?Language.Queued(prefs,home):null;
                    bool localeChanged=false;
                    if(language!=null){
                        guard();
                        op.BeginWrite(stop.Token);
                        op.Report("preflight","正在应用已保存的语言设置");
                        localeChanged=!await Task.Run(()=>Language.ApplyPending(target.CLI,home,language));
                        Language.Queue(prefs,home,null);
                        op.SafePoint();
                    }
                    nativeReport=await Task.Run(()=>SharedConfig.Apply(relay,restore,guard,op,stop.Token,replaceRoute,images));
                    provider=Provider.LegacyState();
                    string message;
                    bool partial=false;
                    if(restore){
                        prefs.mode="direct";prefs.Save();usage.Reset();
                        if(Ready)await CheckOfficial();
                        message="已还原官方通道，保留本机对话和项目。";
                    }else{
                        stop.Token.ThrowIfCancellationRequested();
                        Action checkApplied=()=>{
                            guard();
                            if(new Provider(home).State()!=(relay?"relay":"direct"))
                                throw new Notice("通道已变化，请重新切换。");
                        };
                        Action guardImages=()=>{
                            device.CheckSession(SessionStamp());
                            checkApplied();
                        };
                        checkApplied();
                        if(!relay){
                            op.Report("verify","正在核对官方账号");
                            await CheckOfficial();
                            stop.Token.ThrowIfCancellationRequested();
                            if(expected==null){
                                if(signedHome==null)throw new Notice("无法读取官方登录，请在 Codex 中核对后重试。");
                                expected=identities.ExpectedFor(id);
                                if(expected==null){
                                    historyProgress="";Render();
                                    expected=await AuthorizeOfficial("");
                                    id=SelectedId;
                                }
                            }
                            LaunchIdentity.RequireSelection(identities,id,expected,choice!=null);
                            checkApplied();
                            op.BeginWrite(stop.Token);
                            op.Report("verify","正在应用并核对官方登录");
                            ResetOfficial("正在核对实际登录。");
                            await Task.Run(()=>SharedAuth.Select(target.CLI,home,id,expected,stop.Token,()=>{
                                op.SafePoint();
                                op.Report("verify","正在等待浏览器授权");
                            }));
                            await CheckOfficial();
                            LaunchIdentity.RequireActive(identities,expected,choice!=null);
                            op.SafePoint();
                        }else{
                            op.Report("verify","正在核对当前设备和计费分组");
                            await CheckRelay(device,false);
                        }
                        stop.Token.ThrowIfCancellationRequested();
                        checkApplied();
                        if(importing){
                            op.Report("import","正在核对旧版记录和剩余空间");
                            historyResult=await Task.Run(()=>{
                                op.Plan.RecheckImportSources(stop.Token);
                                return HistorySync.ImportLegacy(prefs,target.CLI,msg=>op.Report("import",msg),stop.Token,checkApplied);
                            });
                            message=historyResult.summary;
                            partial=historyResult.warnings>0;
                        }else if(action=="launch"){
                            if(choice!=null){
                                op.Report("verify","正在核对所选对话");
                                await Task.Run(()=>HistorySync.VerifySelection(choice,home,relay,target.CLI));
                                if(!relay){
                                    await CheckOfficial();
                                    LaunchIdentity.RequireActive(identities,expected,true);
                                }
                            }
                            if(relay)device.CheckSession(SessionStamp());
                            checkApplied();
                            op.BeginWrite(stop.Token);
                            op.Report("launch","正在通过"+route+"通道打开 Codex");
                            if(relay && images.AnyPrepared){
                                var current=account;
                                await Task.Run(()=>images.Activate(home,current,guardImages));
                                guardImages();
                            }
                            if(Language.Status(home).offline && OfflineChinese.Supported(target))op.Report("launch","正在尝试加载 Codex 内置中文");
                            var localized=await Task.Run(()=>target.Start(home,choice==null?null:choice.id));
                            handedOff=true;
                            message="已通过"+route+"通道启动 Codex。";
                            if(localized==false){
                                partial=true;
                                message+=OfflineChinese.Supported(target)?"未能确认简体中文是否加载，部分界面可能仍显示英文。":
                                    "当前版本不支持离线加载，已保留语言设置。";
                            }
                        }else message="已应用"+route+"通道，直接打开 Codex 也会使用它。";
                        if(relay && action!="launch" && images.AnyPrepared){
                            var current=account;
                            guardImages();
                            await Task.Run(()=>images.Activate(home,current,guardImages));
                            guardImages();
                            handedOff=true;
                        }
                    }
                    if(localeChanged){message+="检测到语言被手动修改，已保留当前设置。";partial=true;}
                    if(!String.IsNullOrEmpty(images.Warning)){message+=images.Warning;partial=true;}
                    if(!String.IsNullOrEmpty(images.Video.Warning)){message+=images.Video.Warning;partial=true;}
                    if(nativeReport.missing>0)message+="部分记录缺少本地文件，详见「对话与项目」。";
                    else if(nativeReport.encrypted)message+="部分加密上下文可能需要切回原账号续聊。";
                    switching=op.Result(partial?"partial":"done",message);
                    Tip(message);
                    if(action=="launch")HideToTray(partial || nativeReport.missing>0 || nativeReport.encrypted?message:null);
                }catch(Exception error){
                    // A tray or notification failure after a successful handoff
                    // must not invalidate the grant already in use by Codex.
                    if(!handedOff)images.Abort();
                    bool cancelled=error is OperationCanceledException;
                    if(!relay && op.Applied && signedHome==null)ResetOfficial("实际登录未确认，请重新核对。");
                    var notice=error as Notice;
                    string message=notice!=null?notice.Message:cancelled?"已停止后续操作。":
                        error is UnauthorizedAccessException?"没有写入权限，请检查目录权限。":
                        error is IOException?"读写失败，请检查文件占用和磁盘空间。":"请检查网络、目录权限和应用状态。";
                    string phase=cancelled?"cancelled":"failed";
                    if(op.Applied){
                        phase="partial";
                        message=route+"通道已应用。"+(importing?"已导入的记录会保留。":"")+message;
                    }else if(op.StartedWrite){
                        phase=restore?"failed":"partial";
                        message=(restore?"恢复未完成。":"切换中断，请先还原设置。")+message;
                    }else if(cancelled)message="已取消，原通道未更改。";
                    switching=op.Result(phase,message);
                    Tip(message);
                }finally{
                    activeSwitch=null;historyProgress="";historyTask=null;
                }
            }
        }
        async void Receive(object sender,CoreWebView2WebMessageReceivedEventArgs args){
            if(args.Source!="about:blank")return;
            Request r;
            try {
                if(args.WebMessageAsJson.Length>2048)return;
                r=IO.Parse<Request>(args.WebMessageAsJson);
                if(r==null || RestartReply(r))return;
            }catch{return;}
            bool owns=false;
            Request saved=null;
            try{
                if(updateTask!=null){
                    if(r.action=="cancel" && launcherUpdate!=null && launcherUpdate.cancellable)updateTask.Cancel();
                    return;
                }
                if(r.action!=null && r.action.StartsWith("preview-",StringComparison.Ordinal)){
                    if(!diagnosticOpen && !diagnosticOnly)await PreviewAction(r);
                    return;
                }
                if(previewOnly){
                    if(!initialized && r.action=="ready"){
                        initialized=true;
                        Send("preview-only",new{});
                    }
                    return;
                }
                if(previewOpen)return;
                if(r.action!=null && r.action.StartsWith("diag-",StringComparison.Ordinal)){
                    await DiagnosticAction(r);
                    return;
                }
                if(diagnosticOnly){
                    if(!initialized && r.action=="ready"){
                        initialized=true;
                        Send("diagnostic-only",new{});
                    }
                    return;
                }
                if(diagnosticOpen)return;
                switch(r.action){
                    case "ready":
                        if(initialized)return;
                        initialized=true;busy=true;owns=true;Render();periodic.Start();refresh.Start();
                        bool checkedRecovery=false;
                        try{
                            checkedRecovery=!await Task.Run(()=>SharedConfig.CheckRecovery());
                            if(!checkedRecovery)
                                switching=new SwitchStep{phase="partial",message="上次切换中断，请退出 Codex 后还原设置。"};
                        }catch{
                            switching=new SwitchStep{phase="failed",message="未能核对恢复记录，请检查本机目录和备份权限。"};
                        }
                        var startupCheck=Check(false);
                        await Probe(true,null);
                        if(checkedRecovery || prefs.mode=="relay")await ResumeAccount();
                        busy=false;owns=false;Render();
                        await Task.WhenAll(startupCheck,CheckCodex(false));
                        return;
                    case "theme":prefs.dark=!prefs.dark;prefs.Save();Render();return;
                    case "motion":
                    case "updates":{
                        if(r.value!="on" && r.value!="off")return;
                        bool oldMotion=prefs.reduceMotion,oldUpdates=prefs.manualUpdates;
                        if(r.action=="motion")prefs.reduceMotion=r.value=="off";
                        else prefs.manualUpdates=r.value=="off";
                        try{prefs.Save();}
                        catch{prefs.reduceMotion=oldMotion;prefs.manualUpdates=oldUpdates;Render();throw;}
                        Render();
                        if(oldUpdates && !prefs.manualUpdates)await Check(false);
                        return;
                    }
                    case "history-dismiss":historyChoices=null;return;
                    case "view-home":
                        if(initialized && !busy)System.Windows.Forms.MessageBox.Show(this,SharedConfig.Home(false)+
                            "\r\n\r\n原版 Codex 和启动器使用同一目录时，才能看到相同的本机记录。若路径不同，请核对 CODEX_HOME。此路径包含私人信息，请勿发送给他人。",
                            "正在使用的 Codex 目录");
                        return;
                    case "cancel":
                        StopHistory();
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
                if(r.action=="codex-auto"){await SetCodexAuto(r.value);return;}
                if(r.action=="codex-check"){await CheckCodex(true);return;}
                if(r.action=="codex-later"){DeferCodex(r.value);Render();return;}
                if(r.action=="refresh"){if(Ready)await RefreshUsage(true);return;}
                var choices=historyChoices;
                historyChoices=null;
                busy=true;owns=true;Render();
                if(r.action=="codex-update"){await UpdateCodex(r.value);return;}
                if(r.action=="detect"){await Recheck();return;}
                if(r.action=="locate"){await SelectDesktop(r.value);return;}
                if(r.action=="installation-path"){ShowInstallation(r.value);return;}
                if(r.action=="choose-installation"){await ChooseInstallation(programs.Find(r.value));return;}
                if(r.action=="install"){await InstallDesktop(r.value);return;}
                if(r.action=="channel"){
                    if(r.value!="msix" && r.value!="portable" && r.value!="local")return;
                    var priorPath=desktop.PathName;
                    await Probe(true,r.value);
                    Send("installed",desktop.Channel);
                    Tip("已选择 "+(desktop.External?"本机已有版本":desktop.Portable?"便携版":"MSIX 版")+"。下次启动生效。");
                    await AfterProgramChoice(priorPath);
                    return;
                }
                if(r.action=="shared-restore"){await ApplyChannel(r.action);return;}
                if(r.action!="download"){
                    if(!Ready)return;
                    if(desktop.Stamp()!=visibleStamp){await Recheck();return;}
                }
                RequireRelayAction(r);
                switch(r.action){
                    case "copy-device":CopyDeviceNumber();return;
                    case "devices":case "limits":case "recharge":
                        if(prefs.mode!="relay")return;
                        StoreApp.OpenURL(Net.Site+(r.action=="devices"?"/launcher":r.action=="limits"?"/keys":"/purchase"));
                        usage.ReturnFromWebsite();return;
                    case "mode":
                        historyResult=null;historyChoices=null;
                        if(r.value!="relay" && r.value!="direct")return;
                        if(prefs.mode==r.value)return;
                        if(r.value=="direct"){
                            var videoMessage=await Task.Run(()=>VideoRegistration.Stop(false));
                            if(videoMessage!="")Tip(videoMessage);
                        }
                        if(r.value=="direct" && !StoreApp.Running()){
                            var imageMessage=await Task.Run(()=>ImageRegistration.Stop());
                            if(imageMessage!="")Tip(imageMessage);
                        }
                        usage.Reset();
                        prefs.mode=r.value;prefs.Save();
                        bool changingRoute=new Provider(SharedConfig.Home(false)).State()!=prefs.mode;
                        if(prefs.mode=="relay"){
                            ResetOfficial();
                            if(changingRoute && TrayEnabled)await RefreshUsage();
                            else StartUsageRefresh();
                        }else await CheckOfficial();
                        if(changingRoute)await LaunchOrOffer(prefs.mode=="direct"?
                            "已选择官方账号。重启后将切换到官方通道。":
                            "已选择 AI Whale 账号。重启后将通过 AI Whale 续聊和计费。");
                        break;
                    case "select":
                        if(prefs.mode!="direct")return;
                        var previousId=SelectedId;
                        SelectOfficial(r.value);
                        if(previousId!=SelectedId && !SharedAuth.Matches(identities,identities.ExpectedFor(SelectedId)))
                            await LaunchOrOffer("已选择新的官方账号。重启后会切换账号和工作区。");
                        break;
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
                    case "logout":await LogoutRelay();break;
                    case "video-enable":case "video-disable":
                        await ChangeVideo(r);saved=r;
                        if(r.action=="video-enable")await LaunchOrOffer("视频已开启，下次通过 AI Whale 启动 Codex 后生效。",saved:r);
                        break;
                    case "video-refresh":case "video-open":case "video-copy":
                        await VideoAction(r);break;
                    case "image-enable":case "image-confirm":case "image-model":case "image-disable":
                        await ChangeImage(r);saved=r;
                        if(r.action!="image-disable")await LaunchOrOffer(r.action=="image-model"?
                            "已保存生图模型。重启后将使用新模型。":"已开启 AI 生图。重启后就可以在 Codex 中使用。",saved:r);
                        break;
                    case "group":
                        long gid;
                        if(!long.TryParse(r.value,out gid))throw new Notice("请重新选择可用分组。");
                        await Fetch(gid);saved=r;
                        Tip("本机已换组，从下一次请求开始按新分组计费。");break;
                    case "history-list":await ShowConversations();break;
                    case "launch":await LaunchOrOffer(defaultImages:r.value=="image-auto");break;
                    case "history-import":case "history-now":
                        await ApplyChannel(r.action);break;
                    case "history-open":
                        var choice=choices==null?null:choices.FirstOrDefault(x=>x.id==r.value);
                        if(choice==null)throw new Notice("请重新选择本机对话。");
                        await LaunchOrOffer(choice:choice);break;
                    case "language":
                    case "scan":
                    case "repair":
                    case "repair-catalog":
                        await RunTool(r);break;
                    case "download":
                        if(!checking && !String.IsNullOrEmpty(latest))await UpdateLauncher(latest);
                        break;
                }
            }
            catch(OperationCanceledException){Tip("已停止后续操作，请在「对话与项目」核对当前通道。");}
            catch(Notice ex){Tip(ex.Message);}
            catch(Exception){Tip("操作未完成，请检查网络、目录权限和应用状态。");}
            finally {if(owns){busy=false;RenderState(saved);}}
        }
        async Task UpdateLauncher(string tag){
            bool portable=Updates.IsPortable;
            string exe=System.Windows.Forms.Application.ExecutablePath;
            using(var stop=new System.Threading.CancellationTokenSource()){
                updateTask=stop;
                launcherUpdate=new Updates.ProgressInfo("prepare");
                Render();
                IProgress<Updates.ProgressInfo> progress=new Progress<Updates.ProgressInfo>(step=>{
                    if(updateTask!=stop || IsDisposed || !launcherUpdate.cancellable || stop.IsCancellationRequested)return;
                    launcherUpdate=step;
                    Send("launcher-update",step);
                });
                try{
                    string destination=null;
                    string folder=await Task.Run(()=>{
                        destination=UpdateTarget.Destination(exe,portable);
                        return Updates.Download(tag,portable,stop.Token,progress.Report);
                    });
                    // Change the cancellation boundary on the same UI thread which
                    // receives Cancel. A cancelled download must never start the worker.
                    if(stop.IsCancellationRequested){
                        await Task.Run(()=>Updates.DiscardDownload(folder,tag,portable));
                        throw new OperationCanceledException(stop.Token);
                    }
                    launcherUpdate=new Updates.ProgressInfo("install");
                    Send("launcher-update",launcherUpdate);
                    await Task.Run(()=>UpdateHandoff.Start(folder,tag,portable,destination,stop.Token));
                    launcherUpdate=new Updates.ProgressInfo("restart");
                    Send("launcher-update",launcherUpdate);
                    await Task.Delay(450);
                }catch(OperationCanceledException){Tip("已取消更新，当前版本未改动。");return;}
                catch(Notice){throw;}
                catch(Exception){throw new Notice("无法启动更新，请检查启动器目录、磁盘空间与权限。当前版本未改动。");}
                finally{updateTask=null;launcherUpdate=null;}
            }
            ExitLauncher();
        }
        string lastMarketScan;
        static string MarketState(StoreApp target,string home){
            var stamp=target.Stamp();
            if(stamp=="" || !String.Equals(home,SharedConfig.Home(false),StringComparison.OrdinalIgnoreCase) ||
                SharedConfig.Pending(home))throw new Notice("Codex 或目录已变化，请重新检测市场。");
            return IO.Hash(IO.Utf8.GetBytes(stamp+"|"+home+"|"+IO.Hash(new Provider(home).Read())));
        }
        async Task RunTool(Request r){
            string home=SharedConfig.Home(true);
            bool relay=new Provider(home).State()=="relay";
            if(SharedConfig.Pending(home))throw new Notice("请先还原通道设置。");
            var target=desktop;
            var isLanguage=r.action=="language";
            if(isLanguage && r.value=="cancel" && Language.Queued(prefs,home)!=null){
                Language.Queue(prefs,home,null);
                Tip("已取消待应用的语言设置。");
                return;
            }
            if(isLanguage && r.value=="standard"){
                if(Language.Queued(prefs,home)!=null)Language.Queue(prefs,home,null);
                Tip(Language.DisableOffline(home));
                if(StoreApp.Running())await LaunchOrOffer("离线加载已关闭。重新启动后将使用 Codex 自身的语言设置。");
                return;
            }
            bool offline=isLanguage && r.value=="offline";
            if(offline && !OfflineChinese.Supported(target))throw new Notice("当前版本不支持离线加载，可仅保存中文偏好。");
            if(isLanguage && !offline && r.value!="chinese" && r.value!="restore")return;
            if(isLanguage && StoreApp.Running()){
                if(new Provider(home).State()=="external")throw new Notice("配置由其他程序管理，请先确认启动通道。");
                Language.Queue(prefs,home,offline || r.value=="chinese",offline);
                Tip("已保存语言选择，下次从启动器打开 Codex 时应用。");
                await LaunchOrOffer(offline?"已选择简体中文。重启后将尝试离线加载内置中文。":"已保存语言选择。重启后会使用新的语言设置。");
                return;
            }
            if(r.action!="scan")StoreApp.RequireClosed();
            var expected=lastMarketScan;
            if(!isLanguage)lastMarketScan=null;
            string message=null;
            toolProgress=isLanguage?"正在保存语言设置…":r.action=="repair-catalog"?"正在核对官方插件目录…":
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
                        message=Language.Sync(target.CLI,home,relay,offline || r.value=="chinese",offline);
                        return null;
                    }
                    Action recheck=()=>{
                        Packages.RequireTrusted(target);
                        if(MarketState(target,home)!=expected)
                            throw new Notice("Codex 或市场配置已变化，请重新检测后确认。");
                        StoreApp.RequireClosed();
                    };
                    if(r.action=="repair"){
                        Markets.Repair(target.CLI,home,r.value,recheck);
                        message="已完成 Git 来源刷新，请查看新的检测结果。";
                    }
                    if(r.action=="repair-catalog"){
                        recheck();
                        if(!Markets.Scan(target.CLI,home).Any(m=>m.curated && m.repair))
                            throw new Notice("请核对官方插件目录后重新检测。");
                        var original=CuratedMarket.CurrentDirectoryId(home);
                        progress.Report("正在下载官方插件目录…");
                        var bytes=CuratedMarket.Download();
                        var saved=CuratedMarket.Install(home,bytes,()=>{
                            recheck();
                            return Markets.Registered(target.CLI,home);
                        },progress.Report,()=>{
                            recheck();
                            if(CuratedMarket.CurrentDirectoryId(home)!=original)
                                throw new Notice("下载期间市场目录已更换，已停止修复。请重新检测。");
                        });
                        message=saved?"已修复并验证，旧目录保留在 Codex 目录的 .tmp 文件夹。":"官方插件目录已就绪，请重新打开 Codex 查看。";
                    }
                    var state=MarketState(target,home);
                    var results=Markets.Scan(target.CLI,home);
                    if(MarketState(target,home)!=state)throw new Notice("检测期间配置有变化，请重新检测市场。");
                    lastMarketScan=state;
                    return results;
                });
                if(list!=null)Send("markets",list);
                if(isLanguage && Language.Queued(prefs,home)!=null)Language.Queue(prefs,home,null);
                if(message!=null)Tip(message);
            }finally{toolProgress="";}
        }
    }
}
