// SPDX-License-Identifier: AGPL-3.0-only
// Test harness only. Local dialog messages never target another application.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
namespace AIWhale {
    static class ConsentLifecycle {
        const string Scene="测试镜头：清晨海面，帆船从远处驶过。";
        static string mode;
        static CancellationTokenSource stop;
        static Exception fault;
        static int opened;
        static bool counted;
        static void Need(bool condition,string where){
            if(!condition)throw new InvalidOperationException(where);
        }
        static IEnumerable<Control> Children(Control parent){
            foreach(Control c in parent.Controls){
                yield return c;
                foreach(var child in Children(c))yield return child;
            }
        }
        static void Key(Form dialog,Keys key){
            // Exercise WinForms dialog routing directly. Never send global keys.
            var m=typeof(Form).GetMethod("ProcessDialogKey",BindingFlags.Instance|BindingFlags.NonPublic);
            Need((bool)m.Invoke(dialog,new object[]{key}),"key routing "+key);
        }
        internal static void Observe(Form dialog){
            ++opened;
            dialog.StartPosition=FormStartPosition.Manual;
            dialog.Location=new Point(-20000,-20000);
            dialog.ShowInTaskbar=false;
            dialog.TopMost=false;
            dialog.Opacity=0;
            var watch=new System.Windows.Forms.Timer{Interval=140};
            var elapsed=Stopwatch.StartNew();
            dialog.FormClosed+=(s,e)=>{watch.Stop();watch.Dispose();};
            dialog.Shown+=(s,e)=>watch.Start();
            watch.Tick+=(s,tickEvent)=>{
                try{
                    var nodes=Children(dialog).ToArray();
                    var cancel=(Button)dialog.CancelButton;
                    var accept=nodes.OfType<Button>().Single(b=>b.DialogResult==DialogResult.OK);
                    var box=nodes.OfType<TextBox>().Single();
                    var text=String.Join("\n",nodes.OfType<Label>().Select(x=>x.Text));
                    Need(dialog.AcceptButton==null && cancel!=null && cancel.DialogResult==DialogResult.Cancel,
                        "unsafe default action");
                    Need(cancel.Focused && !accept.Focused,"initial focus");
                    Need(box.ReadOnly && box.Text==Scene && text.Contains("2.10") && text.Contains("480p") &&
                         text.Contains("16:9") && text.Contains("Seedance 2.0 Mini") && text.Contains("无声") &&
                         text.Contains("不能取消") && text.Contains("实际费用可能高于预估") &&
                         text.Contains("保存位置") && text.Contains("设备 7"),"quote display");
                    Need(accept.Text=="确认并提交" && cancel.Text.StartsWith("取消"),"buttons");
                    if(mode=="timeout" && elapsed.Elapsed.TotalSeconds<98){
                        if(elapsed.Elapsed.TotalSeconds>3 && !cancel.Text.Contains("90"))counted=true;
                        return;
                    }
                    watch.Stop();
                    switch(mode){
                        case "enter": Key(dialog,Keys.Enter);break;
                        case "escape":Key(dialog,Keys.Escape);break;
                        case "close":dialog.Close();break;
                        case "cancel":cancel.PerformClick();break;
                        case "interrupt":stop.Cancel();break;
                        case "interrupt-ok":stop.Cancel();accept.PerformClick();break;
                        case "offline-positive":accept.PerformClick();break;
                        default:throw new InvalidOperationException("timer did not close");
                    }
                }catch(Exception e){
                    fault=e;watch.Stop();dialog.DialogResult=DialogResult.Cancel;dialog.Close();
                }
            };
        }
        [STAThread]
        static int Main(string[] args){
            try{
                Need(args.Length==1 && (args[0]=="quick" || args[0]=="full"),"test arguments");
                Need(Environment.UserInteractive,"interactive Windows user required");
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                var input=VideoInput.Parse(new Dictionary<string,object>{{"prompt",Scene}},VideoPolicy.Models,false);
                var quote=new VideoQuote{model=input.Model,duration=4,ratio="16:9",resolution="480p",generate_audio=false,
                    hold_balance=2.10m,balance=17.80m,device_id=7,group_id=33,Destination=@"D:\测试项目\videos"};
                quote.Verify(input,7,33);
                int accepts=0;
                foreach(string item in new[]{"already-cancelled","cancel","escape","enter","close","interrupt",
                                            "interrupt-ok","offline-positive","timeout"}){
                    if(item=="timeout" && args[0]=="quick")continue;
                    mode=item;counted=false;fault=null;opened=0;
                    using(stop=new CancellationTokenSource()){
                        if(mode=="already-cancelled")stop.Cancel();
                        var start=Stopwatch.StartNew();
                        bool ok=VideoConsent.Ask(input,quote,stop.Token);
                        if(fault!=null)throw fault;
                        Need(opened==(mode=="already-cancelled"?0:1),"dialog count");
                        Need(ok==(mode=="offline-positive"),"wrong consent result");
                        if(ok)++accepts;
                        if(mode=="timeout")Need(counted && start.Elapsed.TotalSeconds>=89.8 && start.Elapsed.TotalSeconds<=97,"real timeout");
                        Need(Application.OpenForms.Count==0,"modal window leak");
                        Console.WriteLine("PASS "+mode+" result="+ok+" milliseconds="+start.ElapsedMilliseconds);
                    }
                }
                Need(accepts==1,"positive control");
                Console.WriteLine("PASS scoped WinForms dialog only. No API or order method called.");
                return 0;
            }catch(Exception e){Console.WriteLine("FAIL "+mode+" "+e.GetType().Name+" "+e.Message);return 1;}
        }
    }
}