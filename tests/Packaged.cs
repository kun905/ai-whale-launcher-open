using System;
using System.Reflection;
using System.IO;
using System.Windows.Forms;
using System.Threading.Tasks;
using System.Drawing;

// Runs only the freshly built launcher window in a clean test directory.
internal static class Packaged {
    [STAThread] static int Main(string[] args) {
        try{
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var root=Path.Combine(Path.GetTempPath(),"whale-qa-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            Environment.SetEnvironmentVariable("CODEX_HOME",root+"-native");
            var asm=Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"AIWhaleLauncher.exe"));
            asm.GetType("AIWhale.IO").GetField("Root",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,root);
            bool portable=(bool)asm.GetType("AIWhale.Updates").GetProperty("IsPortable",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null,null);
            if(portable!=(args[0]=="portable")) throw new Exception("Package kind mismatch");
            var form=(Form)Activator.CreateInstance(asm.GetType("AIWhale.MainForm"),true);
            form.ShowInTaskbar=false;
            form.StartPosition=FormStartPosition.Manual;
            form.Location=new Point(-9000,-9000);
            var view=form.Controls[0];
            var tick=new Timer{Interval=550};
            var count=0;
            bool ok=false;
            tick.Tick+=async (s,e)=>{
                tick.Stop();
                try{
                    var core=view.GetType().GetProperty("CoreWebView2").GetValue(view,null);
                    if(core!=null){
                        Func<string,Task<string>> js=x=>(Task<string>)core.GetType().GetMethod("ExecuteScriptAsync").Invoke(core,new object[]{x});
                        if(await js("!!document.querySelector('#wl-list .wl-profile')")=="true"){
                            await js("document.getElementById('wl-theme').click();document.getElementById('wl-open-tools').click()");
                            await Task.Delay(250);
                            ok=await js("document.getElementById('wl-app').dataset.theme==='dark' && !document.getElementById('wl-tools').hidden && document.getElementById('wl-open-history')!==null && !!document.getElementById('wl-shared-restore')")=="true";
                            form.Close();return;
                        }
                    }
                }catch(Exception ex){Console.WriteLine(ex.GetType().Name);}
                if(++count>25)form.Close();else tick.Start();
            };
            tick.Start();
            Application.Run(form);
            Console.WriteLine(args[0]+" WebView2 window "+(ok?"PASS":"FAIL"));
            return ok?0:1;
        }catch(Exception e){Console.WriteLine(e.GetType().Name+" "+e.Message);return 1;}
    }
}
