// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Windows.Automation;
using Newtonsoft.Json.Linq;

namespace AIWhale {
    // Compiled only in Suite.exe. Mark each guest document after the host
    // exits, with no global keyboard or mouse events. Only the disposable
    // guest's sessionStorage holds the two-step test counter.
    internal sealed partial class OfflineChinese {
        internal const string ReloadMarker="AI Whale QA reload";
        bool exerciseReload;
        internal static bool ApplyForReloadTest(LocaleChild child){
            return new OfflineChinese(child){exerciseReload=true}.Apply();
        }
        internal static bool ExhaustBudget(LocaleChild child){
            try{return new OfflineChinese(child){seq=MaxRequests-6}.Apply();}
            catch(TimeoutException){return false;}
        }
        partial void OnReady(){
            if(!exerciseReload)return;
            const string marker="const mark=document.createElement('button');mark.textContent='"+ReloadMarker+" '+index;"+
                "mark.style.cssText='position:fixed;top:100px;left:100px;z-index:99999';"+
                "document.body.appendChild(mark);if(index<2)setTimeout(()=>location.reload(),7500);";
            const string onReload="if (window===window.top && location.protocol==='app:' && location.host==='-')"+
                "addEventListener('DOMContentLoaded',()=>{if(performance.getEntriesByType('navigation')[0]?.type!=='reload')return;"+
                "const index=Number(sessionStorage.getItem('aiwhale-test'))+1;"+
                "sessionStorage.setItem('aiwhale-test',String(index));"+marker+"},{once:true})";
            if(Send("Page.addScriptToEvaluateOnNewDocument",new {source=onReload},true)==null)throw new InvalidOperationException();
            const string script="(()=>{if (!("+Check+")) return false;const index=0;"+marker+"return true})()";
            var reply=Send("Runtime.evaluate",new {expression=script,returnByValue=true},true);
            if(reply==null || (bool?)reply.SelectToken("result.value")!=true)throw new InvalidOperationException();
        }
    }
    internal static partial class Suite {
        // Explicit opt-in only. Start a verified desktop with a fresh blank
        // profile, no credentials and no route to the remote configuration.
        // Never attach to an existing window or collect screenshots/page content.
        static StoreApp TestDesktop(string[] args){
            if(args.Length!=1 && !(args.Length==3 && args[1]=="--desktop" && Packages.IsLocalAbsolute(args[2])))
                throw new ArgumentException("Expected a test name and optionally --desktop followed by a full executable path.");
            var registered=StoreApp.FindPackage(true);
            bool portable=args.Length==3;
            var app=portable?Packages.InstalledAt(args[2],exactFile:true):registered;
            if(portable){
                Test(app!=null && app.External && app.Portable && !Packages.SameDesktop(app,registered) &&
                    String.Equals(Path.GetFullPath(args[2]),app.PathName,StringComparison.OrdinalIgnoreCase) &&
                    OfflineChinese.Supported(app),"requested portable desktop with offline language resources");
            }else{
                Test(app!=null && !app.Portable && app.PackageName=="OpenAI.Codex" &&
                    OfflineChinese.Supported(app),"registered Store desktop "+(app==null?"missing":app.Version));
            }
            Packages.RequireTrusted(app);
            if(portable)Console.WriteLine("Verified portable desktop "+app.Version);
            return app;
        }
        // Only the dedicated guest tests use this process. Keep the helper CLI
        // in the same disposable user locations and behind the same dead proxy.
        static void SetGuestLanguage(StoreApp app,string home,ProcessStartInfo guest,bool enable){
            var saved=new System.Collections.Generic.Dictionary<string,string>();
            try{
                foreach(string key in new[]{"HOME","USERPROFILE","LOCALAPPDATA","APPDATA","HTTP_PROXY","HTTPS_PROXY","ALL_PROXY","NO_PROXY"}){
                    saved[key]=Environment.GetEnvironmentVariable(key);
                    Environment.SetEnvironmentVariable(key,guest.EnvironmentVariables[key]);
                }
                Language.Sync(app.CLI,home,false,enable,enable);
            }finally{
                foreach(var entry in saved)Environment.SetEnvironmentVariable(entry.Key,entry.Value);
            }
        }
        static void IsolatedLocaleWindow(string[] args,bool control,string restartRoot=null,bool tray=false){
            var app=TestDesktop(args);
            var root=restartRoot??Path.Combine(IO.Root,"lang-window");
            var home=Path.Combine(root,"home");
            var profile=Path.Combine(home,"Desktop");
            Provider.CheckDirectory(home);
            Test(Directory.Exists(root)==(restartRoot!=null) && !HistorySources.IsShared(home) && !File.Exists(Path.Combine(home,"auth.json")),
                "private guest home without credentials");
            var info=app.LaunchInfo(home);
            Test(info.Arguments=="--user-data-dir=\""+profile+"\"" &&
                info.EnvironmentVariables["CODEX_ELECTRON_USER_DATA_PATH"]==profile,"separate desktop profile");
            var env=info.EnvironmentVariables;
            env.Clear();
            foreach(var name in new[]{"SYSTEMROOT","SYSTEMDRIVE","COMSPEC","WINDIR","PROGRAMFILES","COMMONPROGRAMFILES",
                    "PROGRAMFILES(X86)","PROGRAMW6432","PROGRAMDATA","PROCESSOR_ARCHITECTURE","NUMBER_OF_PROCESSORS",
                    "OS","PATHEXT","USERNAME","COMPUTERNAME","PUBLIC"}){
                var value=Environment.GetEnvironmentVariable(name);
                if(!String.IsNullOrEmpty(value))env[name]=value;
            }
            env["PATH"]=Environment.SystemDirectory+";"+env["WINDIR"];
            env["CODEX_HOME"]=home;
            env["CODEX_ELECTRON_USER_DATA_PATH"]=profile;
            env["HOME"]=env["USERPROFILE"]=Path.Combine(root,"user");
            env["LOCALAPPDATA"]=Path.Combine(root,"user","local");
            env["APPDATA"]=Path.Combine(root,"user","roaming");
            env["TEMP"]=env["TMP"]=Path.Combine(root,"temp");
            info.WorkingDirectory=Path.Combine(root,"work");
            foreach(string path in new[]{profile,env["LOCALAPPDATA"],env["APPDATA"],env["TEMP"],info.WorkingDirectory})
                Directory.CreateDirectory(path);
            env["HTTP_PROXY"]=env["HTTPS_PROXY"]=env["ALL_PROXY"]="http://127.0.0.1:1";
            env["NO_PROXY"]="localhost,127.0.0.1";
            info.Arguments+=" --no-first-run --force-renderer-accessibility --disable-background-networking --proxy-server=http://127.0.0.1:1"+
                " --host-resolver-rules=\"MAP * ~NOTFOUND, EXCLUDE localhost\"";
            bool restored=control && restartRoot!=null;
            var config=Path.Combine(home,"config.toml");
            if(tray){
                File.WriteAllText(config,"[desktop]\nlocaleOverride = \"en-US\"\n",IO.Utf8);
                SetGuestLanguage(app,home,info,true);
                Test(Language.Status(home).offline,"opt in from an English guest profile");
            }else if(restored){
                SetGuestLanguage(app,home,info,false);
                Test(!Language.Status(home).managed && File.ReadAllText(config).Contains("en-US"),"restore guest English before ordinary launch");
            }else if(restartRoot==null){
                File.WriteAllText(config,"[desktop]\nlocaleOverride = \"zh-CN\"\n",IO.Utf8);
            }else Test(Language.Status(home).offline,"guest opt-in survives launcher restart");
            var requested=DateTime.UtcNow;
            if(control && !restored)info.Arguments+=" --lang=zh-CN";
            if(control)info.RedirectStandardOutput=info.RedirectStandardError=info.CreateNoWindow=true;
            using(var form=tray?new MainForm():null)
            using(var child=control?null:LocaleChild.TryStart(info))
            using(var ordinary=control?Process.Start(info):null){
                Test(control?ordinary!=null:child!=null && child.Process!=null,"new isolated desktop process");
                var owned=control?ordinary:child.Process;
                // Do not attempt cleanup on an unverified process or mask the
                // initial identity failure with a second cleanup assertion.
                Test(app.ConfirmProcess(owned,requested),"matching executable and start time");
                bool transferred=false;
                try{
                    if(control){ordinary.BeginOutputReadLine();ordinary.BeginErrorReadLine();}
                    if(tray)form.ShowTrayFixture(@"Local\AIWhale.LangTest."+Guid.NewGuid().ToString("N"));
                    var clock=Stopwatch.StartNew();
                    bool ready=false;
                    if(!control){
                        ready=tray?OfflineChinese.ApplyForReloadTest(child):OfflineChinese.TryApply(child);
                        Console.WriteLine("Locale signal: "+ready+" after "+clock.ElapsedMilliseconds+" ms");
                        owned.Refresh();
                        Console.WriteLine("Visible before disconnect: "+(owned.MainWindowHandle!=IntPtr.Zero));
                        child.Disconnect();
                        if(tray){
                            Test(ready && app.ConfirmLocaleWindow(owned,requested,2500),"new window after disconnect");
                            form.HideToTray();
                            Test(form.TrayEnabled && !form.Visible,"launcher hidden to tray");
                            form.TrayCommandForTest(true);
                            Test(form.IsDisposed && !form.TrayEnabled,"launcher exited via tray");
                            Console.WriteLine("GUEST "+owned.Id+" "+owned.StartTime.ToUniversalTime().Ticks+" "+Path.GetFileName(IO.Root));
                            Console.Out.Flush();
                            var ack=System.Threading.Tasks.Task.Run(()=>Console.ReadLine());
                            transferred=ack.Wait(8000) && ack.Result=="retain";
                            if(transferred)Scratch.HandOff(IO.Root);
                            return;
                        }
                        Test(!owned.WaitForExit(4000),"owned process survives after both pipes close");
                    }
                    owned.Refresh();
                    while(clock.ElapsedMilliseconds<25000 && owned.MainWindowHandle==IntPtr.Zero && !owned.WaitForExit(250))
                        owned.Refresh();
                    Test(app.ConfirmLocaleWindow(owned,requested),"owned window is visible");
                    Test(Directory.EnumerateFileSystemEntries(profile).Any(),"new test profile was populated");
                    if(restored)Test(GuestLabel(owned,null,12000,true),"English sign-in via ordinary executable after restore");
                    if(!control){
                        Test(ready,"desktop reported Chinese language selection and active translations");
                        // Check only a fixed public sign-in label in this new
                        // guest window. No screenshots, enumeration or text export.
                        Test(GuestLabel(owned,null,5000),"Chinese sign-in action displayed after disconnect");
                    }
                }finally{if(!transferred)CloseGuest(owned,app,requested,profile);}
            }
        }
        static bool GuestLabel(Process owned,int? marker,int limit,bool english=false){
            var chinese=new OrCondition(new PropertyCondition(AutomationElement.NameProperty,"继续登录"),
                new PropertyCondition(AutomationElement.NameProperty,"使用其他方式登录"));
            var translated=english?new OrCondition(new PropertyCondition(AutomationElement.NameProperty,"Continue to sign in"),
                new PropertyCondition(AutomationElement.NameProperty,"Continue to log in"),
                new PropertyCondition(AutomationElement.NameProperty,"Log in another way"),
                new PropertyCondition(AutomationElement.NameProperty,"Sign in another way")):chinese;
            var tag=new PropertyCondition(AutomationElement.NameProperty,OfflineChinese.ReloadMarker+" "+marker);
            var clock=Stopwatch.StartNew();
            while(clock.ElapsedMilliseconds<limit && !owned.HasExited){
                owned.Refresh();
                try{
                    if(owned.MainWindowHandle!=IntPtr.Zero){
                        var view=AutomationElement.FromHandle(owned.MainWindowHandle);
                        if(view.Current.ProcessId!=owned.Id)return false;
                        if((!marker.HasValue || view.FindFirst(TreeScope.Descendants,tag)!=null) &&
                            view.FindFirst(TreeScope.Descendants,translated)!=null &&
                            (!english || view.FindFirst(TreeScope.Descendants,chinese)==null))return true;
                    }
                }catch(ElementNotAvailableException){}catch(System.Runtime.InteropServices.COMException){}
                System.Threading.Thread.Sleep(250);
            }
            return false;
        }
        static void CloseGuest(Process owned,StoreApp app,DateTime requested,string profile){
            if(owned.HasExited)return;
            owned.Refresh();
            Test(app.ConfirmProcess(owned,requested),"guest identity before close");
            owned.CloseMainWindow();
            // Some releases hide to the tray. Only close the exact retained
            // guest process, after verifying its temporary profile was used.
            if(!owned.WaitForExit(4000) && Directory.EnumerateFileSystemEntries(profile).Any() &&
                app.ConfirmProcess(owned,requested))
                owned.Kill();
            Test(owned.WaitForExit(4000),"isolated window exited");
        }
        static string ReadHandoff(Process host){
            var clock=Stopwatch.StartNew();
            while(clock.ElapsedMilliseconds<45000){
                var line=host.StandardOutput.ReadLineAsync();
                if(!line.Wait(Math.Max(1,45000-(int)clock.ElapsedMilliseconds)))break;
                if(line.Result==null || line.Result.StartsWith("GUEST ",StringComparison.Ordinal))return line.Result;
                Console.WriteLine(line.Result);
            }
            throw new TimeoutException("Timed out waiting for the guest test window.");
        }
        static void LocaleLifecycle(string[] args){
            var app=TestDesktop(args);
            var target=app.Portable?" --desktop \""+app.PathName+"\"":"";
            var info=StoreApp.Isolated(typeof(Suite).Assembly.Location,"offline-tray-host"+target,IO.Root);
            // The parent owns this private temp tree even if the handoff fails.
            info.EnvironmentVariables["TEMP"]=info.EnvironmentVariables["TMP"]=IO.Root;
            info.RedirectStandardInput=info.RedirectStandardOutput=info.CreateNoWindow=true;
            string root=null;
            var requested=DateTime.UtcNow;
            using(var host=Process.Start(info)){
                try{
                    var line=ReadHandoff(host);
                    Test(line!=null,"test host handed over its own guest");
                    var parts=line.Split(' ');
                    Test(parts.Length==4 && System.Text.RegularExpressions.Regex.IsMatch(parts[3],@"\Awhale-qa-[a-f0-9]{32}\z"),"temporary profile name");
                    root=Path.Combine(IO.Root,parts[3],"lang-window");
                    var profile=Path.Combine(root,"home","Desktop");
                    using(var owned=Process.GetProcessById(int.Parse(parts[1]))){
                        Test(owned.Handle!=IntPtr.Zero && owned.StartTime.ToUniversalTime().Ticks==long.Parse(parts[2]) &&
                            app.ConfirmLocaleWindow(owned,requested) && Directory.EnumerateFileSystemEntries(profile).Any(),"matching guest PID, creation time, path and visible window");
                        host.StandardInput.WriteLine("retain");
                        try{
                            Test(host.WaitForExit(4000) && host.ExitCode==0,"test host process exited");
                            Test(GuestLabel(owned,0,5000),"Chinese sign-in after launcher process exit");
                            for(int i=1;i<=2;i++)Test(GuestLabel(owned,i,24000),"Chinese sign-in after full reload "+i+" without launcher");
                        }finally{CloseGuest(owned,app,requested,profile);}
                    }
                }finally{
                    try{host.StandardInput.Close();}catch(IOException){}
                    if(!host.HasExited)host.WaitForExit(10000);
                }
            }
            var saved=IO.Root;
            try{
                IO.Root=Path.GetDirectoryName(root);
                IsolatedLocaleWindow(args,false,root);
                IsolatedLocaleWindow(args,true,root);
            }finally{IO.Root=saved;}
        }
        // This stand-in is Suite.exe itself. No desktop, browser, user profile or
        // network is involved in the default protocol tests.
        static int SimulatedLocaleChild(string[] args){
            const string prefix="--remote-debugging-io-pipes=";
            if(args[0]!="--lang=zh-CN" || args[1]!="--remote-debugging-pipe" ||
               !args[2].StartsWith(prefix,StringComparison.Ordinal))return 2;
            string mode=Environment.GetEnvironmentVariable("AIWHALE_TEST_MODE");
            if(!new[]{"pass","disconnect","reject","exhausted","ambiguous","late"}.Contains(mode))return 3;
            var handles=args[2].Substring(prefix.Length).Split(',');
            using(var input=new AnonymousPipeClientStream(PipeDirection.In,handles[0]))
            using(var output=new AnonymousPipeClientStream(PipeDirection.Out,handles[1])){
                var target=new string('a',32);
                var session=new string('b',32);
                var script=IO.Utf8.GetString(Embedded.Read("offlineChinese"));
                var steps=new[]{"Target.getTargets","Target.attachToTarget","Page.enable",
                    "Page.addScriptToEvaluateOnNewDocument","Runtime.evaluate","Runtime.evaluate",
                    "Page.removeScriptToEvaluateOnNewDocument","Target.detachFromTarget"};
                var timer=Stopwatch.StartNew();
                for(int i=0;i<(mode=="pass" || mode=="late"?6:steps.Length);i++){
                    var buf=new byte[8192];int n=0,b;
                    while((b=input.ReadByte())>0)buf[n++]=(byte)b;
                    if(b<0)return 4;
                    var message=JObject.Parse(IO.Utf8.GetString(buf,0,n));
                    var p=message["params"];
                    bool page=i>=2 && i<7;
                    if((string)message["method"]!=steps[i] || (string)message["sessionId"]!=(page?session:null))return 5;
                    if(mode=="disconnect")return 0;
                    object result=new {};
                    switch(i){
                        case 0:
                            var local=new {type="page",url="app://-/index.html",targetId=target};
                            result=new {targetInfos=mode=="ambiguous"?new[]{local,local}:new[]{local}};
                            break;
                        case 1:
                            if((string)p["targetId"]!=target || (bool)p["flatten"]!=true)return 6;
                            result=new {sessionId=session};break;
                        case 3:
                            if((string)p["source"]!=script)return 7;
                            result=new {identifier="1"};break;
                        case 4:if((string)p["expression"]!=script)return 8;break;
                        case 5:
                            var check=(string)p["expression"];
                            if(!check.Contains("aiwhale.offline-zh.v1") || !check.Contains("lang==='zh-CN'"))return 9;
                            bool ready=mode=="pass" || (mode=="late" && timer.ElapsedMilliseconds>=17000);
                            result=new {result=new {type="boolean",value=ready}};
                            if(mode=="late" && !ready)i--; // repeat just the readiness probe
                            break;
                        case 6:if((string)p["identifier"]!="1")return 10;break;
                        case 7:if((string)p["sessionId"]!=session)return 11;break;
                    }
                    if(mode=="reject")result=null;
                    var reply=new JObject{{"id",(int)message["id"]}};
                    if(result!=null)reply["result"]=JObject.FromObject(result);
                    else reply["error"]=new JObject{{"code",-1}};
                    if(page)reply["sessionId"]=session;
                    var bytes=IO.Utf8.GetBytes("{\"method\":\"unused\"}\0"+reply.ToString(Newtonsoft.Json.Formatting.None)+"\0");
                    output.Write(bytes,0,bytes.Length);
                    if(mode=="reject" || mode=="ambiguous")break;
                }
                // Allow the peer to consume the final response. The child has
                // a zero-access lifetime reference, so it must not wait on EOF.
                System.Threading.Thread.Sleep(200);
                return 0;
            }
        }
        static void LocaleProtocol(string mode){
            var info=StoreApp.Isolated(typeof(Suite).Assembly.Location,"whale-language-test",IO.Root);
            info.EnvironmentVariables["AIWHALE_TEST_MODE"]=mode;
            info.CreateNoWindow=true;
            var expected=new StoreApp{PathName=info.FileName};
            var requested=DateTime.UtcNow;
            using(var child=LocaleChild.TryStart(info)){
                Test(child!=null && child.Process!=null,"private language process creation "+mode);
                Test(expected.ConfirmProcess(child.Process,requested),"identify new child before language exchange "+mode);
                if(mode=="pass"){
                    var other=new StoreApp{PathName=Path.Combine(IO.Root,Path.GetFileName(info.FileName))};
                    Test(!other.ConfirmProcess(child.Process,requested) &&
                        !expected.ConfirmProcess(child.Process,child.Process.StartTime.ToUniversalTime().AddTicks(1)) &&
                        !expected.ConfirmProcess(null,requested),"reject wrong path, earlier process and absent child");
                }
                bool ready=mode=="exhausted"?OfflineChinese.ExhaustBudget(child):OfflineChinese.TryApply(child);
                child.Disconnect();
                if(!child.Process.WaitForExit(3000)){
                    child.Process.Kill();
                    throw new Exception("Language fixture did not complete "+mode);
                }
                Test(child.Process.ExitCode==0 &&
                    ready==(mode=="pass" || mode=="late"),"scoped language exchange and closure "+mode);
                Test(!expected.ConfirmProcess(child.Process,requested),"reject exited language child "+mode);
            }
        }
        static void OfflineChineseTests(){
            string id=new string('a',32);
            var local=new JObject{{"type","page"},{"url","app://-/index.html"},{"targetId",id}};
            Test(OfflineChinese.SinglePage(new JArray(local))==id &&
                OfflineChinese.SinglePage(new JArray(local,local))==null &&
                OfflineChinese.SinglePage(new JArray(new JObject{{"type","page"},{"url","app://-/"},{"targetId","../1"}}))==null,
                "only one unambiguous new desktop page can receive the locale helper");
            Test(!OfflineChinese.LocalPage("iframe","app://-/") && !OfflineChinese.LocalPage("worker","app://-/") &&
                new[]{"app://-@other/","https://-/","app://-:1234/","app://-.example/","file:///index.html",
                    "app://-\\@x","about:blank",null}.All(s=>!OfflineChinese.LocalPage("page",s)),
                "external pages, frames and other targets never receive a language action");
            string script=IO.Utf8.GetString(Embedded.Read("offlineChinese"));
            Test(script.Contains("enable_i18n") && !script.Contains("fetch(") && !script.Contains("localStorage") &&
                !script.Contains("document.body") && !script.Contains("document.cookie") && script.Length<4096,
                "embedded language helper has no content, credential, storage or network dependency");
            Test(!OfflineChinese.Supported(new StoreApp{PathName="other.exe"}) && !OfflineChinese.Supported(null),
                "unknown desktop layout keeps ordinary launch");
            Test(LocaleChild.TryStart(StoreApp.Isolated(Path.Combine(IO.Root,"missing.exe"),"",IO.Root))==null,
                "failed creation permits an ordinary launch");
            foreach(string mode in new[]{"pass","disconnect","reject","ambiguous","exhausted"})LocaleProtocol(mode);
        }
    }
}
