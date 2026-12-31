using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Security.Cryptography;
using System.Drawing;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Web.WebView2.Core;

namespace AIWhale {
    internal static partial class Suite {
        static readonly TestScratch Scratch=new TestScratch();
        static int total;
        static void Test(bool flag,string name) {
            if(!flag)throw new Exception("FAILED: "+name);
            Console.WriteLine("PASS "+name);
            total++;
        }
        static bool Denied(Action x) { try{x();return false;}catch(Notice){return true;}catch(CryptographicException){return true;} }
        static bool Newer(string tag) {return Updates.IsNewer(new Updates.Release{tag_name=tag},"0.1.0");}
        static void Config(){
            string[] texts={"","# hello\n","model = \"gpt-5\"\r\n# 测试\r\n[features]\r\n", "\uFEFF# first\nmodel_provider = \"openai\"  # mine\n[projects.'x']\ntrust_level='trusted'\n","model_provider='openai'"};
            foreach(string text in texts){
                string shared=Provider.EnableShared(text);
                Test(Provider.SharedPlain(shared)==text && Provider.EnableShared(shared)==shared,"shared reversible and idempotent "+text.Length);
                string enabled=Provider.Enable(text);
                Test(Provider.Restore(enabled)==text,"round trip "+text.Length);
                Test(Provider.Enable(enabled)==enabled,"idempotent "+text.Length);
                Test(!enabled.Contains("bearer_token") && !enabled.Contains("awdev_"),"no inline token");
            }
            string route=Provider.EnableShared("model='abc'\n");
            Test(Denied(()=>Provider.SharedPlain(route.Replace(Net.Site,"https://example.test"))),"protect modified shared service");
            Test(Denied(()=>Provider.EnableShared("model_provider='other'")),"protect prior non-default route");
            Test(Denied(()=>Provider.EnableShared("sqlite_home='elsewhere'")),"protect separate databases");
            string s=Provider.Enable("model='abc'\n");
            Test(Provider.Restore(s.Replace("model='abc'","model='new'"))=="model='new'\n","user edit persists");
            Test(Denied(()=>Provider.Restore(s.Replace("responses","other"))),"stop on owned edit");
            Test(Denied(()=>Provider.Enable("model_provider='other'")),"protect third party");
            Test(Denied(()=>Provider.Enable("openai_base_url='https://example.test'")),"protect custom URL");
            Test(Denied(()=>Provider.Enable("[bad")),"refuse invalid TOML");
            var cfg=new Provider(IO.Data("home"));
            cfg.Set(true);
            Test(cfg.State()=="relay" && File.Exists(Provider.HelperPath),"atomic save & embedded helper");
            var proc=new ProcessStartInfo(Provider.HelperPath,"provider-token"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true};
            // The helper has no credentials in this isolated build. Only test
            // argument rejection here, never ask for a production model token.
            proc.Arguments="invalid";
            using(var process=Process.Start(proc)){
                Test(process.WaitForExit(5000)&&process.ExitCode==2&&process.StandardOutput.ReadToEnd()=="","helper rejects unknown args");
            }
            cfg.Set(false);
            Test(cfg.State()=="direct" && cfg.Read().Length==0,"atomic restore");
            var prefs=Preferences.Load();
            prefs.Add(prefs.Prepare("工作"));prefs.Add(prefs.Prepare("个人"));
            string previous=prefs.SelectedHome();
            prefs.Remove(prefs.selected);prefs.selected=prefs.profiles[0].id;prefs.Save();
            Test(Preferences.Load().SelectedHome()!=previous,"separate profile homes");
            Test(!prefs.manualUpdates && !prefs.reduceMotion,"default updates and motion remain enabled");
            prefs.manualUpdates=true;prefs.reduceMotion=true;prefs.Save();
            var restoredPrefs=Preferences.Load();
            Test(restoredPrefs.manualUpdates && restoredPrefs.reduceMotion,"launcher home preferences persist");
            prefs.manualUpdates=false;prefs.reduceMotion=false;prefs.Save();
            Test(HistorySync.RecentProject(@"C:\Users\test\示例项目\")=="示例项目" &&
                 HistorySync.RecentProject("/demo/parent/project")=="project","only final project label reaches the list");
            Test(HistorySync.RecentProject(null)=="" && HistorySync.RecentProject(@"D:\")=="" &&
                 HistorySync.RecentProject("../..")=="" && HistorySync.RecentProject("a/b\u202ec")=="b c",
                 "recent project labels omit roots, parent traversal and control characters");
            string dummy="awdev_"+new string('a',64);
            IO.SaveSession(dummy);
            Test(IO.ReadSession()==dummy && !Encoding.ASCII.GetString(File.ReadAllBytes(IO.SessionFile)).Contains(dummy),"user protected device session");
            File.Delete(IO.SessionFile);
        }
        static void Versions(){
            Test(Updates.IsNewer(new Updates.Release{tag_name="v0.1.3"},"0.1.3-beta.3") &&
                !Updates.IsNewer(new Updates.Release{tag_name="v0.1.2"},"0.1.3-beta.3") &&
                !Updates.IsNewer(new Updates.Release{tag_name="v0.1.3-beta.3",prerelease=true},"0.1.2"),"beta will see final release, stable ignores beta");
            Test(Newer("v0.1.1") && Newer("v0.10.0") && Newer("v1.0.0"),"new releases");
            Test(!Newer("v0.0.9") && !Newer("v0.1.0") && !Newer("v0.1.0-beta") && !Newer("v1.2.3/a"),"reject invalid, same and older");
            Test(!Updates.IsNewer(new Updates.Release{tag_name="v9.0.0",draft=true},"0.1.0") && !Updates.IsNewer(new Updates.Release{tag_name="v9.0.0",prerelease=true},"0.1.0"),"exclude previews");
            Test(Denied(()=>Updates.VerifyManifest(new byte[]{1},new byte[384],"v0.2.0")),"reject bad signature");
            Test(Denied(()=>Updates.SaveVerified("v0.2.0",false,new byte[]{2},new Updates.Manifest{tag="v0.2.0",setup="bad"})),"reject modified installer");
        }
        static void Isolation(){
            string original=Provider.DefaultHome();
            Directory.CreateDirectory(original);
            var prefs=new Preferences();
            string official=prefs.ActiveHome();
            prefs.mode="relay";
            string relay=prefs.ActiveHome();
            Test(original!=official && original!=relay && official!=relay,"never launch using original provider home");
            foreach(var toml in new[]{"model_provider='other'\n[model_providers.other]\nbase_url='https://example.test'\n","openai_base_url='https://example.test'","invalid = ["}){
                string file=Path.Combine(original,"config.toml");
                File.WriteAllText(file,toml);
                Test(Provider.LegacyState()=="external","legacy custom provider detected");
                Provider.PrepareHome(official,false);
                Provider.PrepareHome(relay,true);
                Test(new Provider(relay).State()=="relay" && new Provider(official).State()=="direct" && File.ReadAllText(file)==toml,"custom configuration preserved on both routes");
            }
            var d=new StoreApp{PathName="placeholder.exe"};
            string originalDb=Environment.GetEnvironmentVariable("CODEX_SQLITE_HOME");
            Environment.SetEnvironmentVariable("CODEX_SQLITE_HOME",original);
            var info=d.LaunchInfo(relay);
            Environment.SetEnvironmentVariable("CODEX_SQLITE_HOME",originalDb);
            Test(info.EnvironmentVariables["CODEX_SQLITE_HOME"]==null && !info.Arguments.Contains("codex://"),"normal launch uses isolated native index and no deep link");
            Test(info.EnvironmentVariables["CODEX_HOME"]==relay && info.Arguments.Contains(relay) && info.EnvironmentVariables["OPENAI_API_KEY"]==null,"route isolated from inherited account and browser profile");
            var next=prefs.Prepare("");
            Test(!prefs.profiles.Any() && next.title=="账号 1","pending authorization is not recorded");
            Test(Official.SignedIn(0,"Logged in using ChatGPT") && !Official.SignedIn(1,"Logged in using ChatGPT") && !Official.SignedIn(0,"Logged in using an API key"),"official login requires confirmed ChatGPT");
            Test(Denied(()=>Packages.SafeTarget(IO.Root,"app/../fake.exe")) && Denied(()=>Packages.SafeTarget(IO.Root,"app/CON")),"invalid package paths refused");
            Test(Packages.LogicalName("app/node_modules/%40oai/with%20spaces")==@"app\node_modules\@oai\with spaces","MSIX names decoded to logical Windows names");
            Test(new[]{"%2e%2e","a%2fb","a%5cb","%00","%ZZ","C%3a"}.All(x=>Denied(()=>Packages.SafeTarget(IO.Root,"app/"+x+"/file"))),"invalid encoded names refused");
            var deep=Packages.SafeTarget(IO.Root,"app/"+new String('a',119)+"/"+new String('b',115)+"/check.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(deep));
            File.WriteAllText(deep,"qa");
            Test(deep.Length>260 && File.ReadAllText(deep)=="qa","long MSIX path can be written and read");
            File.Delete(deep);
            Directory.Delete(Path.GetDirectoryName(deep));
            Test(Packages.Numeric("26.10.1.0")>Packages.Numeric("26.9.2.0") && Denied(()=>Packages.Numeric("v1.2")),"numeric versions");
            Test(Group.IsTier(3) && Group.IsTier(6) && Group.IsTier(25) && !Group.IsTier(14),"only approved groups");
            Test(Denied(()=>Packages.Identity(IO.Utf8.GetBytes("<Package><Identity Name='other'/></Package>"))),"reject incorrect MSIX identity");
        }
        // Exercise the real process boundary with a disposable CLI substitute.
        static int SimulatedLogin(string[] args){
            string dir=Environment.GetEnvironmentVariable("CODEX_HOME");
            if(String.IsNullOrEmpty(dir) || !dir.StartsWith(Path.Combine(Path.GetTempPath(),"whale-qa-"),StringComparison.OrdinalIgnoreCase) || !Directory.Exists(dir))return 3;
            var marker=Path.Combine(dir,"simulated");
            if(args.Length==1){
                if(File.Exists(Path.Combine(dir,"waiting")))Thread.Sleep(30000);
                if(File.Exists(Path.Combine(dir,"fail")))return 2;
                File.WriteAllText(marker,"");
                return 0;
            }
            if(args[1]!="status" || !File.Exists(marker))return 1;
            Console.Error.WriteLine(File.Exists(Path.Combine(dir,"other"))?"Logged in using an API key":"Logged in using ChatGPT");
            return 0;
        }
        static int SimulatedAccount(){
            var home=Environment.GetEnvironmentVariable("CODEX_HOME");
            if(String.IsNullOrEmpty(home) || !home.StartsWith(Path.Combine(Path.GetTempPath(),"whale-qa-"),StringComparison.OrdinalIgnoreCase))return 4;
            if(File.Exists(Path.Combine(home,"shared-auth.case")))return SimulatedSharedAccount(home);
            string request;
            while((request=Console.ReadLine())!=null){
                var data=IO.Parse<System.Collections.Generic.Dictionary<string,object>>(request);
                string method=(string)data["method"];
                if(method=="initialized")continue;
                if(method=="initialize"){
                    var own=File.Exists(Path.Combine(home,"wrong-home"))?Path.GetDirectoryName(home):home;
                    Console.WriteLine(IO.Serialize(new {id=data["id"], result=new {codexHome=own}}));
                    continue;
                }
                if(method!="account/read" || !request.Contains("\"refreshToken\":false"))return 5;
                var team=File.Exists(Path.Combine(home,"team"));
                var account=new {type="chatgpt",email=team?"workaccount@example.net":"homeuser@example.org",
                                 planType=team?"business":"plus",workspaceName=team?"Studio":null};
                Console.WriteLine(IO.Serialize(new {method="status",@params=new {}}));
                Console.WriteLine(IO.Serialize(new {id=data["id"], result=new {account}}));
            }
            return 0;
        }
        static void BrowserLogin(){
            string stub=Application.ExecutablePath;
            var cancel=CancellationToken.None;
            var prefs=new Preferences();
            string fresh=prefs.SelectedHome();
            var added=prefs.Prepare("");
            string second=Preferences.ProfileHome(added.id);
            Official.Login(stub,second,cancel);
            prefs.Add(added);
            Test(Preferences.Load().SelectedHome()==second && Official.Status(stub,second,cancel) && !Official.Status(stub,fresh,cancel),"browser completion remembered only under selected account");
            Directory.CreateDirectory(fresh);
            File.WriteAllText(Path.Combine(second,"team"),"");
            var studio=Official.Describe(stub,second,cancel);
            var personal=Official.Describe(stub,fresh,cancel);
            Test(studio!=null && studio.workspace=="Studio" && studio.plan=="Business" && studio.email=="wo****nt@example.net" &&
                 personal!=null && personal.plan=="Plus" && personal.email=="ho****er@example.org","profile metadata via isolated read-only RPC with notifications");
            File.WriteAllText(Path.Combine(fresh,"wrong-home"),"");
            Test(Official.Describe(stub,fresh,cancel)==null,"ignore identity from another home");
            File.WriteAllText(Path.Combine(fresh,"fail"),"");
            Test(Denied(()=>Official.Login(stub,fresh,cancel)) && !Official.Status(stub,fresh,cancel),"unsuccessful browser authorization");
            File.WriteAllText(Path.Combine(fresh,"waiting"),"");
            using(var stop=new CancellationTokenSource(400)){
                bool cancelled=false;
                try{Official.Login(stub,fresh,stop.Token);}catch(OperationCanceledException){cancelled=true;}
                Test(cancelled && !Official.Status(stub,fresh,cancel),"cancel pending login without replacing existing account");
            }
            Test(Denied(()=>Official.Login(stub,fresh,cancel,1)) && Official.Status(stub,second,cancel),"timeout leaves other account available");
            File.WriteAllText(Path.Combine(second,"other"),"");
            Test(Denied(()=>Official.Login(stub,second,cancel)),"CLI success without ChatGPT status not accepted");
        }
        static void SetupAndSignIn(){
            var local=new StoreApp{Version="26.10.2.0"};
            var portable=new StoreApp{Version="26.10.1.0",Portable=true};
            var none=new StoreApp();
            Test(MainForm.Pick(local,portable,"portable")==portable && MainForm.Pick(local,portable,"msix")==local,"preferred channel");
            Test(MainForm.Pick(none,portable,"msix")==portable && MainForm.Pick(local,none,"portable")==local,"only available channel");
            Test(none.Stamp()=="" && Denied(()=>none.CheckReady()) && Denied(()=>local.CheckReady()),"no access to dashboard with missing files");
            var partial=IO.Data("partial");
            Directory.CreateDirectory(partial);
            local.PathName=Path.Combine(partial,"Desktop.exe");
            local.CLI=Path.Combine(partial,"cli.exe");
            File.WriteAllText(local.PathName,"test");File.WriteAllText(local.CLI,"test");
            Test(local.Stamp()=="" && Denied(()=>local.CheckReady()),"partial payload not accepted");
            File.WriteAllText(Path.Combine(partial,"app.asar"),"test");
            var old=local.Stamp();
            File.AppendAllText(local.PathName,"changed");
            Test(old!="" && local.Stamp()!=old,"changed package invalidates health check");
            Test(new PackageStep("prepare","test").percent==null && new PackageStep("download","test",true,1,4).percent==25 &&
                new PackageStep("extract","test",true,5,4).percent==100 && !new PackageStep("check","test",false).cancellable,"indeterminate and byte progress");
            foreach(var w in new[]{new Size(1280,672),new Size(1920,1040),new Size(1024,717),new Size(800,560)})
                foreach(float scale in new[]{1f,1.25f,1.5f,2f}){
                    var frame=new Size(18,46);
                    var fit=MainForm.WindowFit(w,frame,scale,false);
                    var min=MainForm.WindowFit(w,frame,scale,true);
                    if(fit.Width+frame.Width>w.Width || fit.Height+frame.Height>w.Height || min.Width>fit.Width || min.Height>fit.Height)
                        throw new Exception("screen constraint");
                }
            Test(MainForm.WindowFit(new Size(1366,725),new Size(18,46),1.25f,false).Width>=748*1.25f,"short laptop uses wide view");
            var pair=new Pair{secret=new String('b',64),expires_in=300};
            pair.ticket=IO.Hash(IO.Utf8.GetBytes(pair.secret))+".1893456000."+new String('x',43);
            pair.code=IO.Hash(IO.Utf8.GetBytes(pair.ticket)).Substring(0,8).ToUpperInvariant().Insert(4,"-");
            var link=SignInSite.Link(pair)+"&desktop=1";
            var login=Net.Site+"/login?redirect="+Uri.EscapeDataString(link.Substring(Net.Site.Length));
            Test(SignInSite.Allowed(link,link) && SignInSite.Allowed(login,link) && !link.Contains(pair.secret),"exact approval and login route, secret stays out of web view");
            Test(new[]{Net.Site,link+"#fragment",login+"&next=/admin",login.Replace("https:","http:"),login.Replace(".top/",".top.example.invalid/"),
                "file:///x",Net.Site+"/login?redirect=https://example.invalid/",link.Replace("desktop=1","desktop=0")}.All(v=>!SignInSite.Allowed(v,link)),"other origins and redirects rejected");
            Test(StoreApp.AllowedURL(Net.Site+"/register") && StoreApp.AllowedURL(Net.Site+"/forgot-password") &&
                StoreApp.AllowedURL(SignInSite.Link(pair)) && !StoreApp.AllowedURL(link) &&
                new[]{SignInSite.Register+"?redirect=/admin",SignInSite.ForgotPassword+"?ticket=test",
                    "https://sub.aigcwhale.top.example.invalid/register","http://sub.aigcwhale.top/forgot-password"}
                    .All(url=>!StoreApp.AllowedURL(url)) &&
                !SignInSite.Allowed(SignInSite.Register,link) && !SignInSite.Allowed(SignInSite.ForgotPassword,link),
                "account help opens only fixed public pages outside the private pairing view");
            pair.code="FFFF-XXXX";
            Test(Denied(()=>SignInSite.Link(pair)),"incorrect confirmation code rejected");
            pair.ticket+="&extra=1";
            Test(Denied(()=>SignInSite.Link(pair)),"malformed pairing ticket rejected");
        }
        // Emulate an empty machine without uninstalling the operator's Codex.
        // The last transition uses the genuine registered installation and CLI.
        static void FirstRunWindow(){
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            System.Net.ServicePointManager.SecurityProtocol=System.Net.SecurityProtocolType.Tls12;
            int step=0;
            using(var host=new MainForm(
                ()=>step==2?StoreApp.FindPackage():step==1?new StoreApp{Version="26.1.0.0",PathName="missing",CLI="missing"}:new StoreApp(),
                ()=>new StoreApp())){
                host.ShowInTaskbar=false;host.StartPosition=FormStartPosition.Manual;host.Location=new Point(-8000,-8000);
                var view=(WebView2)host.Controls[0];
                host.Shown+=async(s,e)=>{
                    try{
                        for(int i=0;i<95;i++){
                            await Task.Delay(250);
                            if(view.CoreWebView2==null)continue;
                            string js=@"(() => {const f=id=>document.getElementById('wl-'+id)
                                if(!f('app'))return 'wait'
                                if(!f('main').hidden)return !f('installer').hidden || f('primary').disabled ? 'wait' : 'ready'
                                if(f('program-list').offsetWidth && f('program-list').querySelector('.wl-program-row[data-status=invalid]') &&
                                   f('show-downloads').offsetWidth && !f('detect').disabled)return 'invalid'
                                if(!f('version').textContent.includes('尚未安装') || !f('close-installer').hidden ||
                                    f('install-options').hidden || f('detect').disabled || !f('start-install').offsetWidth)return 'wait'
                                return f('install-title').textContent})()";
                            string status=await view.CoreWebView2.ExecuteScriptAsync(js);
                            if(status=="\"wait\"")continue;
                            if(step==0){
                                Test(status=="\"连接或安装 Codex\"","first run can locate or install a desktop");
                                step=1;
                                await view.CoreWebView2.ExecuteScriptAsync("document.getElementById('wl-detect').click()");
                            }else if(step==1){
                                if(status=="\"连接或安装 Codex\"")continue;
                                Test(status=="\"invalid\"","incomplete install is explained on setup screen");
                                step=2;
                            }else if(status=="\"ready\""){
                                await CodexWindowChecks(host,view.CoreWebView2);
                                step=3;break;
                            }
                        }
                    }catch(Exception err){Console.WriteLine("First run QA "+err.GetType().Name);}
                    finally{host.Close();}
                };
                Application.Run(host);
                Test(step==3,"only a working installation automatically unlocks the dashboard");
            }
        }
        // Open only the anonymous login form. Do not submit credentials or
        // authorize this device. No live ticket, user input or URL is logged.
        static void AnonymousWindow(){
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            System.Net.ServicePointManager.SecurityProtocol=System.Net.SecurityProtocolType.Tls12;
            // Exercise the same native buttons without opening a real browser.
            var destinations=new System.Collections.Generic.List<string>();
            using(var actions=SignInSite.AccountLinks(1f,false,destinations.Add)){
                ((Button)actions.Controls["register"]).PerformClick();
                ((Button)actions.Controls["forgot-password"]).PerformClick();
            }
            Test(destinations.SequenceEqual(new[]{Net.Site+"/register",Net.Site+"/forgot-password"}),
                "register and forgot-password buttons dispatch the expected public URLs");
            var prefs=Preferences.Load();prefs.mode="relay";prefs.Save();
            using(var host=new MainForm()){
                host.ShowInTaskbar=false;
                host.StartPosition=FormStartPosition.Manual;
                host.Location=new Point(-8000,-8000);
                var shell=(WebView2)host.Controls[0];
                bool passed=false;
                host.Shown+=async(s,e)=>{
                    try{
                        for(int i=0;i<65;i++){
                            await Task.Delay(300);
                            if(shell.CoreWebView2!=null && await shell.CoreWebView2.ExecuteScriptAsync(
                                "(() => {const go=document.querySelector('#wl-window-login');if(!go || go.disabled || go.offsetWidth===0 || go.textContent!=='在此窗口登录' || document.getElementById('wl-launch-label').textContent!=='使用浏览器登录')return false;go.click();return true})()")=="true")break;
                        }
                        for(int i=0;i<90;i++){
                            await Task.Delay(350);
                            var panel=host.Controls.OfType<Panel>().FirstOrDefault();
                            var login=panel==null?null:panel.Controls.OfType<WebView2>().FirstOrDefault();
                            if(login==null || login.CoreWebView2==null)continue;
                            var core=login.CoreWebView2;
                            if(!core.Source.StartsWith(Net.Site+"/login?redirect=",StringComparison.Ordinal))continue;
                            if(await core.ExecuteScriptAsync("!!(document.querySelector('.launcher-connect input[type=email]') && document.querySelector('.launcher-connect input[type=password]'))")!="true")continue;
                            Test(!shell.Visible && core.Profile.IsInPrivateModeEnabled && !core.Settings.IsWebMessageEnabled &&
                                !core.Settings.AreHostObjectsAllowed && !core.Settings.IsPasswordAutosaveEnabled && !core.Settings.IsGeneralAutofillEnabled,
                                "isolated first-party private window, no native bridge or password storage");
                            Test(await core.ExecuteScriptAsync("document.documentElement.scrollHeight<=innerHeight+1 && document.documentElement.scrollWidth<=innerWidth+1")=="true","live login fits native viewport");
                            Test(await core.ExecuteScriptAsync("matchMedia('(prefers-color-scheme: dark)').matches")==(prefs.dark?"true":"false"),
                                "private login form and account actions share launcher theme");
                            var links=panel.Controls.OfType<TableLayoutPanel>().Single();
                            Test(links.Visible && links.Top>=login.Bottom && links.Bottom<=panel.ClientSize.Height &&
                                links.Controls.OfType<Button>().All(b=>b.Visible && b.Enabled && b.Left>=0 && b.Right<=links.Width) &&
                                links.Controls.ContainsKey("register") && links.Controls.ContainsKey("forgot-password"),
                                "registration and password reset visible below sign-in");
                            var header=panel.Controls.OfType<Panel>().Single(b=>b.Dock==DockStyle.Top);
                            var original=host.Size;
                            host.Size=host.MinimumSize;
                            Test(login.Top>=header.Bottom && login.Height>0 && login.Width==panel.ClientSize.Width &&
                                links.Top==login.Bottom && links.Bottom<=panel.ClientSize.Height &&
                                links.Controls.OfType<Button>().All(b=>b.Left>=0 && b.Right<=links.Width && b.Bottom<=links.Height),
                                "links stay below the login form at minimum window size");
                            host.Size=original;
                            var button=header.Controls.OfType<Button>().Single(b=>b.Text=="取消");
                            button.PerformClick();
                            for(int j=0;j<25;j++){
                                await Task.Delay(200);
                                if(shell.Visible && !host.Controls.OfType<Panel>().Any() && !File.Exists(IO.SessionFile) &&
                                    await shell.CoreWebView2.ExecuteScriptAsync("!document.querySelector('#wl-primary').disabled && document.querySelector('#wl-code').hidden")=="true"){
                                    passed=true;break;
                                }
                            }
                            break;
                        }
                    }catch(Exception err){Console.WriteLine("Login QA "+err.GetType().Name);}
                    finally{host.Close();}
                };
                Application.Run(host);
                Test(passed,"live AI Whale login and cancellation leaves no device session");
            }
        }
        static void AccountDetails(){
            var summary=OfficialSummary.From("person1234@example.com","plus","Studio");
            Test(summary.plan=="Plus" && summary.email=="pe****34@example.com" && summary.workspace=="Studio","Codex++ account details and masking");
            Test(OfficialSummary.MaskEmail("six@example.com")=="s***@example.com" &&
                 OfficialSummary.MaskEmail("oops")=="","short and invalid email never shown in full");
            var prefs=new Preferences();
            prefs.Remember(summary);
            var a=prefs.Prepare("个人");prefs.Add(a);
            prefs.Remember(OfficialSummary.From("test@example.com","pro","Personal"));
            var b=prefs.Prepare("小组");prefs.Add(b);
            prefs.Select(a.id);
            prefs=Preferences.Load();
            Test(prefs.selected==a.id && prefs.profiles[0].summary.plan=="Pro" && prefs.profiles[1].summary==null &&
                 prefs.defaultSummary.email==summary.email && !IO.Serialize(prefs).Contains("person1234"),"masked metadata isolated by official profile");
            Test(Denied(()=>prefs.Select("unknown")) && prefs.selected==a.id,"unknown account cannot change selection");
            prefs.Select("");prefs.Remove(a.id);prefs.Remove(b.id);prefs.Remember(null);
        }
        static void LanguageTest(StoreApp desktop){
            string home=IO.Data("language");
            Provider.PrepareTools(home,false);
            var file=new Provider(home);
            var text="# keep me\n[desktop]\nlocaleOverride = \"en-US\"\nother = true\n";
            IO.Write(file.FileName,IO.Utf8.GetBytes(text));
            Test(Official.Describe(desktop.CLI,home,CancellationToken.None)==null,"fresh profile has no ChatGPT identity");
            var queued=Preferences.Load();
            Language.Queue(queued,home,true);
            queued=Preferences.Load();
            Test(Language.Status(home,queued).pending=="chinese" && IO.Utf8.GetString(file.Read())==text &&
                Language.Queued(queued,IO.Data("other-language"))==null,"language deferral survives restart and is bound to one home without writing Codex");
            IO.Write(file.FileName,IO.Utf8.GetBytes(text.Replace("en-US","de-DE")));
            Test(!Language.ApplyPending(desktop.CLI,home,queued.pendingLanguage) && IO.Utf8.GetString(file.Read()).Contains("de-DE"),
                "manual language edits made while waiting take precedence");
            IO.Write(file.FileName,IO.Utf8.GetBytes(text));
            Test(Language.ApplyPending(desktop.CLI,home,queued.pendingLanguage),"apply deferred language to the selected profile");
            Language.Queue(queued,home,null);
            Test(Language.Queued(Preferences.Load(),home)==null,"can clear the deferred language choice");
            var first=Language.Status(home);
            Test(first.chinese && first.managed && !first.changed && IO.Utf8.GetString(file.Read()).Contains("# keep me"),"real CLI sets Chinese and keeps other preferences");
            Language.Sync(desktop.CLI,home,false,true);
            Language.Sync(desktop.CLI,home,false,false);
            Test(!Language.Status(home).managed && IO.Utf8.GetString(file.Read())==text,"idempotent enable and exact restore");
            Language.Sync(desktop.CLI,home,false,true);
            IO.Write(file.FileName,IO.Utf8.GetBytes(text.Replace("en-US","de-DE")));
            Test(Language.Status(home).changed,"manual language edit detected");
            Language.Sync(desktop.CLI,home,false,false);
            Test(!Language.Status(home).managed && IO.Utf8.GetString(file.Read()).Contains("de-DE"),"manual change survives rollback");
            string clean=IO.Data("new-language");
            Language.Sync(desktop.CLI,clean,false,true);
            Language.Sync(desktop.CLI,clean,false,false);
            Test(!IO.Utf8.GetString(new Provider(clean).Read()).Contains("localeOverride"),"default language restored for new home");
            string relay=IO.Data("test-language-relay");
            Provider.PrepareHome(relay,true);
            string relayFile=new Provider(relay).FileName;
            Language.Sync(desktop.CLI,relay,true,true);
            Test(Language.Status(relay).chinese && new Provider(relay).State()=="relay" &&
                 File.ReadAllText(relayFile).Contains(Provider.Block()),"language preserves AI Whale provider and billing");
            Language.Sync(desktop.CLI,relay,true,false);
            Test(!Language.Status(relay).chinese && new Provider(relay).State()=="relay","relay language rollback");
        }
        static async Task WaitForControl(CoreWebView2 web,string condition){
            for(int i=0;i<200;i++){
                if(await web.ExecuteScriptAsync("Boolean("+condition+")")=="true")return;
                await Task.Delay(125);
            }
            throw new Exception("Control did not reach expected state: "+condition);
        }
        static void LocalToolWindow(){
            var home=FolderIn(SourceFolder(),"native");
            Environment.SetEnvironmentVariable("CODEX_HOME",home);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var host=new MainForm();
            host.ShowInTaskbar=false;
            host.StartPosition=FormStartPosition.Manual;
            host.Location=new Point(-9000,-9000);
            var view=(WebView2)host.Controls[0];
            bool done=false;
            Exception fault=null;
            host.Shown+=async (s,e)=>{
                try{
                    for(int i=0;i<100 && view.CoreWebView2==null;i++)await Task.Delay(100);
                    var web=view.CoreWebView2;
                    if(web==null)throw new Exception("WebView2 unavailable");
                    await WaitForControl(web,"document.querySelector('#wl-list .wl-profile:enabled')");
                    await AccountPreview(host,web,home);
                    await web.ExecuteScriptAsync("document.querySelector('#wl-open-tools').click()");
                    await WaitForControl(web,"document.querySelector('#wl-language-apply:enabled')");
                    await web.ExecuteScriptAsync("document.querySelector('#wl-open-history').click()");
                    await WaitForControl(web,"!document.querySelector('#wl-history').hidden");
                    Test(await web.ExecuteScriptAsync("['history-now','history-import','shared-restore','history-list'].every(x=>!!document.getElementById('wl-'+x))")=="true",
                         "shared history, import and restore controls are available");
                    Test(!SharedConfig.Pending(home) && !Language.Status(home).managed,
                         "viewing history and tools never applies configuration");
                    await web.ExecuteScriptAsync("document.querySelector('#wl-open-tools').click()");
                    await WaitForControl(web,"document.querySelector('#wl-tools:not([hidden]) #wl-scan:enabled') && !document.getElementById('wl-history-running').open");
                    await web.ExecuteScriptAsync("document.querySelector('#wl-scan').click()");
                    await WaitForControl(web,"document.querySelector('#wl-results .wl-check button:enabled')");
                    Test(await web.ExecuteScriptAsync("document.querySelector('#wl-results').textContent.includes('Codex 官方市场')")=="true",
                         "native CLI scan shows curated repair control");
                    done=true;
                }catch(Exception ex){fault=ex;}
                finally{host.Close();}
            };
            Application.Run(host);
            if(fault!=null)throw fault;
            Test(done,"native tools workflow");
        }
        static void MarketTest(StoreApp desktop,byte[] bytes){
            var home=IO.Data("catalog-test");
            Provider.PrepareTools(home,false);
            var temp=Path.Combine(home,".tmp");
            var catalog=Path.Combine(temp,"plugins");
            Test(IO.Hash(bytes)==CuratedMarket.Digest,"verified upstream archive");
            using(var stream=new MemoryStream(bytes,false)){
                Test(CuratedMarket.DownloadFixture(stream,-1).Length==bytes.Length,"chunked archive accepted only at exact pinned digest");
            }
            Test(Markets.Scan(desktop.CLI,home).Any(m=>m.curated && !m.ok && m.repair),"missing official catalog can be initialized");
            PutCatalog(catalog,"previous");
            Test(Markets.Registered(desktop.CLI,home),"CLI recognizes the initial fixture before a failed swap");
            var marker=Path.Combine(catalog,"my-local-file.txt");
            File.WriteAllText(marker,"previous");
            Action<string> progress=Console.WriteLine;
            bytes[42]^=1;
            Test(Denied(()=>CuratedMarket.Install(home,bytes,()=>true,progress)) &&
                File.ReadAllText(marker)=="previous","incorrect digest leaves existing files untouched");
            bytes[42]^=1;
            bool called=false;
            Test(Denied(()=>CuratedMarket.Install(home,bytes,()=>{called=true;return false;},progress)) && called &&
                File.ReadAllText(marker)=="previous" && Markets.Registered(desktop.CLI,home) && CuratedMarket.Valid(catalog),
                "restore original on failed validation and verify with real CLI");
            Test(CuratedMarket.Install(home,bytes,()=>Markets.Registered(desktop.CLI,home),progress),
                "CLI recognizes repaired official market");
            var previous=Directory.GetDirectories(temp,"whale-before-*").Single();
            Test(File.ReadAllText(Path.Combine(previous,"my-local-file.txt"))=="previous" &&
                 !File.Exists(marker),"previous local content kept separate");
            var results=Markets.Scan(desktop.CLI,home);
            Test(results.Count(x=>x.curated)==1 && results[0].ok && CuratedMarket.Valid(catalog),"both catalogs validated, one official entry");
            File.WriteAllText(Path.Combine(catalog,".agents","plugins","marketplace.json"),"{}");
            Test(!CuratedMarket.Valid(catalog),"incomplete official catalog detected");
            File.WriteAllText(Path.Combine(catalog,".agents","plugins","api_marketplace.json"),"{}");
            Test(Markets.Scan(desktop.CLI,home).Any(x=>x.curated && !x.ok && x.repair) &&
                !Markets.Registered(desktop.CLI,home),"corrupt manifests do not hide repair or permit a positive registration");
        }
        [STAThread]
        static int Main(string[] args) {
            try {
                if(args.Length==4 && args[3]=="whale-language-test")return SimulatedLocaleChild(args);
                if(args.Length>0 && args[0]=="login")return SimulatedLogin(args);
                if(args.Length>0 && args[0]=="app-server")return SimulatedAccount();
                if(args.Length>0 && args[0]=="mirror-live"){
                    if(args.Length!=2)throw new ArgumentException("Usage: Suite.exe mirror-live v0.4.5");
                    System.Net.ServicePointManager.SecurityProtocol=System.Net.SecurityProtocolType.Tls12;
                    MirrorLive(args[1]);
                    Console.WriteLine(total+" mirror checks passed.");
                    return 0;
                }
                IO.Root=Scratch.CreateRoot();
                HistorySources.DefaultRoots=()=>new string[0];
                Environment.SetEnvironmentVariable("CODEX_HOME",IO.Data("fake-home"));
                if(args.Length==2 && args[0]=="video-local-interop"){
                    VideoLocalInterop(args[1]);
                    Console.WriteLine(total+" video interop checks passed.");
                    return 0;
                }
                if(args.Length>=1 && args[0]=="video-consent"){
                    VideoConsentChecks(args.Length>1?args[1]:null);
                    Console.WriteLine(total+" confirmation checks passed.");
                    return 0;
                }
                if(args.Length==1 && args[0]=="offline-slow"){
                    LocaleProtocol("late");
                    Console.WriteLine(total+" delayed translation checks passed.");
                    return 0;
                }
                if(args.Length>0 && args[0]=="offline-tray-host"){IsolatedLocaleWindow(args,false,null,true);return 0;}
                if(args.Length>0 && args[0]=="offline-lifecycle"){
                    LocaleLifecycle(args);
                    Console.WriteLine(total+" lifecycle checks passed.");
                    return 0;
                }
                if(args.Length>0 && (args[0]=="offline-window" || args[0]=="locale-control")){
                    IsolatedLocaleWindow(args,args[0]=="locale-control");
                    Console.WriteLine(total+" isolated window checks passed.");
                    return 0;
                }
                var initial=Preferences.Load();
                Test(initial.dark,"first launch without settings defaults to dark");
                Test(initial.mode=="relay","first launch opens AI Whale sign-in");
                initial.mode="direct";initial.dark=false;initial.Save();
                Test(Preferences.Load().mode=="direct","saved official selection survives reload");
                Test(!Preferences.Load().dark,"saved light theme survives reload");
                initial.dark=true;initial.Save();
                Test(Preferences.Load().dark,"saved dark theme survives reload");
                Config();Versions();Isolation();BrowserLogin();SetupAndSignIn();AccountDetails();
                CodexUpdateChecks();
                ImageMcpConfigChecks();ImageMcpChecks();ImageAccountChecks();ImageRegistrationChecks();VideoChecks();
                VideoLocalChecks();VideoUploadChecks();
                HistoryBasics();
                if(args.Length>0 && args[0]=="export"){ReportTests();ExportTests();ExportWindowTests();}
                if(args.Length>0 && args[0]=="preview")PreviewTests();
                if(args.Length>0 && args[0]=="switch"){PreflightTests();SwitchTests();}
                if(args.Length>0 && args[0]=="launch"){InstallationTests();LaunchTests();}
                RestartProcessChecks();
                OfflineChineseTests();
                if(args.Length>0 && args[0]=="tray")TrayChecks();
                if(args.Length>0 && args[0]=="usage")UsageTests();
                if(args.Length>0 && args[0]=="market-safety"){MarketPageTests();MarketSafetyTests();}
                if(args.Length>0 && args[0]=="update"){UpdateTests();PortableUpdateTests();InstalledUpdateTests();}
                var prefix="plugins-"+CuratedMarket.Revision+"/";
                Test(CuratedMarket.Relative(prefix+"plugins/foo/")==@"plugins\foo" &&
                    new[]{"../other","dir/../../other","test:stream","other\\file","/absolute",".git/config","prn.txt","bad./abc"}
                    .All(x=>Denied(()=>CuratedMarket.Relative(prefix+x))),"catalog path validation");
                if(args.Length>0 && args[0]=="signin"){
                    // SharedConfig deliberately rejects a CODEX_HOME inside IO.Root.
                    // Test login with a separate empty home, never a real profile.
                    string previous=Environment.GetEnvironmentVariable("CODEX_HOME");
                    try{
                        var home=FolderIn(SourceFolder(),".codex");
                        Environment.SetEnvironmentVariable("CODEX_HOME",home);
                        Test(SharedConfig.Home(false)==home,"anonymous sign-in uses an isolated Codex home");
                        AnonymousWindow();
                    }finally{Environment.SetEnvironmentVariable("CODEX_HOME",previous);}
                }
                if(args.Length>0 && args[0]=="tools")LocalToolWindow();
                if(args.Length>0 && args[0]=="first")FirstRunWindow();
                var desktop=StoreApp.Find();
                if(args.Length==4 && args[0]=="market" && args[2]=="--desktop" ||
                   args.Length==3 && args[1]=="--desktop" &&
                   new[]{"diagnostics","shared","accounts","legacy","original","reopen","history","history-limits","history-pages","history-route","language",
                       "projects","project-db","project-fresh","project-existing","timeline","timeline-window"}.Contains(args[0])){
                    desktop=Packages.ResolveSelected(args[args.Length-1]);
                    if(desktop==null || !desktop.External)throw new Exception("Choose a full portable desktop");
                    desktop.CheckReady();
                    Console.WriteLine("Verified portable desktop "+desktop.Version);
                }
                if(args.Length>0 && args[0]=="diagnostics")DiagnosticTests(desktop);
                if(args.Length>0 && args[0]=="accounts")SharedAccounts(desktop);
                if(args.Length>0 && args[0]=="shared")SharedHistory(desktop);
                if(args.Length>0 && args[0]=="legacy")LegacyImport(desktop);
                if(args.Length>0 && args[0]=="reopen")Reopen(desktop);
                if(args.Length>0 && args[0]=="original")OriginalHistory(desktop);
                if(args.Length>0 && args[0]=="projects")ProjectTests(desktop);
                if(args.Length>0 && args[0]=="project-db")ProjectDatabase(desktop);
                if(args.Length>0 && (args[0]=="project-fresh" || args[0]=="project-existing"))
                    WindowProjects(desktop,args[0]=="project-fresh");
                if(args.Length>1 && args[0]=="recognize")Recognition(desktop,args[1]);
                if(args.Length>1 && args[0]=="msix-check")CheckMsix(desktop,args[1]);
                if(args.Length>0 && args[0]=="history")HistoryTests(desktop);
                if(args.Length>0 && (args[0]=="timeline" || args[0]=="timeline-window"))TimelineTests(desktop,args[0]=="timeline-window");
                if(args.Length>0 && args[0]=="history-route")HistoryRoute(desktop);
                if(args.Length>0 && args[0]=="history-limits")HistoryLimits(desktop);
                if(args.Length>0 && args[0]=="history-pages")HistoryPages(desktop);
                if(args.Length>1 && args[0]=="market")MarketTest(desktop,File.ReadAllBytes(args[1]));
                if(args.Length>0 && args[0]=="market-online"){
                    System.Net.ServicePointManager.SecurityProtocol=System.Net.SecurityProtocolType.Tls12;
                    MarketTest(desktop,CuratedMarket.Download());
                }
                if(args.Length>0 && args[0]=="language"){LanguageTest(desktop);OfflinePreferenceTests(desktop);}
                Console.WriteLine("Store package: "+(desktop.Version??"not installed")+" Running: "+StoreApp.Running());
                if(File.Exists(desktop.CLI)){
                    Directory.CreateDirectory(IO.Data("empty-markets"));
                    var markets=Markets.Scan(desktop.CLI,IO.Data("empty-markets"));
                    Test(markets!=null,"official CLI on empty profile");
                    Test(!Official.Status(desktop.CLI,IO.Data("test-login"),CancellationToken.None),"real CLI sees fresh isolated profile as logged out");
                }
                if(args.Length>0 && args[0]=="catalog"){
                    System.Net.ServicePointManager.SecurityProtocol=System.Net.SecurityProtocolType.Tls12;
                    string found=Packages.Check(CancellationToken.None);
                    Test(!String.IsNullOrEmpty(found),"official online version "+found);
                    Test(Packages.VerifyPrograms(desktop),"OpenAI desktop and CLI signatures");
                }
                if(args.Length>1 && args[0]=="portable"){
                    Console.WriteLine("Testing in "+IO.Root);
                    var source=Path.GetFullPath(args[1]);
                    string hash=IO.HashFile(source);
                    Console.WriteLine(Packages.Install(true,null,source,CancellationToken.None,new Progress<PackageStep>()));
                    Test(hash==IO.HashFile(source),"original MSIX untouched after unpacking");
                    var app=Packages.Portable();
                    Test(app.Version!=null && app.Portable && !app.External && File.Exists(app.CLI),"signed portable payload selection");
                    app.CheckReady();
                    Test(!Official.Status(app.CLI,IO.Data("portable-login"),CancellationToken.None),"real portable CLI on fresh home");
                }
                if(args.Length>0 && args[0]=="verify"){
                    if(args.Length>2 || (args.Length==2 && String.IsNullOrWhiteSpace(args[1])))
                        throw new ArgumentException("Usage: Suite.exe verify [release-directory]");
                    string packageDir=args.Length==2 ? Path.GetFullPath(args[1]) :
                        (Build.Version.Contains("-beta.") ? Path.Combine("dist","v"+Build.Version) : "dist");
                    byte[] raw=File.ReadAllBytes(Path.Combine(packageDir,"manifest.json"));
                    byte[] sig=File.ReadAllBytes(Path.Combine(packageDir,"manifest.sig"));
                    var m=Updates.VerifyManifest(raw,sig,"v"+Build.Version);
                    Test(m.setup==IO.HashFile(Path.Combine(packageDir,Updates.FileName(m.tag,false))),"signed setup");
                    Test(m.portable==IO.HashFile(Path.Combine(packageDir,Updates.FileName(m.tag,true))),"signed zip");
                    raw[0]^=1;
                    Test(Denied(()=>Updates.VerifyManifest(raw,sig,null)),"tampered manifest rejected");
                }
                if(args.Length>0 && args[0]=="live"){
                    System.Net.ServicePointManager.SecurityProtocol=System.Net.SecurityProtocolType.Tls12;
                    var r=Updates.Latest();
                    Test(Build.Version.Contains("-beta.") ? !r.prerelease && !r.tag_name.Contains("-beta.") : r.tag_name=="v"+Build.Version,"live public stable release");
                    Test(Updates.IsNewer(r,"0.0.9") && !Updates.IsNewer(r,Build.Version),"live prompt rules");
                }
                if(args.Length>0 && args[0]=="pair"){
                    System.Net.ServicePointManager.SecurityProtocol=System.Net.SecurityProtocolType.Tls12;
                    var pair=Net.Call<Pair>("start",null);
                    Test(pair.secret.Length==64 && pair.code.Length==9 && pair.expires_in==300,"HTTPS pairing request");
                    var pending=Net.Call<Exchange>("exchange",new {secret=pair.secret});
                    Test(pending.pending && String.IsNullOrEmpty(pending.session),"unapproved device never obtains session");
                }
                if(args.Length>1 && args[0]=="fixture"){
                    File.WriteAllText(Path.Combine(args[1],"generated.toml"),Provider.Enable("model = \"gpt-5.4\"\n"),IO.Utf8);
                }
                if(args.Length>0 && args[0]=="native"){
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    var host=new MainForm();
                    var probe=(Microsoft.Web.WebView2.WinForms.WebView2)host.Controls[0];
                    probe.CoreWebView2InitializationCompleted+=(s,e)=>{
                        Console.WriteLine("WebView2 initialized "+e.IsSuccess);
                        if(!e.IsSuccess)return;
                        probe.CoreWebView2.NavigationStarting+=(w,n)=>Console.WriteLine("Doc start: "+(n.Uri.Length>50?n.Uri.Substring(0,23):n.Uri));
                        probe.CoreWebView2.NavigationCompleted+=(w,n)=>Console.WriteLine("Doc loaded: "+n.IsSuccess+" "+n.WebErrorStatus);
                        probe.CoreWebView2.WebMessageReceived+=(w,n)=>Console.WriteLine("Bridge received from "+(n.Source.Length>64?"embedded":n.Source));
                    };
                    host.ShowInTaskbar=false;
                    host.StartPosition=FormStartPosition.Manual;
                    host.Location=new System.Drawing.Point(-8000,-8000);
                    var wait=new System.Windows.Forms.Timer{Interval=1000};
                    int attempts=0;
                    bool success=false;
                    wait.Tick+=async (sender,e)=>{
                        wait.Stop();
                        try{
                            var browser=(Microsoft.Web.WebView2.WinForms.WebView2)host.Controls[0];
                            if(browser.CoreWebView2!=null){
                                if(attempts==2)Console.WriteLine(await browser.CoreWebView2.ExecuteScriptAsync("[document.URL.slice(0,32),document.readyState,document.title,document.body.childElementCount,document.querySelectorAll('script').length,document.querySelector('#wl-version')?.textContent,typeof window.chrome.webview]"));
                                var state=await browser.CoreWebView2.ExecuteScriptAsync("document.querySelector('#wl-list .wl-profile')!==null && document.getElementById('wl-version').textContent.includes('Windows')");
                                if(state=="true"){
                                    bool beforeTheme=Preferences.Load().dark;
                                    await browser.CoreWebView2.ExecuteScriptAsync("document.getElementById('wl-theme').click()");
                                    await Task.Delay(450);
                                    var dark=await browser.CoreWebView2.ExecuteScriptAsync("document.getElementById('wl-app').dataset.theme");
                                    Console.WriteLine("Theme after native event: "+dark);
                                    success=dark.Contains(beforeTheme?"light":"dark") && Preferences.Load().dark!=beforeTheme;
                                    host.Close();
                                    return;
                                }
                            }
                        }catch(Exception ex){Console.WriteLine(ex.GetType().Name);}
                        if(++attempts>14){host.Close();return;}
                        wait.Start();
                    };
                    wait.Start();
                    Application.Run(host);
                    Test(success,"native WebView2 host, bridge and theme");
                }
                Console.WriteLine(total+" checks passed.");
                return 0;
            }catch(Exception ex){Console.WriteLine(ex.GetType().Name+": "+ex.Message+" "+ex.StackTrace);return 1;}
            finally{Scratch.Dispose();}
        }
    }
}
