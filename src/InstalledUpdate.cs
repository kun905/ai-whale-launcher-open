// SPDX-License-Identifier: AGPL-3.0-only
// Matching the current-user, non-elevated NSIS package in packaging/installer.nsi.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace AIWhale {
    internal static partial class InstalledUpdate {
        const string Key=@"Software\Microsoft\Windows\CurrentVersion\Uninstall\AIWhaleLauncher";
        const string Name="AI Whale 启动器";
        static readonly string[] Payload={
            UpdateTarget.Launcher,"Uninstall.exe","Microsoft.Web.WebView2.Core.dll",
            "Microsoft.Web.WebView2.WinForms.dll","WebView2Loader.dll","Tomlyn.dll",
            "Newtonsoft.Json.dll","libzstd.dll","使用说明.txt","LICENSE","NOTICE.md",
            @"licenses\WebView2.txt",@"licenses\Tomlyn.txt",@"licenses\Codex-App-Manager.txt",
            @"licenses\NSIS.txt",@"licenses\Newtonsoft.Json.txt",@"licenses\Zstandard.txt",
            @"licenses\CodexPlusNative.txt"
        };
        sealed class Registration {
            internal string Folder,Version,Icon,Uninstaller,Publisher,Title;
        }
        static Registration Read(bool beta){
            using(var hive=RegistryKey.OpenBaseKey(RegistryHive.CurrentUser,RegistryView.Registry32))
            using(var key=hive.OpenSubKey(Key+(beta?"Beta":""))){
                if(key==null)return null;
                Func<string,string> read=n=>key.GetValue(n,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                return new Registration{Folder=read("InstallLocation"),Version=read("DisplayVersion"),
                    Icon=read("DisplayIcon"),Uninstaller=read("UninstallString"),
                    Publisher=read("Publisher"),Title=read("DisplayName")};
            }
        }
        static bool Same(string a,string b){return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
        static Notice Changed(){return new Notice("启动器的安装位置、文件或版本不一致，请核对后再更新。");}
        static string Registered(Registration info,bool beta){
            if(info==null || info.Publisher!="AI Whale" || info.Title!=Name+(beta?" 测试版":""))throw Changed();
            string path=UpdateTarget.DirectoryPath(info.Folder);
            if(path.Length>200 || !Same(info.Icon,Path.Combine(path,UpdateTarget.Launcher)) ||
                !Same(info.Uninstaller,"\""+Path.Combine(path,"Uninstall.exe")+"\"") ||
                File.Exists(Path.Combine(path,"portable.txt")))throw Changed();
            using(UpdateTarget.Open(Path.Combine(path,"Uninstall.exe"))){}
            return path;
        }
        static string Choose(string current,bool beta,string initial,Registration active,Registration stable){
            current=UpdateTarget.DirectoryPath(current);
            if(!Same(current,Registered(active,beta)) || active.Version!=Build.Version)throw Changed();
            string target;
            if(stable!=null){
                target=Registered(stable,false);
                Version prior;
                if(!Version.TryParse(stable.Version,out prior) || prior.Build<0 || prior.Revision!=-1)throw Changed();
                UpdateTarget.RequireVersion(Path.Combine(target,UpdateTarget.Launcher),stable.Version);
            }else{
                if(!beta)throw Changed();
                target=UpdateTarget.DirectoryPath(initial);
                if(target.Length>200 || Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
                    throw new Notice("正式版安装目录已有其他文件，请先检查安装位置。");
            }
            if(beta?((current+"\\").StartsWith(target+"\\",StringComparison.OrdinalIgnoreCase) ||
                     (target+"\\").StartsWith(current+"\\",StringComparison.OrdinalIgnoreCase)):!Same(current,target))throw Changed();
            return target;
        }
        static string Destination(string current,out Registration stable){
            bool beta=Build.Version.Contains("-beta.");
            stable=Read(false);
            string initial=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","AI Whale Launcher");
            return Choose(current,beta,initial,beta?Read(true):stable,stable);
        }
        internal static string Destination(string currentFolder){
            Registration stable;
            return Destination(currentFolder,out stable);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct FileData {
            public uint Attributes,CreatedLow,CreatedHigh,AccessLow,AccessHigh,WriteLow,WriteHigh;
            public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
        }
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle file,out FileData info);

        // Only back up known program files. No user data or other directories
        // are moved. NSIS writes files in place, so reject hard links as well.
        static void Backup(string folder,string backup,Dictionary<string,string> saved){
            UpdateTarget.DirectoryPath(Path.Combine(folder,"licenses"));
            foreach(string name in Payload){
                string source=Path.Combine(folder,name),copy=Path.Combine(backup,name);
                try{
                    if((File.GetAttributes(source)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)throw Changed();
                }catch(FileNotFoundException){continue;}catch(DirectoryNotFoundException){continue;}
                using(var input=new FileStream(source,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
                    FileData info;
                    if(!GetFileInformationByHandle(input.SafeFileHandle,out info) || info.Links!=1 || input.Length>64L*1024*1024)
                        throw Changed();
                    Directory.CreateDirectory(UpdateTarget.DirectoryPath(Path.GetDirectoryName(copy)));
                    byte[] bytes=Net.Read(input,64*1024*1024);
                    UpdateTarget.WriteNew(copy,bytes);
                    saved.Add(name,IO.Hash(bytes));
                }
            }
        }
        static byte[] ReadBackup(string path,string expected){
            using(var input=UpdateTarget.Open(path)){
                var bytes=Net.Read(input,64*1024*1024);
                if(IO.Hash(bytes)!=expected)throw Changed();
                return bytes;
            }
        }
        static void Restore(string folder,string backup,Dictionary<string,string> saved){
            foreach(var name in saved.Keys){
                string copy=Path.Combine(backup,name),dest=Path.Combine(folder,name);
                UpdateTarget.DirectoryPath(Path.GetDirectoryName(dest));
                IO.Write(dest,ReadBackup(copy,saved[name]));
            }
        }
        static void Cleanup(string backup,Dictionary<string,string> saved){
            try{
                foreach(string name in saved.Keys){
                    string path=Path.Combine(backup,name);
                    ReadBackup(path,saved[name]);
                    File.Delete(path);
                }
                string licenses=Path.Combine(backup,"licenses");
                if(Directory.Exists(licenses))Directory.Delete(UpdateTarget.DirectoryPath(licenses),false);
                Directory.Delete(backup,false);
            }catch(Exception){} // Keep anything we cannot safely remove.
        }

        static ProcessStartInfo SetupCommand(string setup,string folder){
            // NSIS requires /D= last, with the absolute path unquoted even
            // when it contains spaces. Never pass the command through a shell.
            return new ProcessStartInfo(setup,"/S /D="+UpdateTarget.DirectoryPath(folder)){
                UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(setup)
            };
        }
        static bool Run(string setup,string folder){
            using(var process=Process.Start(SetupCommand(setup,folder))){
                if(process==null || !process.WaitForExit(240000))
                    throw new Notice("安装程序尚未确认退出，请等待安装完成并核对版本。");
                return process.ExitCode==0;
            }
        }
        static void RestoreVersion(string folder,string previous,string attempted){
            using(var hive=RegistryKey.OpenBaseKey(RegistryHive.CurrentUser,RegistryView.Registry32))
            using(var key=hive.OpenSubKey(Key,true)){
                if(key==null || !Same(key.GetValue("InstallLocation") as string,folder))throw Changed();
                var version=key.GetValue("DisplayVersion") as string;
                if(version==previous)return;
                if(version!=attempted)throw Changed();
                key.SetValue("DisplayVersion",previous,RegistryValueKind.String);
            }
        }
        static void Install(string folder,Registration old,string version,Func<bool> run,
            Func<Registration> read,Action revertVersion,Action restart){
            if(old!=null && new Version(old.Version)>new Version(version))
                throw new Notice("已安装的正式版更新，已停止覆盖。");
            var saved=new Dictionary<string,string>();
            string backup=Path.Combine(folder,"whale-before-"+Guid.NewGuid().ToString("N"));
            if(old!=null){
                try{Backup(folder,backup,saved);}
                catch(Exception){
                    Cleanup(backup,saved);
                    throw new Notice("启动器文件被占用或目录不可写，原版本未更改。");
                }
            }
            // An unknown process state must never trigger writes while setup
            // might still be running. Leave the backup available in that case.
            bool completed=run();
            try{
                if(!completed)throw Changed();
                var result=read();
                if(!Same(Registered(result,false),folder) || result.Version!=version)throw Changed();
                UpdateTarget.RequireVersion(Path.Combine(folder,UpdateTarget.Launcher),version);
                foreach(string name in Payload)using(var file=UpdateTarget.Open(Path.Combine(folder,name))){
                    if(file.Length==0)throw Changed();
                }
            }catch(Exception){
                if(old==null)throw new Notice("未能确认正式版安装成功，已保留测试版。请检查正式版安装目录。");
                try{
                    Restore(folder,backup,saved);
                    revertVersion();
                    UpdateTarget.RequireVersion(Path.Combine(folder,UpdateTarget.Launcher),old.Version);
                }catch(Exception){
                    throw new Notice("未能完整还原，请保留安装目录中的 "+Path.GetFileName(backup)+" 并检查文件占用。");
                }
                Cleanup(backup,saved);
                throw new Notice("正式版安装未通过检查，已还原原有程序文件。");
            }
            restart();
            if(old!=null)Cleanup(backup,saved);
        }
        internal static void Apply(string currentFolder,string expectedFolder,string verifiedSetupPath,string version,Action restart){
            Registration old;
            string folder=Destination(currentFolder,out old);
            if(!Same(folder,expectedFolder))throw Changed();
            Install(folder,old,version,()=>Run(verifiedSetupPath,folder),()=>Read(false),
                ()=>RestoreVersion(folder,old.Version,version),restart);
        }
    }
}
