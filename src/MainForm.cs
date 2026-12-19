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
        public string value {get;set;}
    }
    internal sealed partial class MainForm : Form {
        readonly WebView2 view=new WebView2();
        readonly Preferences prefs=Preferences.Load();
        readonly System.Windows.Forms.Timer periodic=new System.Windows.Forms.Timer{Interval=1000*60*60*6};
        readonly System.Windows.Forms.Timer refresh=new System.Windows.Forms.Timer{Interval=90000};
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
        HistorySources.Summary historyFound;
        System.Collections.Generic.List<LocalConversation> historyChoices;
        Account account;
        CancellationTokenSource pairing;
        string latest="",code="",updateLabel="启动时检查 GitHub 正式版";
        bool initialized,busy,checking;
        string toolProgress="";
        string provider;
        bool hasSession {get{return File.Exists(IO.SessionFile);}}
        readonly Func<StoreApp> findRegistered;
        readonly Func<StoreApp> findPortable;
        internal MainForm():this(StoreApp.FindPackage,Packages.Managed){autoDiscovery=true;}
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
            periodic.Tick+=async (s,e)=>await Check(false);
            installWatch.Tick+=async (s,e)=>{if(!Ready && !busy && initialized && !IsDisposed)await InspectChange();};
            refresh.Tick+=async (s,e)=>{if(Ready && !busy && hasSession && prefs.mode=="relay" && WindowState!=FormWindowState.Minimized)await RefreshQuiet();};
            FormClosing+=(s,e)=>{
                if(historyTask!=null){historyTask.Cancel();Tip("正在安全停止对话同步，请稍后关闭。");e.Cancel=true;return;}
                if(toolProgress!=""){Tip("正在处理本机设置，请稍后关闭。");e.Cancel=true;return;}
                if(packageTask!=null){
                    if(packageProgress!=null && packageProgress.cancellable)packageTask.Cancel();
                    Tip("安装任务仍在进行，请稍后关闭。");e.Cancel=true;return;
                }
                if(officialLogin!=null){officialLogin.Cancel();Tip("正在取消登录，请稍后关闭。");e.Cancel=true;return;}
                if(pairing!=null)pairing.Cancel();
                installWatch.Stop();refresh.Stop();periodic.Stop();
            };
            FormClosed+=(s,e)=>{CloseSignIn();installWatch.Dispose();periodic.Dispose();refresh.Dispose();};
            Activated+=async(s,e)=>{
                if(initialized && !busy && !IsDisposed){
                    await InspectChange();
                    if(Ready && hasSession && prefs.mode=="relay" && DateTime.UtcNow-lastUpdate>TimeSpan.FromSeconds(8))await RefreshQuiet();
                }
            };
        }
        async void Open(object sender,EventArgs args){
            try {
                var env=await CoreWebView2Environment.CreateAsync(null,IO.Data("WebView"),null);
                await view.EnsureCoreWebView2Async(env);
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
                core.NavigateToString(IO.Utf8.GetString(Embedded.Read("ui")));
            }catch(Exception){
                if(MessageBox.Show("需要 Microsoft Edge WebView2 运行时。是否打开微软官方下载页面？","AI Whale",MessageBoxButtons.YesNo)==DialogResult.Yes)
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://developer.microsoft.com/microsoft-edge/webview2/"){UseShellExecute=true});
                Close();
            }
        }
        void Send(string type,object data){
            if(!initialized || IsDisposed || view.IsDisposed || view.CoreWebView2==null)return;
            view.CoreWebView2.PostWebMessageAsJson(IO.Serialize(new {type,data}));
        }
        void Tip(string text){Send("tip",text);}
        void Render(){
            Send("state",new {
                version=Ready?desktop.Version:null,portable=Updates.IsPortable,latest,updateLabel,checking,probing,probeIssue,
                msix=installed.Version,unpacked=unpacked.Version,channel=desktop.Channel,deploymentIssue,pendingPackage=Packages.HasPending,
                localVersion=localDesktop.Version,localName=localDesktop.PathName==null?null:Path.GetFileName(localDesktop.PathName),
                authTitle,packageProgress,verified=signedHome!=null && prefs.SelectedHome()==signedHome,
                busy,account=Ready?account:null,code,connected=Ready && hasSession,provider,mode=prefs.mode,dark=prefs.dark,
                defaultSummary=Ready && prefs.mode=="direct"?prefs.defaultSummary:null,
                historySync=prefs.historySync,historyProgress,historyFound,canUndoRelay=prefs.mode=="relay" && Provider.CanUndo,
                historyOriginals=prefs.importOriginals,customSource=!String.IsNullOrEmpty(prefs.historyFolder),
                syncProjects=prefs.syncProjects,
                history=Ready && historyOwner==prefs.ActiveHome()?historyResult:null,
                language=Ready?Language.Status(prefs.ActiveHome()):null,toolProgress,
                profiles=Ready && prefs.mode=="direct"?prefs.profiles:new System.Collections.Generic.List<Profile>(),selected=Ready?prefs.selected:""
            });
        }
        async Task Check(bool manual) {
            if(checking)return;
            checking=true;updateLabel="正在检查 GitHub 正式版…";Render();
            try {
                var r=await Task.Run(()=>Updates.Latest());
                latest=Updates.IsNewer(r,Build.Version)?r.tag_name:"";
                updateLabel=latest!=""?"发现新版 "+latest:Build.Version.Contains("-beta.")?"测试版 · 暂无更新的正式版":"当前已是最新正式版";
            }catch(Notice ex) { updateLabel=ex.Message; }
            finally { checking=false; Render(); if(manual)Tip(updateLabel); }
        }
        DateTime lastUpdate=DateTime.MinValue;
        async Task Fetch(){
            try {
                account=await Task.Run(()=>Net.Call<Account>("status",null,IO.ReadSession()));
                lastUpdate=DateTime.UtcNow;
            }catch(Notice ex){
                account=null;
                if(ex.Status==401)File.Delete(IO.SessionFile);
                throw;
            }
        }
        async Task RefreshQuiet(){
            if(busy || pairing!=null)return;
            busy=true;
            try{await Fetch();}catch(Notice ex){Tip(ex.Message);}catch(Exception){Tip("暂时无法刷新账户。");}
            finally{busy=false;Render();}
        }
    }
}
