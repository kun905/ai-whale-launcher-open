using System;
using System.Drawing;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AIWhale {
    // The desktop shell never receives an AI Whale password, website access
    // token or cookie. Credentials and explicit consent stay in a temporary
    // first-party view. The native client only exchanges its own device secret.
    internal static class SignInSite {
        internal static string Link(Pair pair){
            if(pair==null || pair.expires_in<=0 || pair.expires_in>300 ||
                !Regex.IsMatch(pair.secret??"",@"\A[0-9a-f]{64}\z") ||
                !Regex.IsMatch(pair.ticket??"",@"\A[0-9a-f]{64}\.[0-9]{10}\.[a-zA-Z0-9_-]{43}\z") ||
                !pair.ticket.StartsWith(IO.Hash(IO.Utf8.GetBytes(pair.secret))+".",StringComparison.Ordinal))
                throw new Notice("设备授权信息无效，请重新登录。");
            var digest=IO.Hash(IO.Utf8.GetBytes(pair.ticket)).Substring(0,8).ToUpperInvariant();
            if(pair.code!=digest.Insert(4,"-"))throw new Notice("配对码校验未通过，请重新登录。");
            return Net.Site+"/launcher?ticket="+pair.ticket;
        }
        internal static bool Allowed(string url,string embeddedLink){
            if(String.IsNullOrEmpty(url) || String.IsNullOrEmpty(embeddedLink) || url.Length>1024)return false;
            if(url==embeddedLink)return true;
            const string login=Net.Site+"/login?redirect=";
            return url.StartsWith(login,StringComparison.Ordinal) &&
                Uri.UnescapeDataString(url.Substring(login.Length))==embeddedLink.Substring(Net.Site.Length);
        }
        internal static void Configure(CoreWebView2 core,bool dark){
            if(!core.Profile.IsInPrivateModeEnabled)throw new Notice("私密登录窗口不可用，请使用系统浏览器。");
            core.Profile.PreferredColorScheme=dark?CoreWebView2PreferredColorScheme.Dark:CoreWebView2PreferredColorScheme.Light;
            var s=core.Settings;
            s.IsWebMessageEnabled=false;
            s.AreHostObjectsAllowed=false;
            s.AreDevToolsEnabled=false;
            s.AreDefaultContextMenusEnabled=false;
            s.AreDefaultScriptDialogsEnabled=false;
            s.AreBrowserAcceleratorKeysEnabled=false;
            s.IsBuiltInErrorPageEnabled=false;
            s.IsPasswordAutosaveEnabled=false;
            s.IsGeneralAutofillEnabled=false;
            s.IsZoomControlEnabled=false;
            s.IsStatusBarEnabled=false;
            core.NewWindowRequested+=(sender,e)=>e.Handled=true;
            core.DownloadStarting+=(sender,e)=>e.Cancel=true;
            core.PermissionRequested+=(sender,e)=>e.State=CoreWebView2PermissionState.Deny;
            core.LaunchingExternalUriScheme+=(sender,e)=>e.Cancel=true;
            core.ServerCertificateErrorDetected+=(sender,e)=>e.Action=CoreWebView2ServerCertificateErrorAction.Cancel;
            // Embedded verification widgets are served over HTTPS by the site.
            core.FrameNavigationStarting+=(sender,e)=>{
                if(e.Uri!="about:blank" && !e.Uri.StartsWith("https://",StringComparison.OrdinalIgnoreCase))e.Cancel=true;
            };
        }
    }

    internal sealed partial class MainForm {
        string pairLink="";
        Panel signInPanel;
        WebView2 signInView;
        Button HeaderButton(string title,int width,EventHandler click){
            var button=new Button{Text=title,FlatStyle=FlatStyle.Flat,Dock=DockStyle.Right,
                Width=(int)(width*displayScale),Cursor=Cursors.Hand,UseVisualStyleBackColor=false};
            button.FlatAppearance.BorderSize=0;
            button.Click+=click;
            return button;
        }
        void CloseSignIn(){
            var panel=signInPanel;
            signInPanel=null;signInView=null;
            if(panel!=null && !panel.IsDisposed){
                Controls.Remove(panel);
                panel.Dispose();
            }
            if(!IsDisposed && !Disposing && !view.IsDisposed)view.Visible=true;
        }
        void OpenPairBrowser(){
            if(pairing==null || pairing.IsCancellationRequested || pairLink=="")return;
            StoreApp.OpenURL(pairLink);
            CloseSignIn();
            Render();
        }
        void SignInFailed(WebView2 current){
            if(IsDisposed || signInView!=current)return;
            BeginInvoke(new Action(()=>{
                if(signInView!=current || IsDisposed)return;
                CloseSignIn();
                Tip("登录页暂时不可用，可在本窗口重试或使用系统浏览器，配对码仍然有效。");
            }));
        }
        async Task OpenSignIn(){
            if(pairing==null || pairing.IsCancellationRequested || pairLink=="" || signInPanel!=null || IsDisposed)return;
            string target=pairLink+"&desktop=1";
            Color paper=prefs.dark?Color.FromArgb(25,25,24):Color.FromArgb(251,250,247);
            var panel=new Panel{Dock=DockStyle.Fill,BackColor=paper,ForeColor=prefs.dark?Color.WhiteSmoke:Color.FromArgb(32,31,29),
                Font=new Font("Microsoft YaHei UI",9f)};
            signInPanel=panel;
            var top=new Panel{Dock=DockStyle.Top,Height=(int)(56*displayScale),Padding=new Padding((int)(14*displayScale),0,(int)(6*displayScale),0)};
            var status=new Label{Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,
                Text="sub.aigcwhale.top\n本机配对码  "+code,AutoEllipsis=true};
            var cancel=HeaderButton("取消",52,(s,e)=>{if(pairing!=null)pairing.Cancel();CloseSignIn();});
            var fallback=HeaderButton("浏览器登录 ↗",100,(s,e)=>{
                try{OpenPairBrowser();}catch{CloseSignIn();Tip("无法打开浏览器，请重试。");}
            });
            top.Controls.Add(status);top.Controls.Add(fallback);top.Controls.Add(cancel);
            var current=new WebView2{Dock=DockStyle.Fill,DefaultBackgroundColor=paper,AllowExternalDrop=false};
            signInView=current;
            panel.Controls.Add(current);panel.Controls.Add(top);
            Controls.Add(panel);panel.BringToFront();view.Visible=false;
            try {
                var env=await CoreWebView2Environment.CreateAsync(null,IO.Data("SignIn"),null);
                if(signInView!=current)return;
                var options=env.CreateCoreWebView2ControllerOptions();
                options.ProfileName="AIWhaleLogin";
                options.IsInPrivateModeEnabled=true;
                await current.EnsureCoreWebView2Async(env,options);
                if(signInView!=current)return;
                var core=current.CoreWebView2;
                SignInSite.Configure(core,prefs.dark);
                core.NavigationStarting+=(s,e)=>{
                    if(!SignInSite.Allowed(e.Uri,target)){e.Cancel=true;SignInFailed(current);}
                };
                core.NavigationCompleted+=(s,e)=>{
                    if(!e.IsSuccess && e.WebErrorStatus!=CoreWebView2WebErrorStatus.OperationCanceled)SignInFailed(current);
                };
                core.SourceChanged+=(s,e)=>{
                    if(signInView!=current)return;
                    if(!SignInSite.Allowed(core.Source,target))SignInFailed(current);
                };
                core.ProcessFailed+=(s,e)=>SignInFailed(current);
                core.Navigate(target);
                current.Focus();
            }catch{SignInFailed(current);}
        }
        async Task Login(bool browser){
            if(pairing!=null || hasSession)return;
            var previous=usage.Unreadable?usage.Stamp:null;
            if(previous==null)usage.Reset();
            using(var cancel=new CancellationTokenSource()){
                pairing=cancel;
                try{
                    var pair=await Task.Run(()=>Net.Call<Pair>("start",null));
                    cancel.Token.ThrowIfCancellationRequested();
                    pairLink=SignInSite.Link(pair);
                    code=pair.code;Render();
                    var elapsed=System.Diagnostics.Stopwatch.StartNew();
                    if(browser)OpenPairBrowser();
                    else await OpenSignIn();
                    while(elapsed.Elapsed.TotalSeconds<pair.expires_in) {
                        await Task.Delay(3000,cancel.Token);
                        Exchange result=null;
                        try{result=await Task.Run(()=>Net.Call<Exchange>("exchange",new {secret=pair.secret}));}
                        catch(Notice ex){
                            if(ex.Status!=429 && ex.Status!=0)throw;
                        }
                        if(result==null){await Task.Delay(4500,cancel.Token);continue;}
                        if(result.pending)continue;
                        if(cancel.IsCancellationRequested){
                            try{await Task.Run(()=>Net.Call<object>("logout",null,result.session));}catch(Exception){}
                            return;
                        }
                        if(hasSession || previous!=SessionStamp())throw ChangedSession();
                        ImageMcp.Disarm();
                        IO.SaveSession(result.session);
                        usage.Reset(SessionStamp());
                        CloseSignIn();code="";pairLink="";
                        await Fetch();
                        Tip("已登录，请选择这台电脑使用的 GPT 分组。");
                        return;
                    }
                    Tip("配对码已过期，请重新登录。");
                }catch(OperationCanceledException){Tip("已取消本次登录。");}
                finally {CloseSignIn();code="";pairLink="";pairing=null;Render();}
            }
        }
    }
}
