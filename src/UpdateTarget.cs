// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace AIWhale {
    internal static class Embedded {
        internal static byte[] Read(string name) {
            using(var s=Assembly.GetExecutingAssembly().GetManifestResourceStream(name)) {
                if(s==null)throw new InvalidDataException();
                return Net.Read(s,8*1024*1024);
            }
        }
    }

    // Shared by the launcher and its separate, framework-only update worker.
    internal static class UpdateTarget {
        internal const string Launcher="AIWhaleLauncher.exe", Worker="WhaleUpdate.exe";
        internal const string Gate=@"Local\AIWhaleLauncher.Updating";
        internal static string DirectoryPath(string path){
            try{
                if(String.IsNullOrEmpty(path) || !Regex.IsMatch(path,@"\A[A-Za-z]:\\") ||
                    path.Length>4096 || path.Any(Char.IsControl))throw new IOException();
                path=path.TrimEnd('\\');
                if(path.Length<=3 || path.Substring(3).Split('\\').Any(x=>x=="" ||
                    x.EndsWith(".",StringComparison.Ordinal) || x.EndsWith(" ",StringComparison.Ordinal) ||
                    x.IndexOfAny(Path.GetInvalidFileNameChars())>=0 ||
                    Regex.IsMatch(x,@"\A(?:con|aux|nul|prn|lpt[0-9¹²³]|com[0-9¹²³]|conin\$|conout\$) *(?:\.|\z)",
                        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)))throw new IOException();
                var root=path.Substring(0,3);
                var type=new DriveInfo(root).DriveType;
                if(type!=DriveType.Fixed && type!=DriveType.Removable)throw new IOException();
                var current=root;
                foreach(string part in path.Substring(3).Split('\\')){
                    current=Path.Combine(current,part);
                    try{
                        var attr=File.GetAttributes(current);
                        if((attr&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
                            throw new IOException();
                    }catch(FileNotFoundException){break;}catch(DirectoryNotFoundException){break;}
                }
                string full=Path.GetFullPath(path);
                if(!String.Equals(full,path,StringComparison.OrdinalIgnoreCase))throw new IOException();
                return full;
            }catch(Exception){throw new Notice("无法安全使用更新目录，请将启动器放在本机可写的普通文件夹。");}
        }
        internal static FileStream Open(string path){
            DirectoryPath(Path.GetDirectoryName(path));
            if((File.GetAttributes(path)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)
                throw new Notice("更新文件类型异常，已停止更新。");
            return new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        }
        internal static void RequireVersion(string exe,string version){
            using(Open(exe)){
                var info=FileVersionInfo.GetVersionInfo(exe);
                // A release tag uses three parts. The fourth file-version part
                // also tracks rebuilds (e.g. release 0.2.0 used 0.2.0.2).
                Version actual;
                if(!Version.TryParse(info.FileVersion,out actual) || actual.Revision<0 || actual.ToString(3)!=version ||
                    info.ProductName!="AI Whale 启动器" || info.CompanyName!="AI Whale")
                    throw new Notice("安装后的启动器版本不符，无法自动打开。");
            }
        }
        internal static string Destination(string exe,bool portable){
            string folder=DirectoryPath(Path.GetDirectoryName(exe));
            using(Open(exe)){
                if(!String.Equals(Path.GetFileName(exe),Launcher,StringComparison.OrdinalIgnoreCase) ||
                    FileVersionInfo.GetVersionInfo(exe).FileVersion!=Build.Numeric)
                    throw new Notice("当前启动器文件已更换，请重新打开后再更新。");
            }
            string marker=Path.Combine(folder,"portable.txt");
            if(portable){
                using(var f=Open(marker)){
                    if(IO.Utf8.GetString(Net.Read(f,512)).TrimEnd('\r','\n')!="AI Whale Launcher "+Build.Version+" - Windows x64")
                        throw new Notice("便携版标识与当前版本不符，请检查解压目录。");
                }
                return folder;
            }
            if(File.Exists(marker))throw new Notice("启动器类型有变化，请重新打开后检查更新。");
            return InstalledUpdate.Destination(folder);
        }
        internal static string Folder(string id){
            if(!Regex.IsMatch(id??"",@"\A[0-9a-f]{32}\z"))throw new Notice("更新任务无效。");
            return DirectoryPath(IO.Data(Path.Combine("Updates",id)));
        }
        internal static void WriteNew(string path,byte[] bytes){
            DirectoryPath(Path.GetDirectoryName(path));
            using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                file.Write(bytes,0,bytes.Length);
                file.Flush(true);
            }
        }
    }
}
