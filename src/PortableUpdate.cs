// SPDX-License-Identifier: AGPL-3.0-only
// The worker has verified and locked the signed release and waited for the
// original launcher to exit. Only known package files participate in the swap.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace AIWhale {
    internal static class PortableUpdate {
        // Keep synchronized with New-WhalePortablePackage. Publish the main
        // executable last, after its matching dependencies have been placed.
        static readonly string[] Files={
            "WebView2Loader.dll","Microsoft.Web.WebView2.WinForms.dll","Microsoft.Web.WebView2.Core.dll",
            "Tomlyn.dll","Newtonsoft.Json.dll","libzstd.dll","使用说明.txt","只读检查.cmd","项目路径预览.cmd",
            "LICENSE","NOTICE.md","licenses/WebView2.txt","licenses/Tomlyn.txt","licenses/NSIS.txt",
            "licenses/Codex-App-Manager.txt","licenses/Newtonsoft.Json.txt","licenses/Zstandard.txt",
            "licenses/CodexPlusNative.txt","portable.txt",UpdateTarget.Launcher
        };
        sealed class Item {
            internal string Target,Stage,Backup,OldHash,NewHash;
            internal bool Saved,Placed;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct FileInfoNative {
            public uint Attributes,CreatedLow,CreatedHigh,AccessLow,AccessHigh,WriteLow,WriteHigh;
            public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
        }
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle file,out FileInfoNative info);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        static extern bool CreateDirectoryW(string path,IntPtr security);

        static void Create(string folder){
            UpdateTarget.DirectoryPath(folder);
            if(!CreateDirectoryW(folder,IntPtr.Zero))throw new IOException();
        }
        static string Hash(string path){
            try{
                using(var stream=UpdateTarget.Open(path))
                using(var sha=SHA256.Create()){
                    FileInfoNative info;
                    if(!GetFileInformationByHandle(stream.SafeFileHandle,out info) || info.Links!=1 ||
                       (info.Attributes&0x400)!=0 || stream.Length>64*1024*1024)throw new IOException();
                    return IO.Hex(sha.ComputeHash(stream));
                }
            }catch(FileNotFoundException){return null;}catch(DirectoryNotFoundException){return null;}
        }
        static Notice Invalid(){return new Notice("便携更新包文件不完整或格式异常，已停止安装。");}
        static void Prepare(string folder,string stage,string backup,Stream stream,string version,List<Item> items){
            using(var zip=new ZipArchive(stream,ZipArchiveMode.Read,true)){
                if(zip.Entries.Count<Files.Length || zip.Entries.Count>Files.Length+1)throw Invalid();
                var entries=new Dictionary<string,ZipArchiveEntry>(StringComparer.Ordinal);
                long total=0;
                foreach(var entry in zip.Entries){
                    string name=entry.FullName;
                    int kind=(entry.ExternalAttributes>>28)&15;
                    bool directory=name=="licenses/";
                    if(entries.ContainsKey(name) || (entry.ExternalAttributes&0x400)!=0 ||
                        kind!=0 && kind!=(directory?4:8))throw Invalid();
                    if(directory){
                        if(entry.Length!=0)throw Invalid();
                    }else if(Array.IndexOf(Files,name)<0 || (entry.ExternalAttributes&0x10)!=0 ||
                        entry.Length<=0 || entry.Length>32*1024*1024 || (total+=entry.Length)>128L*1024*1024)throw Invalid();
                    entries.Add(name,entry);
                }
                foreach(string name in Files){
                    ZipArchiveEntry entry;
                    if(!entries.TryGetValue(name,out entry))throw Invalid();
                    string relative=name.Replace('/','\\');
                    var item=new Item{Target=Path.Combine(folder,relative),Stage=Path.Combine(stage,relative),
                        Backup=Path.Combine(backup,relative)};
                    item.OldHash=Hash(item.Target);
                    if(item.OldHash==null && (name=="portable.txt" || name==UpdateTarget.Launcher))throw Invalid();
                    byte[] data;
                    using(var input=entry.Open())data=Net.Read(input,(int)entry.Length);
                    if(data.Length!=entry.Length)throw Invalid();
                    if(name=="portable.txt" && (data.Length>512 ||
                        IO.Utf8.GetString(data).TrimEnd('\r','\n')!="AI Whale Launcher "+version+" - Windows x64"))throw Invalid();
                    UpdateTarget.WriteNew(item.Stage,data);
                    item.NewHash=IO.Hash(data);
                    items.Add(item);
                }
            }
            UpdateTarget.RequireVersion(Path.Combine(stage,UpdateTarget.Launcher),version);
        }
        static void Move(string source,string destination,string expected){
            if(expected==null || Hash(source)!=expected || Hash(destination)!=null)throw new IOException();
            File.Move(source,destination);
        }
        static bool Restore(List<Item> items){
            bool restored=true;
            for(int i=items.Count-1;i>=0;i--){
                var item=items[i];
                try{
                    if(item.Placed)Move(item.Target,item.Stage,item.NewHash);
                    if(item.Saved)Move(item.Backup,item.Target,item.OldHash);
                }catch(Exception){restored=false;}
            }
            return restored;
        }
        static void Clean(string work,string stage,string backup,List<Item> items){
            try{
                foreach(var item in items){
                    if(Hash(item.Stage)==item.NewHash)File.Delete(item.Stage);
                    if(item.OldHash!=null && Hash(item.Backup)==item.OldHash)File.Delete(item.Backup);
                }
                foreach(string dir in new[]{Path.Combine(stage,"licenses"),Path.Combine(backup,"licenses"),stage,backup,work})
                    if(Directory.Exists(UpdateTarget.DirectoryPath(dir)))Directory.Delete(dir,false);
            }catch(Exception){} // Keep unexpected files or locked folders.
        }
        internal static void Apply(string folder,Stream verifiedZip,string version,Action restart){
            folder=UpdateTarget.DirectoryPath(folder);
            string work=Path.Combine(folder,".whale-update-"+Guid.NewGuid().ToString("N"));
            string stage=Path.Combine(work,"new"),backup=Path.Combine(work,"old"),licenses=Path.Combine(folder,"licenses");
            var items=new List<Item>();
            bool own=false,retain=false,addedLicenses=false;
            try{
                Create(work);own=true;
                Create(stage);Create(backup);
                Create(Path.Combine(stage,"licenses"));Create(Path.Combine(backup,"licenses"));
                Prepare(folder,stage,backup,verifiedZip,version,items);
                if(!Directory.Exists(UpdateTarget.DirectoryPath(licenses))){Create(licenses);addedLicenses=true;}
                foreach(var item in items){
                    if(item.OldHash!=null){
                        Move(item.Target,item.Backup,item.OldHash);
                        item.Saved=true;
                    }
                    Move(item.Stage,item.Target,item.NewHash);
                    item.Placed=true;
                }
                foreach(var item in items)if(Hash(item.Target)!=item.NewHash)throw Invalid();
                UpdateTarget.RequireVersion(Path.Combine(folder,UpdateTarget.Launcher),version);
                restart();
            }catch(Exception e){
                if(!Restore(items)){
                    retain=true;
                    throw new Notice("未能完整还原便携版，请保留启动器目录下的 "+Path.GetFileName(work)+
                        " 文件夹，退出占用文件的程序后检查其中的 old 备份。");
                }
                if(addedLicenses){
                    try{Directory.Delete(UpdateTarget.DirectoryPath(licenses),false);}catch(Exception){}
                }
                if(e is Notice && !items.Exists(item=>item.Placed))throw;
                throw new Notice("便携版更新未完成，原文件已保留。请检查文件占用、目录权限和磁盘空间。");
            }finally{
                if(own && !retain)Clean(work,stage,backup,items);
            }
        }
    }
}
