using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using Tomlyn.Model;

namespace AIWhale {
    internal sealed partial class StoreApp {
        internal string Version, PathName, CLI;
        internal bool Portable,External,SeparateCli;
        internal string Channel {get{return External?"local":Portable?"portable":"msix";}}
        internal string PackageName;
        internal const string Family="OpenAI.Codex_2p2nqsd0c76g0";
        internal const string StoreURL="ms-windows-store://pdp/?ProductId=9PLM9XGG6VKS";
        internal const string StoreWeb="https://get.microsoft.com/installer/download/9PLM9XGG6VKS";
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int GetPackagesByPackageFamily(string packageFamilyName,ref uint count,[Out]IntPtr[] names,ref uint bufferLength, IntPtr buffer);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int GetPackagePathByFullName(string fullName,ref uint length,StringBuilder path);

        internal static StoreApp Find(string channel=null) {
            var msix=FindPackage();
            if(channel!="portable" && channel!="local" && msix.Version!=null)return msix;
            var portable=Packages.Portable();
            return portable.Version!=null?portable:msix;
        }
        internal string Stamp(){
            if(Version==null || PathName==null || CLI==null)return "";
            try {
                string stamp=PathName+"|"+Version+"|"+CLI;
                var resources=SeparateCli?Path.Combine(Path.GetDirectoryName(PathName),"resources"):Path.GetDirectoryName(CLI);
                foreach(string file in new[]{PathName,CLI,Path.Combine(resources,"app.asar")}){
                    var info=new FileInfo(file);
                    if(!info.Exists || info.Length==0)return "";
                    stamp+="|"+info.Length+":"+info.LastWriteTimeUtc.Ticks;
                }
                return stamp;
            }catch{return "";}
        }
        internal void CheckReady(){
            try{CheckCurrent();return;}
            catch(Exception){
                if(Portable || SeparateCli || String.IsNullOrEmpty(PackageName))throw;
                var secondary=Packages.DesktopCli();
                if(secondary==null || String.Equals(CLI,secondary,StringComparison.OrdinalIgnoreCase))throw;
                string previous=CLI;
                CLI=secondary;SeparateCli=true;
                try{CheckCurrent();}
                catch{CLI=previous;SeparateCli=false;throw;}
            }
        }
        void CheckCurrent(){
            if(Stamp()=="")throw new Notice("Codex 文件不完整，请重新安装或选择另一个版本。");
            Packages.RequireTrusted(this);
            var home=IO.Data("Check");
            Directory.CreateDirectory(home);
            var info=Isolated(CLI,"--version",home);
            info.CreateNoWindow=info.RedirectStandardOutput=info.RedirectStandardError=true;
            using(var process=Process.Start(info)){
                var result=process.StandardOutput.ReadToEndAsync();
                var errors=process.StandardError.ReadToEndAsync();
                if(!process.WaitForExit(12000)){
                    try{process.Kill();}catch{}
                    throw new Notice("Codex 检测超时，请稍后重新检测。");
                }
                if(process.ExitCode!=0 || !Task.WaitAll(new Task[]{result,errors},2000) ||
                   !Regex.IsMatch(result.Result,@"(?im)^\s*codex(?:-cli)?\s+\d+\.\d+"))
                    throw new Notice("Codex 命令行程序无法运行，请重新安装或切换版本。");
            }
        }
        static StoreApp Registered(string family) {
            uint count=0,size=0;
            int status=GetPackagesByPackageFamily(family,ref count,null,ref size,IntPtr.Zero);
            var app=new StoreApp();
            if(status!=122 || count==0 || size>65536 || count>64)return app;
            IntPtr buffer=Marshal.AllocHGlobal((int)size*2);
            try {
                var names=new IntPtr[count];
                if(GetPackagesByPackageFamily(family,ref count,names,ref size,buffer)!=0)return app;
                foreach(var ptr in names) {
                    var full=Marshal.PtrToStringUni(ptr);
                    var identity=family.Split('_')[0];
                    var match=Regex.Match(full??"",@"\A"+Regex.Escape(identity)+@"_([0-9.]+)_(x64|arm64|x86)__2p2nqsd0c76g0\z",RegexOptions.IgnoreCase);
                    if(!match.Success)continue;
                    uint n=32768;
                    var path=new StringBuilder((int)n);
                    if(GetPackagePathByFullName(full,ref n,path)!=0)continue;
                    var found=Packages.InstalledAt(path.ToString(),match.Groups[1].Value,identity);
                    if(found!=null && (app.Version==null || Packages.Numeric(found.Version)>Packages.Numeric(app.Version)))app=found;
                }
                return app;
            } finally { Marshal.FreeHGlobal(buffer); }
        }
        internal static bool Running() {
            foreach(string name in new string[]{"ChatGPT","Codex","ChatGPT (Beta)"}) {
                foreach(var proc in Process.GetProcessesByName(name)){
                    using(proc){
                        try {
                            string path=proc.MainModule.FileName;
                            if((path.IndexOf(@"\OpenAI.Codex_",StringComparison.OrdinalIgnoreCase)>=0 ||
                                path.StartsWith(Packages.Root+"\\",StringComparison.OrdinalIgnoreCase) ||
                                File.Exists(Path.Combine(Path.GetDirectoryName(path),"resources","codex.exe"))) &&
                                path.IndexOf(@"\resources\",StringComparison.OrdinalIgnoreCase)<0) return true;
                        } catch(Exception) { if(proc.MainWindowHandle!=IntPtr.Zero)return true; }
                    }
                }
            }
            return false;
        }
        internal static void RequireClosed() {
            if(Running())throw new Notice("请先保存任务，完全退出 Codex 桌面端，再回来启动。不会强制关闭正在运行的任务。");
        }
        internal static void OpenURL(string url) {
            // Only callers with fixed destinations and validated pairing tickets.
            if(!new[]{StoreURL,StoreWeb,Build.Source,Net.Site+"/purchase",Net.Site+"/launcher",Updates.Releases}.Contains(url)
                && !Regex.IsMatch(url,@"\Ahttps://sub\.aigcwhale\.top/launcher\?ticket=[0-9a-f]{64}\.[0-9]{10}\.[a-zA-Z0-9_-]{43}\z"))
                throw new Notice("已阻止未知链接。");
            Process.Start(new ProcessStartInfo(url){ UseShellExecute=true });
        }
        internal static void Store() {
            try{OpenURL(StoreURL);}catch{OpenURL(StoreWeb);}
        }
        internal static string InstallOrUpdate(bool updating) {
            string winget=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Microsoft","WindowsApps","winget.exe");
            if(!File.Exists(winget)){Store();return "请在 Microsoft Store 完成安装或更新。";}
            if(updating) RequireClosed();
            try{
                var args=(updating?"upgrade":"install")+" --id 9PLM9XGG6VKS --exact -s msstore --accept-source-agreements --accept-package-agreements --disable-interactivity";
                using(var p=Process.Start(new ProcessStartInfo(winget,args){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.SystemDirectory})){
                    if(!p.WaitForExit(300000))return "Windows 仍在处理，请稍后重新检查。";
                    if(p.ExitCode==0) return updating?"Windows 已完成更新检查。":"Windows 安装命令已完成，正在核对。";
                    if(updating && unchecked((uint)p.ExitCode)==0x8A15002B)return "Microsoft Store 暂未提供更新版本。";
                }
            }catch(System.ComponentModel.Win32Exception){}
            Store();
            return "已打开 Microsoft Store，请在官方页面完成安装或更新。";
        }
        internal static ProcessStartInfo Isolated(string exe,string args,string home){
            var info=new ProcessStartInfo(exe,args){UseShellExecute=false,WorkingDirectory=Environment.SystemDirectory};
            foreach(string key in new[]{"OPENAI_API_KEY","OPENAI_BASE_URL","OPENAI_API_BASE","CODEX_API_KEY","CODEX_ACCESS_TOKEN","CODEX_CONFIG_OVERRIDES",
                "CODEX_ELECTRON_USER_DATA_PATH","CODEX_CLI_PATH","CODEX_APP_SERVER_URL","CODEX_HOME","CODEX_SQLITE_HOME","CHATGPT_BASE_URL",
                "OPENAI_ORGANIZATION","OPENAI_PROJECT","CODEX_AUTH_JSON","ELECTRON_RUN_AS_NODE","NODE_OPTIONS","NODE_PATH"})
                info.EnvironmentVariables.Remove(key);
            info.EnvironmentVariables["CODEX_HOME"]=home;
            return info;
        }
        internal ProcessStartInfo LaunchInfo(string home,string threadId=null){
            var data=Path.Combine(home,"Desktop");
            bool shared=HistorySources.IsShared(home);
            var info=Isolated(PathName,shared?"":"--user-data-dir=\""+data+"\"",home);
            if(threadId!=null){
                if(!HistorySync.ValidId(threadId))throw new Notice("对话编号无效，请重新选择。");
                // Pass the canonical deep link to the selected executable, not
                // to the system's protocol handler or a different installation.
                info.Arguments+=" \"codex://threads/"+threadId+"\"";
            }
            info.WorkingDirectory=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if(!shared)info.EnvironmentVariables["CODEX_ELECTRON_USER_DATA_PATH"]=data;
            return info;
        }
        internal void Start(string home,string threadId=null){
            if(PathName==null || !File.Exists(PathName)) throw new Notice("请先安装 Codex 桌面端。");
            var info=LaunchInfo(home,threadId);
            Process started;
            try{started=Process.Start(info);}
            catch(System.ComponentModel.Win32Exception ex){
                if(Portable || ex.NativeErrorCode!=5)throw;
                var alias=PackageAlias();
                if(alias==null)throw new Notice("Windows 拒绝直接启动商店版，请检查 Codex 应用执行别名，或选择便携版。");
                info.FileName=alias;
                started=Process.Start(info);
            }
            using(var process=started) {
                if(process!=null && !process.WaitForExit(1600))return;
                // An Electron launcher may hand off to a new GUI process.
                if(process!=null && process.ExitCode==0){
                    for(int i=0;i<12;i++){
                        if(RunningDesktops().Any(path=>String.Equals(path,PathName,StringComparison.OrdinalIgnoreCase)))return;
                        System.Threading.Thread.Sleep(250);
                    }
                }
                throw new Notice("Codex 未能启动，请完全退出已有桌面端后重试，或检查安装。");
            }
        }
    }

    internal sealed class MarketEntry {
        public string name {get;set;}
        public string root {get;set;}
    }
    internal sealed class MarketList { public MarketEntry[] marketplaces {get;set;} }
    internal sealed class Market {
        public string name {get;set;}
        public string status {get;set;}
        public bool repair {get;set;}
        public bool curated {get;set;}
        public bool ok {get;set;}
    }
    internal static class Markets {
        static string Run(string cli,string home,string arguments) {
            if(!File.Exists(cli))throw new Notice("桌面端未附带可用的 Codex CLI，请更新后重试。");
            var info=StoreApp.Isolated(cli,arguments,home);
            info.CreateNoWindow=info.RedirectStandardOutput=info.RedirectStandardError=true;
            info.StandardOutputEncoding=info.StandardErrorEncoding=Encoding.UTF8;
            info.EnvironmentVariables["GIT_TERMINAL_PROMPT"]="0";
            using(var process=Process.Start(info)){
                var output=process.StandardOutput.ReadToEndAsync();
                var errors=process.StandardError.ReadToEndAsync();
                if(!process.WaitForExit(45000)){
                    try { process.Kill(); } catch { }
                    throw new Notice("插件市场连接超时，请检查网络。");
                }
                if(process.ExitCode!=0 || !Task.WaitAll(new Task[]{output,errors},3000))
                    throw new Notice("Codex 无法完成本次操作，请检查版本、来源和网络。原有配置未被启动器删除。");
                return output.Result;
            }
        }
        static MarketEntry[] List(string cli,string home){
            var result=IO.Parse<MarketList>(Run(cli,home,"plugin marketplace list --json"));
            if(result==null || result.marketplaces==null)throw new Notice("此版本未返回有效的插件目录。");
            return result.marketplaces;
        }
        internal static bool Registered(string cli,string home){
            return List(cli,home).Any(item=>CuratedMarket.OwnEntry(home,item));
        }
        internal static List<Market> Scan(string cli,string home) {
            MarketEntry[] entries;
            bool readFailed=false;
            try{entries=List(cli,home);}
            catch(Notice){entries=new MarketEntry[0];readFailed=true;}
            var top=Provider.Parse(IO.Utf8.GetString(new Provider(home).Read()));
            var configured=Provider.Table(top,"marketplaces");
            var list=new List<Market>{CuratedMarket.Inspect(home,entries)};
            if(readFailed)list.Add(new Market{name="Codex CLI",status="无法读取来源"});
            foreach(var entry in entries){
                if(entry==null || String.IsNullOrEmpty(entry.name))continue;
                if(CuratedMarket.OwnEntry(home,entry))continue;
                var item=Provider.Table(configured,entry.name);
                bool git=Provider.Value(item,"source_type")=="git";
                bool found=false;
                if(!String.IsNullOrEmpty(entry.root) && !entry.root.StartsWith(@"\\") && Path.IsPathRooted(entry.root)){
                    found=File.Exists(Path.Combine(entry.root,".agents","plugins","marketplace.json")) ||
                        File.Exists(Path.Combine(entry.root,".claude-plugin","marketplace.json"));
                }
                list.Add(new Market{name=entry.name,ok=found,status=found?"找到清单":git?"清单缺失":"本地或内置来源",
                    repair=git && Regex.IsMatch(entry.name,@"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,99}\z")});
            }
            if(configured!=null)foreach(var name in configured.Keys){
                if(list.Any(m=>m.name==name) || Provider.Value(Provider.Table(configured,name),"source_type")!="git" ||
                    !Regex.IsMatch(name,@"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,99}\z"))continue;
                list.Add(new Market{name=name,status="来源未加载",repair=true});
            }
            return list;
        }
        internal static void Repair(string cli,string home,string name) {
            if(!Scan(cli,home).Any(m=>m.name==name && m.repair && !m.curated))throw new Notice("仅支持刷新 Codex 已配置的 Git 市场。");
            Run(cli,home,"plugin marketplace upgrade "+name+" --json");
        }
    }
}
