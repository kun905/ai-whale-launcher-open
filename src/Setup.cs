using System;
using System.Drawing;
using System.IO;
using System.Linq;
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
        static void CheckInstallation(StoreApp candidate){
            var initial=candidate.Stamp();
            var bundled=candidate.CLI;
            candidate.CheckReady();
            if(candidate.SeparateCli && bundled!=candidate.CLI){
                initial=candidate.Stamp();
                Packages.RequireTrusted(candidate);
            }
            if(candidate.Stamp()!=initial)throw new Notice("安装文件已更新，请重新检测。");
        }
        async Task SelectDesktop(string kind){
            if(kind!="file" && kind!="folder")return;
            var path=LocalPicker.Desktop(this,kind=="file");
            if(path==null)return;
            probing=true;Render();
            try{
                var selected=await Task.Run(()=>Packages.ResolveSelected(path));
                if(selected==null)throw new Notice("未找到完整的 Codex 桌面端。请选择 ChatGPT.exe、Codex.exe 或包含 resources 的应用文件夹。");
                if(Packages.SameDesktop(selected,installed))selected=installed;
                else if(Packages.SameDesktop(selected,unpacked))selected=unpacked;
                await Task.Run(()=>CheckInstallation(selected));
                if(IsDisposed)return;
                var oldChannel=prefs.channel;
                var oldPath=prefs.desktopPath;
                try{
                    prefs.channel=selected.Channel;
                    if(selected.External)prefs.desktopPath=selected.PathName;
                    prefs.Save();
                }catch{prefs.channel=oldChannel;prefs.desktopPath=oldPath;throw;}
                if(selected.External)localDesktop=selected;
                desktop=selected;visibleStamp=selected.Stamp();
                signedHome=null;lastScan="";probeIssue="";deploymentIssue=null;
                Send("installed",selected.Channel);
                Tip("已识别并记住 "+Path.GetFileName(selected.PathName)+"，无需重新安装。");
            }catch(Notice e){Send("locate-error",e.Message);return;}
            catch(Exception){Send("locate-error","无法读取所选程序，请确认路径与访问权限。");return;}
            finally{
                probing=false;
                if(!IsDisposed){installWatch.Enabled=!Ready;Render();}
            }
            if(!IsDisposed)await ResumeAccount();
        }
        async Task<bool> Probe(bool force,string choice){
            if(force){probing=true;probeIssue="";Render();}
            try{
                var favorite=prefs.desktopPath;
                var found=await Task.Run(()=>{
                    var pkg=findRegistered();
                    return new[]{pkg,findPortable(),autoDiscovery?Packages.FindLocal(favorite,pkg):new StoreApp()};
                });
                if(IsDisposed)return false;
                var stamp=String.Join("|",found.Select(x=>x.Version+":"+x.Stamp()));
                if(!force && lastScan==stamp)return false;
                lastScan=stamp;
                string preferred=choice??prefs.channel;
                if(choice!=null && !found.Any(x=>x.Version!=null && x.Channel==choice)){
                    lastScan="";
                    throw new Notice("尚未检测到这个版本，请完成安装后重新检测。");
                }
                if(!force){probing=true;probeIssue="";Render();}
                StoreApp active=null;
                var choices=found.Where(x=>x.Version!=null && (choice==null || x.Channel==choice))
                    .OrderBy(x=>x.Channel==preferred?0:1).ToArray();
                foreach(var candidate in choices){
                    try{
                        await Task.Run(()=>CheckInstallation(candidate));
                        active=candidate;
                        break;
                    }catch(Exception ex){
                        probeIssue=ex is Notice?ex.Message:"无法运行此版本的 Codex，请检查安装或换一个版本。";
                        if(choice!=null){lastScan="";throw new Notice(probeIssue);}
                        found[Array.IndexOf(found,candidate)]=new StoreApp();
                    }
                }
                if(IsDisposed)return false;
                if(active!=null && choice!=null){
                    var old=prefs.channel;
                    try{prefs.channel=active.Channel;prefs.Save();}catch{prefs.channel=old;throw;}
                }
                installed=found[0];unpacked=found[1];localDesktop=found[2];
                desktop=active??new StoreApp();visibleStamp=desktop.Stamp();signedHome=null;
                if(Ready){probeIssue="";deploymentIssue=null;}
                return true;
            }finally{
                probing=false;
                if(!IsDisposed){installWatch.Enabled=!Ready;Render();}
            }
        }
        async Task Recheck(){
            await Probe(true,null);
            if(Ready){Send("installed",desktop.Channel);await ResumeAccount();Tip("已确认 Codex 可用。");}
            else if(probeIssue=="")Tip("可选择已有的 Codex 程序或文件夹，也可重新安装。");
        }
        async Task InstallDesktop(string route){
            if(route!="msix" && route!="portable" && route!="store" && route!="local-msix" && route!="local-portable" && route!="system" && route!="retry")return;
            bool portable=route.EndsWith("portable",StringComparison.Ordinal);
            var current=portable?unpacked:installed;
            if(!portable && current.PackageName!="OpenAI.Codex")current=new StoreApp();
            string local=null;
            if(route.StartsWith("local-",StringComparison.Ordinal)){
                using(var picker=new OpenFileDialog{Title="选择官方 x64 MSIX 安装包",Filter="Windows 应用包 (*.msix)|*.msix",CheckFileExists=true,Multiselect=false,RestoreDirectory=true}){
                    if(picker.ShowDialog(this)!=DialogResult.OK)return;
                    local=picker.FileName;
                }
            }
            using(var cancel=new CancellationTokenSource()){
                packageTask=cancel;deploymentIssue=null;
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
                    if(route=="system"){
                        await Task.Run(()=>Packages.SystemInstaller());
                        Tip("请在 Windows 应用安装程序中确认。完成后可点「重新检测」。");
                        return;
                    }
                    if(route=="retry")message=await Task.Run(()=>Packages.ContinueDeployment(Packages.PendingVersion(),cancel.Token,progress));
                    else if(route=="store")message=await Task.Run(()=>StoreApp.InstallOrUpdate(current.Version!=null));
                    else message=await Task.Run(()=>Packages.Install(portable,current.Version,local,cancel.Token,progress));
                    installing=false;
                    packageProgress=new PackageStep("check","正在确认桌面端和命令行程序可用",false);
                    Render();
                    if(route=="store" && (await Task.Run(()=>findRegistered())).Version==null){
                        Tip(message);
                        return;
                    }
                    await Probe(true,portable?"portable":"msix");
                    Send("installed",desktop.Channel);
                    Tip(message);
                    await ResumeAccount();
                }catch(Notice e){
                    if(!portable && route!="store" && Packages.HasPending){
                        deploymentIssue=e.Message;
                        Send("install-error",e.Message);
                    }else throw;
                }finally{
                    installing=false;
                    packageTask=null;packageProgress=null;Render();
                }
            }
        }
    }
}
