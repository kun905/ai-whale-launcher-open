using System;
using System.Reflection;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Threading.Tasks;
using System.Drawing;

// WebView2 and Win32 paths must run with the same .NET path semantics
// as AIWhaleLauncher.exe, even when loaded into this separate test host.
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

// Runs only the freshly built launcher window in a clean test directory.
internal static class Packaged {
    // Pass synthetic byte counts through the actual .NET state serializer
    // and verify that the WebView's cancel command reaches the active token.
    static async Task<bool> UpdateProgress(Form form,Func<string,Task<string>> js){
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=form.GetType();
        var task=type.GetField("updateTask",flags);
        var state=type.GetField("launcherUpdate",flags);
        var busy=type.GetField("busy",flags);
        var render=type.GetMethod("Render",flags);
        if((bool)busy.GetValue(form))return false;
        using(var stop=new System.Threading.CancellationTokenSource()){
            try{
                var progress=Activator.CreateInstance(state.FieldType,flags,null,new object[]{"download",2048L,4096L},null);
                busy.SetValue(form,true);task.SetValue(form,stop);state.SetValue(form,progress);
                render.Invoke(form,null);
                for(int i=0;i<50;i++){
                    await Task.Delay(60);
                    if(await js("document.querySelector('#wl-launch #wl-launcher-update').offsetWidth>0&&"+
                        "!document.querySelector('dialog[open]')&&document.getElementById('wl-mascot').offsetWidth>130&&"+
                        "document.querySelector('#wl-mascot [data-mosaic] rect[visibility=visible]')!==null&&"+
                        "document.getElementById('wl-update-meter').position===0.5&&"+
                        "document.getElementById('wl-update-percent').textContent==='50%'")!="true")continue;
                    await js("document.getElementById('wl-stop-update').click()");
                    for(int j=0;j<50 && !stop.IsCancellationRequested;j++)await Task.Delay(50);
                    return stop.IsCancellationRequested;
                }
                return false;
            }finally{
                task.SetValue(form,null);state.SetValue(form,null);busy.SetValue(form,false);
                render.Invoke(form,null);
            }
        }
    }
    // Drive the actual embedded page with a synthetic account. Only the current
    // choices are clicked, so these steps never request a group or model change.
    static async Task<bool> LauncherSheets(Form form,Func<string,Task<string>> js){
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        var send=form.GetType().GetMethod("Send",flags);
        var render=form.GetType().GetMethod("Render",flags);
        Func<bool,bool,object> view=(quiet,chosen)=>new {
            version="26.1218.6710.0",channel="msix",mode="relay",connected=true,dark=true,
            verified=true,reduceMotion=quiet,profiles=new object[0],code="",latest="",portable=true,
            shared=new { mode="direct" },language=new { chinese=false,managed=false },
            usage=new {scope="test-only",state="ready",canChange=true,canLaunch=chosen},
            account=new {name="Test",email="user@example.invalid",balance=1,today=0,group_id=chosen?6:0,enabled=chosen,groups=new[]{
                new {id=3,name="GPT Plus",subscription=false,rate=0.15},
                new {id=6,name="GPT Pro",subscription=false,rate=0.35},
                new {id=25,name="GPT Pro 200",subscription=false,rate=0.7}}},
            image=new { enabled=true,available=true,canSubmit=true,model="",models=new[]{
                "gpt-image-2.5-flare","gpt-image-2.6-sunburst","gpt-image-2","gpt-image-2.5-sunburst","gpt-image-2.6-flare"}}
        };
        try{
            send.Invoke(form,new object[]{"state",view(true,false)});
            for(int i=0;i<30;i++){
                await Task.Delay(50);
                if(await js("document.getElementById('wl-summary').textContent==='选择价格分组'")!="true")continue;
                if(await js(@"(()=>{
                    const f=id=>document.getElementById('wl-'+id)
                    f('primary').click()
                    if(!f('tier-tip').offsetWidth || document.activeElement!==f('details'))return false
                    f('tier-tip').click()
                    if(!f('sheet').open || f('sheet').dataset.view!=='groups' || !f('tier-tip').hidden)return false
                    f('sheet-close').click()
                    return true
                })()")!="true")return false;
                break;
            }
            if(await js("document.getElementById('wl-summary').textContent==='选择价格分组'")!="true")return false;
            send.Invoke(form,new object[]{"state",view(true,true)});
            for(int i=0;i<30;i++){
                await Task.Delay(50);
                if(await js("document.getElementById('wl-summary').textContent.includes('0.35×')")!="true")continue;
                if(await js("document.getElementById('wl-mascot').disabled")!="true")return false;
                send.Invoke(form,new object[]{"state",view(false,true)});
                await Task.Delay(80);
                return await js(@"(()=>{
                    const f=id=>document.getElementById('wl-'+id)
                    const dialog=f('sheet')
                    const home=()=>!f('launch').hidden && f('history').hidden && f('tools').hidden && !document.querySelector('.cx-side')
                    const active=name=>home() && dialog.matches(':modal') && dialog.dataset.view===name
                    const mascot=f('mascot')
                    const reduced=matchMedia('(prefers-reduced-motion: reduce)').matches
                    mascot.click()
                    if(!home() || document.querySelector('.wl-intro') || mascot.disabled!==reduced ||
                       (reduced?!!mascot.dataset.reaction:mascot.dataset.reaction!=='wink'))return false
                    f('details').click()
                    if(!active('groups') || f('tiers').children.length!==3)return false
                    const icons=[...f('tiers').querySelectorAll('.wl-tone')]
                    if(icons.map(b=>b.dataset.tier).join(',')!=='leaf,cube,diamond'||
                       new Set(icons.map(b=>getComputedStyle(b).backgroundImage)).size!==3||
                       f('option-icon').dataset.tier!=='cube')return false
                    const selected=f('tiers').querySelector('[aria-pressed=true]')
                    if(!selected || selected.dataset.value!=='6'||!selected.getBoundingClientRect().width)return false
                    selected.click()
                    if(dialog.open||!home())return false
                    f('quick-image').click()
                    if(!active('image')||f('image-toggle').getAttribute('aria-checked')!=='true')return false
                    const choices=f('image-model').children
                    if(choices.length!==6||choices[1].dataset.value!=='gpt-image-2.6-sunburst'||!choices[0].getBoundingClientRect().width)return false
                    choices[0].click()
                    if(dialog.open||!home())return false
                    f('account').click()
                    f('wallet-image').click()
                    if(!active('image'))return false
                    f('sheet-back').click()
                    if(!active('wallet'))return false
                    f('sheet-close').click()
                    return !dialog.open && home()
                })()")=="true";
            }
            return false;
        }finally{render.Invoke(form,null);}
    }
    static async Task<bool> Market(Func<string,Task<string>> js,string root){
        await js("window.m62=id=>document.getElementById('wl-'+id);m62('scan').click()");
        for(int scan=0;scan<2;scan++){
            int i=0;
            for(;i<150;i++){
                await Task.Delay(100);
                if(await js("!m62('market-rescan').disabled&&!m62('market-rescan').hidden&&"+
                    "!!m62('results').querySelector('.wl-check button:enabled')&&"+
                    "m62('results').textContent.includes('Codex 官方市场')")=="true")break;
            }
            if(i==150){
                Console.WriteLine("Market scan "+scan+" timed out "+await js(
                    "[m62('scan').disabled,m62('market-rescan').hidden,m62('results').childElementCount,m62('results').querySelector('b')?.textContent,m62('results').querySelector('button')?.disabled]"));
                return false;
            }
            if(scan==0)await js("m62('market-rescan').click()");
        }
        await js("m62('results').querySelector('.wl-check button:enabled').click()");
        if(await js("m62('dialog').open&&m62('question').textContent.includes('官方插件目录')")!="true"){
            Console.WriteLine("Market confirmation did not open");return false;
        }
        await js("m62('stay').click()");
        bool closed=await js("!m62('dialog').open&&!m62('market-rescan').disabled")=="true";
        if(!closed)Console.WriteLine("Market confirmation did not close");
        bool exists=Directory.Exists(Path.Combine(root+"-native",".tmp","plugins"));
        if(exists)Console.WriteLine("Market directory exists after cancel");
        return closed && !exists;
    }
    static async Task<bool> Export(Form form,Func<string,Task<string>> js,string root){
        var home=root+"-native";
        var file=Path.Combine(Directory.CreateDirectory(Path.Combine(home,"sessions")).FullName,
            "rollout-2026-12-19T12-00-00-01a28c09-1642-7771-bd37-90001234abcd.jsonl");
        const string lines="{\"type\":\"session_meta\",\"payload\":{\"id\":\"01a28c09-1642-7771-bd37-90001234abcd\"}}\n"+
            "{\"type\":\"event_msg\",\"payload\":{\"type\":\"user_message\",\"message\":\"M61PackagingSample\"}}\n";
        File.WriteAllText(file,lines);
        var original=File.GetLastWriteTimeUtc(file);
        string md=root+"-sample.md";
        var picker=form.GetType().GetProperty("ExportPicker",BindingFlags.NonPublic|BindingFlags.Instance);
        picker.SetValue(form,new Func<bool,string>(markdown=>markdown?md:null),null);
        await js("window.m61=id=>document.getElementById('wl-'+id);m61('open-history').click();m61('export-open').click()");
        for(int i=0;i<60;i++){
            await Task.Delay(100);
            if(await js("m61('diagnostic').open && m61('diag-choice').options.length===2")!="true")continue;
            await js("m61('diag-choice').selectedIndex=1;m61('diag-choice').dispatchEvent(new Event('change'));m61('diag-export').click()");
            for(int k=0;k<60;k++){
                await Task.Delay(100);
                if(await js("m61('diag-status').textContent.includes('已保存')")!="true")continue;
                var safe=await js("!m61('diagnostic').textContent.includes('M61PackagingSample')");
                await js("m61('diag-close').click()");
                return safe=="true" && File.ReadAllText(md).Contains("M61PackagingSample") &&
                    File.GetLastWriteTimeUtc(file)==original && File.ReadAllText(file)==lines;
            }
            break;
        }
        return false;
    }
    static string DirectoryStamp(string home){
        return String.Join("|",Directory.GetDirectories(home,"*",SearchOption.AllDirectories).OrderBy(p=>p)
            .Select(p=>p+"@"+Directory.GetLastWriteTimeUtc(p).Ticks));
    }
    static bool Preview(Assembly asm,string home){
        Environment.SetEnvironmentVariable("CODEX_HOME",home);
        const string id="01a28c09-1642-7771-bd37-90001234abcd";
        var folder=Directory.CreateDirectory(Path.Combine(home,@"sessions\2026\12\19"));
        var file=Path.Combine(folder.FullName,"rollout-2026-12-19T12-00-00-"+id+".jsonl");
        var cwd=Path.Combine(home+"-private","WhalePreview");
        var data=System.Text.Encoding.UTF8.GetBytes(
            "{\"type\":\"session_meta\",\"ordinal\":0,\"payload\":{\"id\":\""+id+"\",\"cwd\":\""+cwd.Replace("\\","\\\\")+"\"}}\n"+
            "{\"type\":\"event_msg\",\"ordinal\":1,\"payload\":{\"type\":\"user_message\",\"message\":\"WhalePrivateBody\"}}\n");
        File.WriteAllBytes(file,data);
        // Complete fixture enumeration before arming the watcher. The first
        // GetFiles on a fresh tree can itself raise parent-directory events.
        if(Directory.GetFiles(home,"*",SearchOption.AllDirectories).Single()!=file)return false;
        string directories=DirectoryStamp(home);
        var stamp=File.GetLastWriteTimeUtc(file);
        int changes=0;
        using(var watcher=new FileSystemWatcher(home)){
            watcher.IncludeSubdirectories=true;
            watcher.NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.Size|NotifyFilters.LastWrite;
            watcher.Changed+=(s,e)=>System.Threading.Interlocked.Increment(ref changes);
            watcher.Created+=(s,e)=>System.Threading.Interlocked.Increment(ref changes);
            watcher.Deleted+=(s,e)=>System.Threading.Interlocked.Increment(ref changes);
            watcher.Renamed+=(s,e)=>System.Threading.Interlocked.Increment(ref changes);
            watcher.Error+=(s,e)=>System.Threading.Interlocked.Increment(ref changes);
            watcher.EnableRaisingEvents=true;
            bool closed=false;
            using(var form=(Form)Activator.CreateInstance(asm.GetType("AIWhale.MainForm"),
                BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{false,true},null))
            using(var timeout=new Timer{Interval=12000}){
                form.ShowInTaskbar=false;
                form.StartPosition=FormStartPosition.Manual;
                form.Location=new Point(-9000,-9000);
                var view=form.Controls[0];
                string stage="scan";
                timeout.Tick+=(s,e)=>{timeout.Stop();Console.WriteLine("Preview timed out at "+stage);stage="timeout";form.Close();};
                form.FormClosed+=(s,e)=>closed=stage=="close";
                form.Shown+=async (s,e)=>{
                    try{
                        while(!form.IsDisposed){
                            await Task.Delay(100);
                            if(form.IsDisposed)return;
                            var core=view.GetType().GetProperty("CoreWebView2").GetValue(view,null);
                            if(core==null)continue;
                            Func<string,Task<string>> js=x=>(Task<string>)core.GetType().GetMethod("ExecuteScriptAsync").Invoke(core,new object[]{x});
                            const string start="(()=>{const f=x=>document.getElementById('wl-preview-'+x),d=f('dialog');"+
                                "if(!d?.open||f('body').hidden||f('source').value!=='current')return false;"+
                                "if(['-private','WhalePrivateBody','"+id+"'].some(x=>d.textContent.includes(x)))return false;";
                            if(stage=="scan"){
                                if(await js(start+"const rows=f('list').querySelectorAll('button.wl-preview-project:enabled');"+
                                    "if(rows.length!==1||!rows[0].textContent.includes('WhalePreview'))return false;"+
                                    "rows[0].click();return true})()")=="true")stage="select";
                            }else if(await js(start+"const rows=f('list').querySelectorAll('button.wl-preview-thread:enabled');"+
                                "return !f('detail').hidden&&f('original').textContent.includes('WhalePreview')&&"+
                                "!f('pick').disabled&&rows.length===1&&rows[0].textContent.includes('1234abcd')})()")=="true"){
                                stage="close";
                                await js("document.getElementById('wl-preview-close').click()");
                                return;
                            }
                        }
                    }catch(Exception ex){
                        if(!form.IsDisposed){Console.WriteLine(ex.GetType().Name);stage="failed";form.Close();}
                    }
                };
                timeout.Start();
                Application.Run(form);
            }
            System.Threading.Thread.Sleep(80);
            Console.WriteLine("Preview window closed="+closed+" source events="+changes);
            return closed && changes==0 && directories==DirectoryStamp(home) &&
                Directory.GetFiles(home,"*",SearchOption.AllDirectories).Length==1 &&
                File.GetLastWriteTimeUtc(file)==stamp && File.ReadAllBytes(file).SequenceEqual(data);
        }
    }

    [STAThread] static int Main(string[] args) {
        using(var scratch=new TestScratch())
        try{
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // Keep the separate -native, -preview and -sample.md fixtures
            // outside the launcher's data folder but inside this run's tree.
            var root=Path.Combine(scratch.CreateRoot(),"launcher");
            Directory.CreateDirectory(root);
            Environment.SetEnvironmentVariable("CODEX_HOME",root+"-native");
            Environment.SetEnvironmentVariable("CODEX_SQLITE_HOME",null);
            var asm=Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"AIWhaleLauncher.exe"));
            asm.GetType("AIWhale.IO").GetField("Root",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,root);
            asm.GetType("AIWhale.HistorySources").GetField("DefaultRoots",BindingFlags.Static|BindingFlags.NonPublic)
                .SetValue(null,new Func<System.Collections.Generic.IEnumerable<string>>(()=>new string[0]));
            bool portable=(bool)asm.GetType("AIWhale.Updates").GetProperty("IsPortable",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null,null);
            if(portable!=(args[0]=="portable")) throw new Exception("Package kind mismatch");
            var form=(Form)Activator.CreateInstance(asm.GetType("AIWhale.MainForm"),
                BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{false},null);
            // A live update check can render the real (official) tab over
            // LauncherSheets' synthetic relay state between two WebView calls.
            // Exercise the updater with UpdateProgress's local fixture instead.
            var prefs=form.GetType().GetField("prefs",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(form);
            prefs.GetType().GetProperty("manualUpdates").SetValue(prefs,true,null);
            form.ShowInTaskbar=false;
            form.StartPosition=FormStartPosition.Manual;
            form.Location=new Point(-9000,-9000);
            var view=form.Controls[0];
            var tick=new Timer{Interval=550};
            var count=0;
            bool ok=false,firstRelay=false;
            tick.Tick+=async (s,e)=>{
                tick.Stop();
                try{
                    var core=view.GetType().GetProperty("CoreWebView2").GetValue(view,null);
                    if(core!=null){
                        Func<string,Task<string>> js=x=>(Task<string>)core.GetType().GetMethod("ExecuteScriptAsync").Invoke(core,new object[]{x});
                        if(!firstRelay){
                            firstRelay=await js("(()=>{const f=x=>document.getElementById('wl-'+x);"+
                                "if(!f('relay')||!f('relay').offsetWidth||f('direct').disabled||f('relay').getAttribute('aria-pressed')!=='true'||"+
                                "f('launch-label').textContent!=='使用浏览器登录'||f('relay').offsetLeft>=f('direct').offsetLeft)return false;"+
                                "f('direct').click();return true})()")=="true";
                            if(firstRelay)Console.WriteLine("First launch AI Whale left, manually select official right PASS");
                        }else if(await js("!!document.querySelector('#wl-list .wl-profile:enabled')")=="true"){
                            bool firstDark=await js("document.getElementById('wl-app').dataset.theme==='dark' && document.documentElement.classList.contains('dark')")=="true";
                            Console.WriteLine("First launch dark theme "+(firstDark?"PASS":"FAIL"));
                            var checkedProgram=await js("(()=>{const f=x=>document.getElementById('wl-'+x);"+
                                "if(f('program').hidden||!f('route').textContent.includes('官方'))return false;"+
                                "f('install').click();const row=f('program-list').querySelector('.wl-program-row[data-status=active]');"+
                                "const ready=!!row&&row.textContent.includes(f('program-version').textContent)&&!!row.querySelector('.wl-program-path');"+
                                "f('close-installer').click();return ready})()");
                            bool sheets=await LauncherSheets(form,js);
                            Console.WriteLine("first-group guidance, home mascot, colored tiers, image models and account sheets WebView2 "+(sheets?"PASS":"FAIL"));
                            await js("document.getElementById('wl-theme').click();document.getElementById('wl-open-tools').click()");
                            await Task.Delay(250);
                            ok=firstDark && sheets && checkedProgram=="true" && await js("document.getElementById('wl-app').dataset.theme==='light' && !document.getElementById('wl-tools').hidden && document.getElementById('wl-open-history')!==null && !!document.getElementById('wl-shared-restore')")=="true";
                            if(ok){
                                ok=await UpdateProgress(form,js);
                                Console.WriteLine("inline launcher update, whale mosaic at 50 percent and native cancel WebView2 "+(ok?"PASS":"FAIL"));
                            }
                            if(ok && portable){
                                ok=await Market(js,root);
                                Console.WriteLine("portable marketplace scan, rescan and cancel WebView2 "+(ok?"PASS":"FAIL"));
                            }
                            if(ok && portable){
                                ok=await Export(form,js,root);
                                Console.WriteLine("portable Markdown export WebView2 "+(ok?"PASS":"FAIL"));
                            }
                            form.Close();return;
                        }
                    }
                }catch(Exception ex){Console.WriteLine(ex.GetType().Name);}
                if(++count>25)form.Close();else tick.Start();
            };
            tick.Start();
            Application.Run(form);
            tick.Dispose();
            Console.WriteLine(args[0]+" WebView2 window "+(ok?"PASS":"FAIL"));
            if(portable){
                var preview=Preview(asm,root+"-preview");
                Console.WriteLine("portable read-only project preview WebView2 "+(preview?"PASS":"FAIL"));
                ok=ok && preview;
            }
            return ok?0:1;
        }catch(Exception e){Console.WriteLine(e.GetType().Name+" "+e.Message);return 1;}
    }
}
