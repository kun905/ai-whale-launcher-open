using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AIWhale {
    internal class Request {
        public string action {get;set;}
        public int serial {get;set;}
        public string value {get;set;}
        public string scope {get;set;}
    }
    internal sealed partial class MainForm : Form {
        readonly WebView2 view=new WebView2();
        readonly Preferences prefs=Preferences.Load();
        readonly System.Windows.Forms.Timer periodic=new System.Windows.Forms.Timer{Interval=1000*60*60*6};
        readonly System.Windows.Forms.Timer refresh=new System.Windows.Forms.Timer{Interval=10000};
        readonly System.Windows.Forms.Timer installWatch=new System.Windows.Forms.Timer{Interval=5500};
        StoreApp desktop=new StoreApp(),installed=new StoreApp(),unpacked=new StoreApp();
        StoreApp localDesktop=new StoreApp();
        readonly bool autoDiscovery;
        string deploymentIssue;
        string signedHome,authTitle="";
        PackageStep packageProgress;
        CancellationTokenSource officialLogin,packageTask;
        CancellationTokenSource historyTask;
        string historyProgress="",historyOwner="";
        HistoryResult historyResult;

        System.Collections.Generic.List<LocalConversation> historyChoices;
        CancellationTokenSource pairing;
        string latest="",code="",updateLabel="启动时检查 AI Whale 正式版";
        Updates.ProgressInfo launcherUpdate;
        CancellationTokenSource updateTask;
        bool initialized,busy,checking;
        string toolProgress="";
        string provider;
        bool hasSession {get{return File.Exists(IO.SessionFile) && !(usage.Unreadable && usage.Stamp==SessionStamp());}}
        readonly Func<StoreApp> findRegistered;
        readonly Func<StoreApp> findPortable;
        readonly bool diagnosticOnly;
        readonly bool previewOnly;
        internal MainForm(bool diagnostics,bool preview):this(diagnostics){
            previewOnly=preview;
            if(preview)Text="AI Whale · 项目路径预览";
        }
        internal MainForm(bool diagnostics=false):this(StoreApp.FindPackage,Packages.Managed){
            autoDiscovery=true;
            diagnosticOnly=diagnostics;
            if(diagnostics)Text="AI Whale · 只读检查";
        }
        internal MainForm(Func<StoreApp> registered,Func<StoreApp> portable){
            findRegistered=registered;
            findPortable=portable;
            Text=Build.Version.Contains("-beta.")?"AI Whale 启动器 · 测试版":"AI Whale 启动器";
            Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            SizeForDisplay();
            BackColor=prefs.dark?Color.FromArgb(25,25,24):Color.FromArgb(251,250,247);
            view.DefaultBackgroundColor=BackColor;
            view.Dock=DockStyle.Fill;
            Controls.Add(view);
            Shown+=Open;
            periodic.Tick+=async (s,e)=>{
                if(!diagnosticOpen && !previewOpen)await Task.WhenAll(Check(false),CheckCodex(false));
            };
            installWatch.Tick+=async (s,e)=>{if(Visible && !Ready && !busy && initialized && !IsDisposed && !previewOpen)await InspectChange();};
            refresh.Tick+=async (s,e)=>{
                if(Visible)await PollUsage(false);
                await PollVideo();
            };
            FormClosing+=(s,e)=>{
                if(e.CloseReason==CloseReason.WindowsShutDown)return;
                if(!exiting && TrayEnabled && e.CloseReason==CloseReason.UserClosing){
                    e.Cancel=true;
                    HideToTray();
                    return;
                }
                if(updateTask!=null){
                    if(launcherUpdate!=null && launcherUpdate.cancellable)updateTask.Cancel();
                    Tip("正在处理启动器更新，请稍候。");e.Cancel=true;return;
                }
                if(previewStop!=null){previewClosing=true;previewStop.Cancel();Tip("正在停止预览，完成后将退出。");e.Cancel=true;return;}
                if(diagnosticStop!=null){diagnosticStop.Cancel();Tip("正在停止检查，请稍后退出。");e.Cancel=true;return;}
                if(historyTask!=null){StopHistory();Tip("正在处理对话与配置，请稍后退出。");e.Cancel=true;return;}
                if(toolProgress!=""){Tip("正在处理本机设置，请稍后关闭。");e.Cancel=true;return;}
                if(packageTask!=null){
                    if(packageProgress!=null && packageProgress.cancellable)packageTask.Cancel();
                    Tip("安装任务仍在进行，请稍后关闭。");e.Cancel=true;return;
                }
                if(officialLogin!=null){officialLogin.Cancel();Tip("正在取消登录，请稍后关闭。");e.Cancel=true;return;}
                if(pairing!=null)pairing.Cancel();
                installWatch.Stop();refresh.Stop();periodic.Stop();
            };
            FormClosed+=(s,e)=>{codexUpdates.Reset();usage.Reset();CloseSignIn();installWatch.Dispose();periodic.Dispose();refresh.Dispose();};
            Activated+=async(s,e)=>{
                if(initialized && !diagnosticOnly && !diagnosticOpen && !previewOnly && !previewOpen && !busy && !IsDisposed){
                    await InspectChange();
                    await PollUsage(true);
                }
            };
        }
        async void Open(object sender,EventArgs args){
            try {
                var env=await CoreWebView2Environment.CreateAsync(null,IO.Data("WebView"),null);
                if(IsDisposed || Disposing)return;
                await view.EnsureCoreWebView2Async(env);
                if(IsDisposed || Disposing)return;
                var core=view.CoreWebView2;
                var settings=core.Settings;
                settings.AreDevToolsEnabled=false;
                settings.AreDefaultContextMenusEnabled=false;
                settings.AreDefaultScriptDialogsEnabled=false;
                settings.IsStatusBarEnabled=false;
                settings.IsZoomControlEnabled=false;
                settings.IsBuiltInErrorPageEnabled=false;
                settings.IsWebMessageEnabled=true;
                settings.AreHostObjectsAllowed=false;
                settings.IsPasswordAutosaveEnabled=false;
                settings.IsGeneralAutofillEnabled=false;
                core.NewWindowRequested+=(s,e)=>e.Handled=true;
                core.DownloadStarting+=(s,e)=>e.Cancel=true;
                core.PermissionRequested+=(s,e)=>e.State=CoreWebView2PermissionState.Deny;
                // NavigateToString navigates once to an encoded data: document,
                // then reports about:blank as the sender of its web messages.
                bool initialDocument=true;
                core.NavigationStarting+=(s,e)=>{
                    if(!initialDocument || e.IsUserInitiated || e.IsRedirected ||
                        !(e.Uri=="about:blank" || e.Uri.StartsWith("data:text/html",StringComparison.OrdinalIgnoreCase)))e.Cancel=true;
                    initialDocument=false;
                };
                core.FrameNavigationStarting+=(s,e)=>e.Cancel=true;
                core.WebMessageReceived+=Receive;
                // Paint the saved theme before the first state message arrives.
                var html=IO.Utf8.GetString(Embedded.Read("ui"));
                if(!prefs.dark)html=html.Replace("<html class=\"dark\"","<html class=\"light\" style=\"color-scheme:light\"")
                    .Replace("data-theme=\"dark\"","data-theme=\"light\"");
                core.NavigateToString(html);
            }catch(Exception){
                if(IsDisposed || Disposing)return;
                if(MessageBox.Show("需要 Microsoft Edge WebView2 运行时。是否打开微软官方下载页面？","AI Whale",MessageBoxButtons.YesNo)==DialogResult.Yes)
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://developer.microsoft.com/microsoft-edge/webview2/"){UseShellExecute=true});
                ExitLauncher();
            }
        }
        void Send(string type,object data){
            if(!initialized || IsDisposed || view.IsDisposed || view.CoreWebView2==null)return;
            view.CoreWebView2.PostWebMessageAsJson(IO.Serialize(new {type,data}));
        }
        void Tip(string text){Send("tip",text);}
        object locale,sharedView;
        void Render(){RenderState(null);}
        void RenderState(Request saved){
            if(IsDisposed || Disposing)return;
            bool showUsage=Ready && prefs.mode=="relay";
            if(showUsage)usage.Observe(SessionStamp(),DateTimeOffset.UtcNow);
            // A progress repaint must not compete for the files currently
            // being checked for exclusive access or expose a half-written route.
            if(activeSwitch==null || sharedView==null){
                locale=null;
                if(Ready)try{locale=Language.Status(SharedConfig.Home(false),prefs,desktop);}catch{}
                sharedView=SharedConfig.View(nativeReport);
            }
            Send("state",new {
                version=Ready?desktop.Version:null,portable=Updates.IsPortable,latest,updateLabel,checking,launcherUpdate,probing,probeIssue,
                programName=Ready?Path.GetFileName(desktop.PathName):null,
                installations=programs.View(),programChoiceRequired=programs.Required,
                msix=CodexUpdates.Managed(installed)?installed.Version:null,unpacked=unpacked.Version,
                channel=desktop.Channel,deploymentIssue,pendingPackage=Packages.HasPending,
                codexUpdate=codexUpdates.View(prefs),codexManaged=CodexUpdates.Managed(desktop),codexTarget,
                localVersion=localDesktop.Version,localName=localDesktop.PathName==null?null:Path.GetFileName(localDesktop.PathName),
                authTitle,packageProgress,verified=Verified,
                busy,account=showUsage?RelaySelection.View(account,usage.Ready):null,
                image=showUsage?ImageView():null,
                video=showUsage?VideoView():null,
                usage=showUsage?usage.View():null,
                // A confirmed change may rotate the scope. Attribute only this final
                // render to the previous selection, never a refresh or a failed write.
                choice=showUsage && usage.Ready && saved!=null?new {action=saved.action,source=saved.scope}:null,
                hasRecent=historyChoices!=null,
                code,connected=showUsage && hasSession,provider,mode=prefs.mode,dark=prefs.dark,reduceMotion=prefs.reduceMotion,manualUpdates=prefs.manualUpdates,
                identity=LaunchIdentity.View(identities,Ready && prefs.mode=="direct" && signedHome!=null,SelectedId,officialIssue),
                defaultSummary=Ready && prefs.mode=="direct" && signedHome!=null?identities.current:null,
                shared=sharedView,historyProgress,switching,history=Ready?historyResult:null,
                language=locale,toolProgress,
                profiles=Ready && prefs.mode=="direct"?identities.profiles:new System.Collections.Generic.List<Profile>(),
                selected=Ready?SelectedId:""
            });
        }
        async Task Check(bool manual) {
            if(checking || updateTask!=null)return;
            if(!manual && prefs.manualUpdates){
                if(latest=="")updateLabel="已关闭自动检查更新";
                return;
            }
            checking=true;updateLabel="正在检查 AI Whale 正式版…";Render();
            try {
                var r=await Task.Run(()=>Updates.Latest());
                latest=Updates.IsNewer(r,Build.Version)?r.tag_name:"";
                updateLabel=latest!=""?"发现新版 "+latest:Build.Version.Contains("-beta.")?"测试版 · 暂无更新的正式版":"当前已是最新正式版";
            }catch(Notice ex) { updateLabel=ex.Message; }
            finally { checking=false; Render(); if(manual)Tip(updateLabel); }
        }

    }
}
