using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Drawing;

namespace AIWhale {
    internal static partial class InstalledUpdate {
        static Version PackageVersion(string text,bool beta){
            Version parsed;
            if(!Regex.IsMatch(text??"",beta?@"\A\d+\.\d+\.\d+-beta\.\d+\z":@"\A\d+\.\d+\.\d+\z") ||
                !Version.TryParse(text.Replace("-beta.","."),out parsed))throw Changed();
            return parsed;
        }
        // NSIS runs this preflight from its private temporary directory. It
        // never loads an executable or library from the candidate directory.
        static string CheckPackageDirectory(string folder,bool beta,Registration active,
                                             Registration other,bool removing) {
            string path=UpdateTarget.DirectoryPath(folder);
            if(path.Length>200)throw Changed();
            if(other!=null){
                string sibling=UpdateTarget.DirectoryPath(other.Folder);
                if((path+"\\").StartsWith(sibling+"\\",StringComparison.OrdinalIgnoreCase) ||
                   (sibling+"\\").StartsWith(path+"\\",StringComparison.OrdinalIgnoreCase))
                    throw Changed();
            }
            if(active==null){
                if(removing || (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any()))
                    throw Changed();
                return path;
            }
            // A channel has one registration. Moving it during an upgrade
            // would strand the old uninstaller and its managed MCP settings.
            if(!Same(Registered(active,beta),path))throw Changed();
            if(removing){
                if(active.Version!=Build.Version)throw Changed();
            }else{
                var prior=PackageVersion(active.Version,beta);
                if(prior>PackageVersion(Build.Version,beta))throw Changed();
                UpdateTarget.RequireVersion(Path.Combine(path,UpdateTarget.Launcher),prior.ToString(3));
            }
            UpdateTarget.DirectoryPath(Path.Combine(path,"licenses"));
            foreach(string name in Payload){
                string file=Path.Combine(path,name);
                try{
                    var attr=File.GetAttributes(file);
                    if((attr&(FileAttributes.ReparsePoint|FileAttributes.Directory|FileAttributes.ReadOnly))!=0)
                        throw Changed();
                }catch(FileNotFoundException){continue;}catch(DirectoryNotFoundException){continue;}
                using(var input=new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
                    FileData info;
                    if(!GetFileInformationByHandle(input.SafeFileHandle,out info) || info.Links!=1)throw Changed();
                }
            }
            return path;
        }
        internal static void CheckInstallDirectory(string folder){
            bool beta=Build.Version.Contains("-beta.");
            CheckPackageDirectory(folder,beta,Read(beta),Read(!beta),false);
        }
        // Inspect only this channel's existing link. Do not resolve, execute,
        // modify or save the target. A customized shortcut belongs to the user.
        internal static bool OwnsShortcut(string folder,string link){
            var expected=Path.Combine(UpdateTarget.DirectoryPath(folder),UpdateTarget.Launcher);
            if(!Same(Path.GetFileName(link),Name+(Build.Version.Contains("-beta.")?" 测试版":"")+".lnk") ||
                !File.Exists(link))return false;
            using(var check=UpdateTarget.Open(link)){
                if(check.Length==0 || check.Length>1024*1024)return false;
                object shell=null,shortcut=null;
                try{
                    var type=Type.GetTypeFromProgID("WScript.Shell",true);
                    shell=Activator.CreateInstance(type);
                    shortcut=type.InvokeMember("CreateShortcut",BindingFlags.InvokeMethod,null,shell,new object[]{link});
                    Func<string,string> get=name=>shortcut.GetType().InvokeMember(name,BindingFlags.GetProperty,
                        null,shortcut,null) as string;
                    return Same(get("TargetPath"),expected) && get("Arguments")=="";
                }finally{
                    if(shortcut!=null)Marshal.ReleaseComObject(shortcut);
                    if(shell!=null)Marshal.ReleaseComObject(shell);
                }
            }
        }

        // The uninstall worker runs from NSIS's temporary directory. Only
        // accept the registered installation of this exact release/channel.
        internal static string RemovalDirectory(string folder){
            bool beta=Build.Version.Contains("-beta.");
            return CheckPackageDirectory(folder,beta,Read(beta),Read(!beta),true);
        }
    }

    static class Program {
        const string MainGate=@"Local\AIWhaleLauncher.Main";
        const string RestoreSignal=MainGate+".Restore";

        // No WebView, network access, prompts or account refresh on this path.
        static int RemoveImages(string[] args){
            if(args.Length!=2)return 2;
            try{
                bool ownUpdateGate,acquired;
                using(var update=new System.Threading.Mutex(true,UpdateTarget.Gate,out ownUpdateGate)){
                    if(!ownUpdateGate)return 3;
                    try{
                        using(var main=new System.Threading.Mutex(true,MainGate,out acquired)){
                            if(!acquired)return 3;
                            try{
                                var folder=InstalledUpdate.RemovalDirectory(args[1]);
                                VideoRegistration.Uninstall(SwitchProcesses.RequireIdle,folder);
                                ImageRegistration.Uninstall(SwitchProcesses.RequireIdle,folder);
                                return 0;
                            }finally{main.ReleaseMutex();}
                        }
                    }finally{update.ReleaseMutex();}
                }
            }catch(Exception){return 4;}
        }

        [STAThread]
        static int Main(string[] args) {
            if(args.Length>0 && args[0]=="--owns-shortcut"){
                if(args.Length!=3)return 2;
                try{return InstalledUpdate.OwnsShortcut(args[1],args[2])?0:4;}
                catch(Exception){return 4;}
            }
            if(args.Length>0 && args[0]=="--check-install-dir"){
                if(args.Length!=2)return 2;
                try{InstalledUpdate.CheckInstallDirectory(args[1]);return 0;}
                catch(Exception){return 4;}
            }
            if(args.Length>0 && args[0]=="--remove-image-mcp")return RemoveImages(args);
            Run(args);
            return 0;
        }
        static void Run(string[] args) {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            System.Net.ServicePointManager.SecurityProtocol=System.Net.SecurityProtocolType.Tls12;
            System.Threading.Mutex updating;
            if(System.Threading.Mutex.TryOpenExisting(UpdateTarget.Gate,out updating)){
                updating.Dispose();
                MessageBox.Show("正在更新 AI Whale，安装完成后将自动打开。","AI Whale");return;
            }
            bool acquired;
            using(var mutex=new System.Threading.Mutex(true,MainGate,out acquired)){
                if(!acquired){
                    if(!MainForm.RequestRestore(RestoreSignal))
                        MessageBox.Show("启动器已打开，请在任务栏或右下角托盘查看。","AI Whale");
                    return;
                }
                try{
                    System.IO.Directory.CreateDirectory(IO.Root);
                    using(var form=new MainForm(args.Length==1 && args[0]=="--diagnose",
                        args.Length==1 && args[0]=="--preview")){
                        form.EnableTray(RestoreSignal);
                        Application.Run(form);
                    }
                }catch(Notice n){MessageBox.Show(n.Message,"AI Whale");}
                catch(Exception){MessageBox.Show("启动失败，请检查本机用户目录是否可用。","AI Whale");}
                finally { mutex.ReleaseMutex(); }
            }
        }
    }
}
