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
            int w=minimum?560:1010;
            int h=minimum?570:740;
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
            if(prefs.mode=="relay")StartUsageRefresh();
            else await CheckOfficial();
        }
        ProgramChoices programs=new ProgramChoices(new Installation[0],null,null,null);
        void ApplyPrograms(ProgramChoices choices){
            programs=choices;
            installed=choices.ProgramFor("msix");
            if(!CodexUpdates.Managed(installed)){
                var stable=CodexUpdates.FindUpdated(choices,"msix",null);
                installed=stable==null?new StoreApp():stable.App;
            }
            unpacked=choices.ProgramFor("portable");
            localDesktop=choices.ProgramFor("local");
            desktop=choices.Active==null?new StoreApp():choices.Active.App;
            visibleStamp=choices.Active==null?"":choices.Active.ValidatedStamp;
            codexUpdates.Bind(programs,installed,unpacked);
            probeIssue=choices.Issue;
            ResetOfficial();
            historyChoices=null;
            if(Ready)deploymentIssue=null;
            installWatch.Enabled=!Ready && !choices.AnyValid;
        }
        void ShowInstallation(string key){
            var item=programs.Find(key);
            if(String.IsNullOrWhiteSpace(item.PathName))throw new Notice("未能读取此程序的位置。");
            var home=SharedConfig.Home(false);
            MessageBox.Show(this,"程序位置\r\n"+item.PathName+"\r\n\r\n对话和项目的数据目录\r\n"+home+
                "\r\n\r\n更换程序不会搬动记录。路径可能包含私人信息，请勿转发。",
                "Codex 本机位置",MessageBoxButtons.OK,MessageBoxIcon.Information);
        }
        async Task ChooseInstallation(Installation selected){
            var priorPath=desktop.PathName;
            ProgramChoices.Verify(selected);
            await Task.Run(()=>Packages.RequireTrusted(selected.App));
            if(IsDisposed)return;
            programs.Choose(selected,prefs);
            ApplyPrograms(programs);
            lastScan="";
            Send("installed",desktop.Channel);
            Tip("已记住 "+Path.GetFileName(desktop.PathName)+" "+desktop.Version+"，下次启动生效。");
            await AfterProgramChoice(priorPath);
        }
        async Task AfterProgramChoice(string priorPath){
            if(!Ready || String.Equals(priorPath,desktop.PathName,StringComparison.OrdinalIgnoreCase)){
                await ResumeAccount();
                return;
            }
            provider=Provider.LegacyState();
            if(prefs.mode=="relay")await RefreshUsage();
            else await CheckOfficial();
            await LaunchOrOffer("已选择另一个 Codex 版本。重启后将使用所选程序。");
        }
        async Task SelectDesktop(string kind){
            if(kind!="file" && kind!="folder")return;
            var path=LocalPicker.Desktop(this,kind=="file");
            if(path==null)return;
            probing=true;Render();
            Installation selected;
            try{
                var located=await Task.Run(()=>Installations.Selected(path));
                if(IsDisposed)return;
                selected=programs.Match(located);
            }catch(Notice e){Send("locate-error",e.Message);return;}
            catch(Exception){Send("locate-error","无法读取所选程序，请确认路径与访问权限。");return;}
            finally{
                probing=false;
                if(!IsDisposed)Render();
            }
            await ChooseInstallation(selected);
        }
        async Task<bool> Probe(bool force,string choice,string expectedVersion=null,bool managedOnly=false){
            if(force){probing=true;probeIssue="";Render();}
            try{
                string preferred=prefs.channel,path=prefs.PreferredProgram,favorite=prefs.desktopPath;
                var choices=await Task.Run(()=>{
                    var found=Installations.Scan(findRegistered,findPortable,autoDiscovery,favorite,preferred,path);
                    return new ProgramChoices(found.Items,found.Active,preferred,path);
                });
                if(IsDisposed)return false;
                if(!force && lastScan==choices.Stamp)return false;
                lastScan=choices.Stamp;
                if(choice!=null){
                    var selected=!managedOnly?choices.ForChannel(choice):
                        CodexUpdates.FindUpdated(choices,choice,expectedVersion);
                    if(selected==null){
                        ApplyPrograms(choices);
                        if(expectedVersion!=null)throw new Notice("尚未检测到已确认的 Codex 新版。请重新检测并核对启动版本。");
                        throw new Notice("尚未检测到可用的这个版本，请核对程序列表。");
                    }
                    choices.Choose(selected,prefs);
                }
                ApplyPrograms(choices);
                return true;
            }finally{
                probing=false;
                if(!IsDisposed)installWatch.Enabled=!Ready && !programs.AnyValid;
            }
        }
        async Task Recheck(){
            await Probe(true,null);
            if(Ready){Send("installed",desktop.Channel);await ResumeAccount();Tip("已确认 Codex 可用。");}
            else if(probeIssue=="")Tip("可选择已有的 Codex 程序或文件夹，也可重新安装。");
        }
        async Task InstallDesktop(string route,string expectedVersion=null,Packages.Remote confirmed=null){
            if(route!="msix" && route!="portable" && route!="store" && route!="local-msix" && route!="local-portable" && route!="system" && route!="retry")return;
            bool portable=route.EndsWith("portable",StringComparison.Ordinal);
            var current=portable?unpacked:installed;
            if(!portable && current.PackageName!="OpenAI.Codex")current=new StoreApp();
            if((route=="msix" || route=="portable") && current.Version!=null && expectedVersion==null){
                await CheckCodex(true);
                return;
            }
            string local=null;
            if(route.StartsWith("local-",StringComparison.Ordinal)){
                using(var picker=new OpenFileDialog{Title="选择官方 x64 MSIX 安装包",Filter="Windows 应用包 (*.msix)|*.msix",CheckFileExists=true,Multiselect=false,RestoreDirectory=true}){
                    if(picker.ShowDialog(this)!=DialogResult.OK)return;
                    local=picker.FileName;
                }
            }
            codexUpdates.Reset();
            using(var cancel=new CancellationTokenSource()){
                packageTask=cancel;deploymentIssue=null;
                probeIssue="";
                bool installing=true;
                Notice registrationError=null;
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
                    else message=await Task.Run(()=>Packages.Install(portable,current.Version,local,cancel.Token,progress,expectedVersion,confirmed));
                    installing=false;
                    packageProgress=new PackageStep("check","正在确认桌面端和命令行程序可用",false);
                    Render();
                    if(route=="store" && (await Task.Run(()=>findRegistered())).Version==null){
                        Tip(message);
                        return;
                    }
                    await Probe(true,portable?"portable":"msix",expectedVersion,true);
                    Send("installed",desktop.Channel);
                    await ResumeAccount();
                    if(expectedVersion!=null)Send("codex-updated",desktop.Version);
                    else Tip(message);
                }catch(OperationCanceledException){
                    if(!cancel.IsCancellationRequested)throw;
                    Tip(expectedVersion==null?"已取消安装 Codex。":"已取消更新，原有 Codex 版本仍可使用。");
                }catch(Notice e){
                    if(portable || route=="store" || !Packages.HasPending)throw;
                    registrationError=e;
                }finally{
                    installing=false;
                    packageTask=null;packageProgress=null;Render();
                }
                if(registrationError!=null){
                    if(expectedVersion!=null && !await Task.Run(()=>MatchesPending(expectedVersion)))throw registrationError;
                    deploymentIssue=registrationError.Message;
                    Send("install-error",deploymentIssue);
                }
            }
        }
        static bool MatchesPending(string version){
            try{return Packages.PendingVersion()==version;}catch{return false;}
        }
    }
}
