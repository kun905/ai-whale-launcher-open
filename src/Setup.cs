using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AIWhale {
    internal sealed partial class MainForm {
        bool probing=true;
        string probeIssue="",visibleStamp="",lastScan="";
        bool Ready {get{return desktop.Version!=null && visibleStamp!="";}}
        float displayScale;

        // WebView2 lays out in logical pixels. Keep the native frame, taskbar
        // and margins inside the monitor where the launcher is opened.
        internal static Size WindowFit(Size work,Size frame,float scale,bool minimum){
            int width=Math.Max(1,work.Width-frame.Width-16);
            int height=Math.Max(1,work.Height-frame.Height-16);
            bool wide=height/scale<625 && width/scale>=760;
            int w=minimum?352:wide?848:552;
            int h=minimum?412:wide?564:736;
            return new Size(Math.Min(width,(int)Math.Round(w*scale)),Math.Min(height,(int)Math.Round(h*scale)));
        }
        void SizeForDisplay(){
            AutoScaleMode=AutoScaleMode.None;
            StartPosition=FormStartPosition.Manual;
            var screen=Screen.FromPoint(Cursor.Position).WorkingArea;
            using(var g=Graphics.FromHwnd(IntPtr.Zero))displayScale=g.DpiX/96f;
            var frame=SizeFromClientSize(Size.Empty);
            MinimumSize=SizeFromClientSize(WindowFit(screen.Size,frame,displayScale,true));
            ClientSize=WindowFit(screen.Size,frame,displayScale,false);
            Location=new Point(screen.Left+(screen.Width-Width)/2,screen.Top+(screen.Height-Height)/2);
        }
        internal static StoreApp Pick(StoreApp msix,StoreApp portable,string choice){
            if(choice=="portable" && portable.Version!=null)return portable;
            if(msix.Version!=null)return msix;
            return portable;
        }
        async Task InspectChange(){
            if(busy || IsDisposed)return;
            busy=true;
            try{
                if(await Probe(false,null) && Ready)await ResumeAccount();
            }catch(Exception){if(!IsDisposed)Tip("未能确认 Codex 安装，请重新检测。");}
            finally{busy=false;Render();}
        }
        async Task ResumeAccount(){
            if(!Ready || IsDisposed)return;
            provider=Provider.LegacyState();
            if(prefs.mode=="relay" && hasSession){
                try {await Fetch();}catch(Notice e){Tip(e.Message);}
            }else await CheckOfficial();
        }
        async Task<bool> Probe(bool force,string choice){
            var msix=findRegistered();
            var portable=findPortable();
            var stamp=msix.Version+":"+msix.Stamp()+"|"+portable.Version+":"+portable.Stamp();
            if(!force && lastScan==stamp)return false;
            lastScan=stamp;
            var candidate=Pick(msix,portable,choice??prefs.channel);
            if(choice!=null && (candidate.Version==null || candidate.Portable!=(choice=="portable"))){
                lastScan="";
                throw new Notice("尚未检测到这个版本，请完成安装后重新检测。");
            }
            probing=true;probeIssue="";Render();
            try{
                if(candidate.Version!=null){
                    var initial=candidate.Stamp();
                    await Task.Run(()=>candidate.CheckReady());
                    if(candidate.Stamp()!=initial)throw new Notice("安装文件已更新，请重新检测。");
                }
                if(IsDisposed)return false;
                installed=msix;unpacked=portable;
                desktop=candidate;visibleStamp=candidate.Stamp();signedHome=null;
                if(choice!=null && Ready){prefs.channel=choice;prefs.Save();}
            }catch(Exception ex){
                probeIssue=ex is Notice?ex.Message:"无法运行此版本的 Codex，请检查安装或换一个版本。";
                if(!Ready || desktop.Stamp()!=visibleStamp || desktop.PathName==candidate.PathName){
                    desktop=new StoreApp();visibleStamp="";signedHome=null;
                    installed=candidate.Portable?msix:new StoreApp();
                    unpacked=candidate.Portable?new StoreApp():portable;
                }
                if(choice!=null)throw new Notice(probeIssue);
            }finally{
                probing=false;
                if(!IsDisposed){installWatch.Enabled=!Ready;Render();}
            }
            return true;
        }
        async Task Recheck(){
            await Probe(true,null);
            if(Ready){await ResumeAccount();Tip("已确认 Codex 可用。");}
            else if(probeIssue=="")Tip("尚未检测到 Codex。请选择安装方式。");
        }
        async Task InstallDesktop(string route){
            if(route!="msix" && route!="portable" && route!="store" && route!="local-msix" && route!="local-portable")return;
            bool portable=route.EndsWith("portable",StringComparison.Ordinal);
            var current=portable?unpacked:installed;
            string local=null;
            if(route.StartsWith("local-",StringComparison.Ordinal)){
                using(var picker=new OpenFileDialog{Title="选择官方 x64 MSIX 安装包",Filter="Windows 应用包 (*.msix)|*.msix",CheckFileExists=true,Multiselect=false,RestoreDirectory=true}){
                    if(picker.ShowDialog(this)!=DialogResult.OK)return;
                    local=picker.FileName;
                }
            }
            using(var cancel=new CancellationTokenSource()){
                packageTask=cancel;
                probeIssue="";
                bool installing=true;
                var progress=new Progress<PackageStep>(v=>{
                    if(installing && packageTask==cancel && !IsDisposed){
                        packageProgress=v;
                        Send("progress",v);
                    }
                });
                packageProgress=route=="store"?new PackageStep("install","正在等待 Microsoft Store 完成安装",false):
                    new PackageStep("prepare","正在准备安装");
                Render();
                try{
                    string message;
                    if(route=="store")message=await Task.Run(()=>StoreApp.InstallOrUpdate(current.Version!=null));
                    else message=await Task.Run(()=>Packages.Install(portable,current.Version,local,cancel.Token,progress));
                    installing=false;
                    packageProgress=new PackageStep("check","正在确认桌面端和命令行程序可用",false);
                    Render();
                    if(route=="store" && findRegistered().Version==null){
                        Tip(message);
                        return;
                    }
                    await Probe(true,portable?"portable":"msix");
                    Tip(message);
                    await ResumeAccount();
                }finally{
                    installing=false;
                    packageTask=null;packageProgress=null;Render();
                }
            }
        }
    }
}
