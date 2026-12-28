using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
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
        // Enumerate all main packages in each family. The newest registration
        // can be incomplete during an update, so keep older candidates too.
        static List<Packages.Registration> RegisteredVersions(string family) {
            uint count=0,size=0;
            int status=GetPackagesByPackageFamily(family,ref count,null,ref size,IntPtr.Zero);
            var versions=new List<Packages.Registration>();
            if(status==0 && count==0)return versions;
            if(status!=122 || count==0 || size>65536 || count>64)throw new InvalidDataException();
            IntPtr buffer=Marshal.AllocHGlobal((int)size*2);
            try {
                var names=new IntPtr[count];
                if(GetPackagesByPackageFamily(family,ref count,names,ref size,buffer)!=0)throw new InvalidDataException();
                foreach(var ptr in names) {
                    if(ptr==IntPtr.Zero)continue;
                    var full=Marshal.PtrToStringUni(ptr);
                    var identity=family.Split('_')[0];
                    var match=Regex.Match(full??"",@"\A"+Regex.Escape(identity)+@"_([0-9.]+)_(x64|arm64|x86)__2p2nqsd0c76g0\z",RegexOptions.IgnoreCase);
                    if(!match.Success)continue;
                    uint n=32768;
                    var path=new StringBuilder((int)n);
                    var registration=new Packages.Registration{name=identity,version=match.Groups[1].Value};
                    if(GetPackagePathByFullName(full,ref n,path)!=0)registration.issue="Windows 无法读取此版本的安装位置。";
                    else registration.directory=path.ToString();
                    if(match.Groups[2].Value!="x64")registration.issue="此安装不适用于 Windows x64。";
                    versions.Add(registration);
                }
                return versions;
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
        internal static bool AllowedURL(string url) {
            // Only callers with fixed destinations and validated pairing tickets.
            return new[]{StoreURL,StoreWeb,Build.Source,Net.Site+"/purchase",Net.Site+"/launcher",Net.Site+"/keys",
                    SignInSite.Register,SignInSite.ForgotPassword,Updates.Releases}.Contains(url)
                || Regex.IsMatch(url??"",@"\Ahttps://sub\.aigcwhale\.top/launcher\?ticket=[0-9a-f]{64}\.[0-9]{10}\.[a-zA-Z0-9_-]{43}\z");
        }
        internal static void OpenURL(string url) {
            if(!AllowedURL(url))throw new Notice("已阻止未知链接。");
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
        internal static bool MatchesLaunch(string expected,string actual,DateTime requested,DateTime created){
            return !String.IsNullOrEmpty(expected) && String.Equals(expected,actual,StringComparison.OrdinalIgnoreCase) &&
                created>=requested;
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern bool QueryFullProcessImageNameW(SafeProcessHandle process,uint flags,StringBuilder path,ref int size);
        internal bool ConfirmProcess(Process process,DateTime requested){
            // A newly created process can precede its first loaded module.
            // Read the image from the retained process handle without waiting
            // for the loader or looking up another process by name or PID.
            try{
                if(process==null || process.HasExited || String.IsNullOrEmpty(PathName))return false;
                int size=32768;
                var path=new StringBuilder(size);
                return QueryFullProcessImageNameW(process.SafeHandle,0,path,ref size) &&
                    MatchesLaunch(PathName,path.ToString(),requested,process.StartTime.ToUniversalTime()) &&
                    !process.HasExited;
            }catch{return false;}
        }
        internal bool ConfirmLocaleWindow(Process owned,DateTime requested,int waitMs=0){
            try{
                if(owned==null || !ConfirmProcess(owned,requested))return false;
                var clock=Stopwatch.StartNew();
                do{
                    owned.Refresh();
                    if(owned.MainWindowHandle!=IntPtr.Zero)return !owned.HasExited;
                    int remaining=waitMs-(int)clock.ElapsedMilliseconds;
                    if(remaining<=0 || owned.WaitForExit(Math.Min(remaining,100)))return false;
                }while(true);
            }catch{return false;}
        }
        bool ConfirmWindow(DateTime requested){
            var processes=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(PathName));
            try{
                foreach(var process in processes){
                    try{
                        if(process.SessionId==CurrentSession() && process.MainWindowHandle!=IntPtr.Zero &&
                           ConfirmProcess(process,requested))return true;
                    }catch{}
                }
            }finally{foreach(var process in processes)process.Dispose();}
            return false;
        }
        internal bool? Start(string home,string threadId=null){
            if(PathName==null || !File.Exists(PathName)) throw new Notice("请先安装 Codex 桌面端。");
            var info=LaunchInfo(home,threadId);
            bool offline=Language.Status(home).offline;
            if(offline){
                Language.SetResult(home,this,false);
                if(OfflineChinese.Supported(this)){
                    var requestedOffline=DateTime.UtcNow;
                    using(var child=LocaleChild.TryStart(info)){
                        if(child!=null){
                            bool ready=false;
                            // Never use a previously open desktop or a forwarded
                            // window as the language target. Never launch twice.
                            var owned=child.Process;
                            if(owned!=null && ConfirmProcess(owned,requestedOffline))
                                ready=OfflineChinese.TryApply(child);
                            child.Disconnect();
                            // A desktop may exit on pipe closure or hand off to a different process.
                            // Only the original child can confirm the locale result.
                            if(owned!=null)owned.WaitForExit(750);
                            if(!Confirmed(owned,requestedOffline))throw Unconfirmed();
                            ready=ready && ConfirmLocaleWindow(owned,requestedOffline,2500);
                            Language.SetResult(home,this,ready);
                            return ready;
                        }
                    }
                }
            }
            Process started;
            var requested=DateTime.UtcNow;
            try{started=Process.Start(info);}
            catch(System.ComponentModel.Win32Exception ex){
                if(Portable || ex.NativeErrorCode!=5)throw;
                var alias=PackageAlias();
                if(alias==null)throw new Notice("Windows 拒绝直接启动商店版，请检查 Codex 应用执行别名，或选择便携版。");
                info.FileName=alias;
                started=Process.Start(info);
            }
            using(var process=started) {
                if(!Confirmed(process,requested))throw Unconfirmed();
                return offline?(bool?)false:null;
            }
        }
        static Notice Unconfirmed(){return new Notice("无法确认所选版本的 Codex 已启动，请核对窗口与安装位置。");}
        bool Confirmed(Process process,DateTime requested){
            int wait=(int)Math.Max(0,Math.Min(1600,1600-(DateTime.UtcNow-requested).TotalMilliseconds));
            if(process!=null && !process.WaitForExit(wait) && ConfirmProcess(process,requested))return true;
            // An MSIX alias can pass control to a second process.
            for(int i=0;i<12;i++){
                if(ConfirmWindow(requested))return true;
                System.Threading.Thread.Sleep(250);
            }
            return false;
        }
    }

    internal sealed class MarketEntry {
        public string name {get;set;}
        public string root {get;set;}
        internal string sourceType,source;
    }
    internal sealed class Market {
        public string name {get;set;}
        public string status {get;set;}
        public bool repair {get;set;}
        public bool curated {get;set;}
        public bool ok {get;set;}
    }
    internal static class Markets {
        const string ListArguments="plugin marketplace list --json";
        static string Run(string cli,string home,string arguments) {
            if(!File.Exists(cli))throw new Notice("桌面端未附带可用的 Codex CLI，请更新后重试。");
            var info=StoreApp.Isolated(cli,arguments,home);
            info.CreateNoWindow=info.RedirectStandardOutput=info.RedirectStandardError=true;
            info.EnvironmentVariables["GIT_TERMINAL_PROMPT"]="0";
            try{
                using(var process=Process.Start(info)){
                    var output=Task.Run(()=>MarketPages.Read(process.StandardOutput.BaseStream,false));
                    var errors=Task.Run(()=>MarketPages.Read(process.StandardError.BaseStream,true));
                    var timer=Stopwatch.StartNew();
                    while(!process.WaitForExit(100)){
                        if(!output.IsFaulted && !errors.IsFaulted && timer.ElapsedMilliseconds<45000)continue;
                        try{process.Kill();}catch{}
                        throw new Notice("插件市场响应超时或输出异常，请检查版本和网络。");
                    }
                    if(!Task.WaitAll(new Task[]{output,errors},3000))throw new InvalidDataException();
                    if(process.ExitCode==0)return output.Result;
                    if(arguments==ListArguments && MarketPages.MissingManifest(process.ExitCode,output.Result,errors.Result))
                        return null;
                }
            }catch(Notice){throw;}
            catch(Exception){}
            throw new Notice("Codex 无法完成本次操作，请检查版本、来源和网络。");
        }
        static MarketEntry[] List(string cli,string home){
            var result=Run(cli,home,ListArguments);
            return result==null?null:MarketPages.Parse(result);
        }
        internal static bool Registered(string cli,string home){
            var entries=List(cli,home);
            return entries!=null && entries.Any(item=>CuratedMarket.OwnEntry(home,item)) &&
                entries.All(item=>!CuratedMarket.ReservedName(item.name) || CuratedMarket.OwnEntry(home,item));
        }
        static bool ConfiguredGit(TomlTable config,string name,MarketEntry entry){
            if(CuratedMarket.ReservedName(name) || !Regex.IsMatch(name,@"\A[A-Za-z0-9_][A-Za-z0-9_-]{0,99}\z"))return false;
            var item=Provider.Table(config,name);
            var source=Provider.Value(item,"source");
            if(Provider.Value(item,"source_type")!="git" || String.IsNullOrWhiteSpace(source) ||
                source.StartsWith("-",StringComparison.Ordinal) || source.Any(Char.IsControl))return false;
            return entry==null || entry.sourceType=="git" && entry.source==source;
        }
        internal static List<Market> Scan(string cli,string home) {
            return Describe(home,List(cli,home));
        }
        internal static List<Market> Describe(string home,MarketEntry[] entries){
            var top=Provider.Parse(IO.Utf8.GetString(new Provider(home).Read()));
            var configured=Provider.Table(top,"marketplaces");
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if(configured!=null && (configured.Count>MarketPages.Limit || configured.Keys.Any(n=>!names.Add(n))))
                throw new Notice("插件市场配置过多或存在同名来源，请检查 Codex 配置。");
            var active=entries??new MarketEntry[0];
            var list=new List<Market>{CuratedMarket.Inspect(home,active)};
            if(entries==null)list.Add(new Market{name="Codex CLI",status="清单异常，仅读取本机配置"});
            var loaded=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var entry in active){
                loaded.Add(entry.name);
                if(CuratedMarket.OwnEntry(home,entry))continue;
                bool git=Provider.Value(Provider.Table(configured,entry.name),"source_type")=="git";
                bool repair=ConfiguredGit(configured,entry.name,entry) && CuratedMarket.GitTarget(home,entry.name,entry.root);
                if(CuratedMarket.ReservedName(entry.name) || git && !repair){
                    list.Add(new Market{name=entry.name,status="请核对来源与目录"});
                    continue;
                }
                bool found=CuratedMarket.HasManifest(entry.root);
                list.Add(new Market{name=entry.name,ok=found,status=found?"找到清单":git?"清单缺失":"本地或内置来源",repair=repair});
            }
            if(configured!=null)foreach(var name in configured.Keys){
                if(loaded.Contains(name) || !ConfiguredGit(configured,name,null))continue;
                bool repair=entries!=null && CuratedMarket.GitTarget(home,name,null);
                list.Add(new Market{name=name,status=entries==null?"无法确认来源":repair?"来源未加载":"请核对目录",repair=repair});
            }
            if(list.Count>MarketPages.Limit+2)throw new Notice("插件市场来源过多，已停止操作。");
            return list;
        }
        internal static void Repair(string cli,string home,string name,Action beforeWrite=null) {
            var match=Scan(cli,home).SingleOrDefault(m=>m.name==name && m.repair && !m.curated);
            if(match==null)throw new Notice("仅支持刷新 Codex 已配置的 Git 市场。");
            if(beforeWrite!=null)beforeWrite();
            var result=Run(cli,home,"plugin marketplace upgrade "+name+" --json");
            MarketPages.ConfirmUpgrade(result,home,name,match.ok);
        }
    }
}
