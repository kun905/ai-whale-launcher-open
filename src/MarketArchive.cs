// SPDX-License-Identifier: AGPL-3.0-only
// AI Whale M6.2. Archive checks split from the adapted CuratedMarket.cs.
// Original plugin_marketplace.rs copyright (c) 2026 BigPizzaV3 and contributors.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace AIWhale {
    internal static partial class CuratedMarket {
        static void Verify(byte[] bytes){
            if(bytes==null || bytes.Length==0 || bytes.Length>DownloadLimit || IO.Hash(bytes)!=Digest)throw Invalid();
        }
        static byte[] ReadArchive(Uri source,HttpStatusCode status,long length,Stream stream){
            if(status!=HttpStatusCode.OK || source==null || source.AbsoluteUri!=Address ||
                length < -1 || length==0 || length>DownloadLimit || stream==null)throw Invalid();
            try{
                var bytes=Net.Read(stream,DownloadLimit);
                if(length>=0 && bytes.Length!=length)throw new EndOfStreamException();
                Verify(bytes);
                return bytes;
            }catch(IOException){throw new Notice("官方插件目录下载中断，请检查网络后重试。原目录未更改。");}
        }
        internal static byte[] Download(){
            try{
                var request=Net.Request(Address,90000);
                request.Accept="application/zip";
                request.AutomaticDecompression=DecompressionMethods.None;
                using(var resp=(HttpWebResponse)request.GetResponse())
                using(var stream=resp.GetResponseStream()){
                    return ReadArchive(resp.ResponseUri,resp.StatusCode,resp.ContentLength,stream);
                }
            }catch(Notice){throw;}
            catch(Exception){throw new Notice("未能从 GitHub 下载官方插件目录，请检查网络后重试。原目录未更改。");}
        }
        static readonly char[] InvalidChars=Path.GetInvalidFileNameChars();
        static readonly Regex Device=new Regex(@"\A(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³]) *(\.|\z)",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        static bool Segment(string value){
            return !String.IsNullOrEmpty(value) && value.Length<=240 && !value.EndsWith(".",StringComparison.Ordinal) &&
                !value.EndsWith(" ",StringComparison.Ordinal) && !value.Any(Char.IsControl) &&
                value.IndexOfAny(InvalidChars)<0 && !Device.IsMatch(value);
        }
        internal static string Relative(string name){
            const string prefix="plugins-"+Revision+"/";
            if(name==null || !name.StartsWith(prefix,StringComparison.Ordinal) || name.Length>1024 ||
                name.Contains("\\") || name.Contains("%"))throw Invalid();
            string tail=name.Substring(prefix.Length);
            if(tail=="")return "";
            if(tail.EndsWith("/",StringComparison.Ordinal))tail=tail.Substring(0,tail.Length-1);
            if(tail.Split('/').Any(x=>!Segment(x) || x.Equals(".git",StringComparison.OrdinalIgnoreCase)))throw Invalid();
            return tail.Replace('/','\\');
        }
        // Validate the whole tree before creating anything. Directory entries
        // may be implicit or appear after their children in a ZIP.
        static Dictionary<string,ZipArchiveEntry> Plan(ZipArchive zip,HashSet<string> dirs){
            if(zip.Entries.Count==0 || zip.Entries.Count>30000)throw Invalid();
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var files=new Dictionary<string,ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            long total=0;
            foreach(var entry in zip.Entries){
                string path=Relative(entry.FullName);
                bool dir=entry.FullName.EndsWith("/",StringComparison.Ordinal);
                int unix=entry.ExternalAttributes>>28 & 15;
                if(!names.Add(path) || (entry.ExternalAttributes&0x400)!=0 ||
                   (unix!=0 && unix!=(dir?4:8)) || (dir?entry.Length!=0:(entry.ExternalAttributes&0x10)!=0) ||
                   entry.Length<0 || entry.Length>32*1024*1024 || (total+=entry.Length)>300L*1024*1024)throw Invalid();
                if(path=="")continue;
                if(!dir){
                    if(dirs.Contains(path))throw Invalid();
                    files.Add(path,entry);
                }
                for(string parent=dir?path:Path.GetDirectoryName(path);!String.IsNullOrEmpty(parent);parent=Path.GetDirectoryName(parent)){
                    if(files.ContainsKey(parent))throw Invalid();
                    if(!dirs.Add(parent))break;
                    if(dirs.Count>30000)throw Invalid();
                }
            }
            return files;
        }
        // A path name is not proof of ownership. Compare Windows file IDs
        // before cleanup, after renaming, and again when the CLI returns.
        [StructLayout(LayoutKind.Sequential)]
        struct FileInfoNative {
            public uint Attributes,CreatedLow,CreatedHigh,AccessLow,AccessHigh,WriteLow,WriteHigh;
            public uint Volume,SizeHigh,SizeLow,Links,High,Low;
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint mode,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle file,out FileInfoNative info);
        static string Identity(SafeFileHandle file,bool directory){
            FileInfoNative info;
            if(file.IsInvalid || !GetFileInformationByHandle(file,out info) ||
                (info.Attributes&0x400)!=0 || ((info.Attributes&0x10)!=0)!=directory ||
                (!directory && info.Links!=1) || (info.High==0 && info.Low==0))throw new IOException();
            return info.Volume+"-"+info.High+"-"+info.Low;
        }
        static string Identity(string path,bool directory=true){
            // Open reparse points themselves, never their destinations.
            using(var handle=CreateFileW(Packages.Extended(path),0x80,7,IntPtr.Zero,3,0x02200000,IntPtr.Zero)){
                return Identity(handle,directory);
            }
        }
        sealed class CreatedPath {
            internal string Path,Id;
            internal bool Directory;
        }
        [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool CreateDirectoryW(string path,IntPtr security);
        static void NewFolder(string path,List<CreatedPath> created){
            if(!CreateDirectoryW(Packages.Extended(path),IntPtr.Zero))throw new IOException();
            created.Add(new CreatedPath{Path=path,Directory=true,Id=Identity(path)});
        }
        static void CopyEntry(Stream input,Stream output,long length,byte[] buffer){
            int n;
            while((n=input.Read(buffer,0,buffer.Length))>0){
                if(n>length)throw Invalid();
                output.Write(buffer,0,n);
                length-=n;
            }
            if(length!=0)throw Invalid();
        }
        static void Extract(byte[] bytes,string stage,List<CreatedPath> created){
            using(var input=new MemoryStream(bytes,false))
            using(var zip=new ZipArchive(input,ZipArchiveMode.Read)){
                var dirs=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var files=Plan(zip,dirs);
                NewFolder(stage,created);
                foreach(var dir in dirs.OrderBy(x=>x.Length)){
                    string path=Path.Combine(stage,dir);
                    if(!RealDirectory(Path.GetDirectoryName(path)))throw Invalid();
                    NewFolder(path,created);
                }
                var buffer=new byte[65536];
                foreach(var item in files){
                    string path=Path.Combine(stage,item.Key);
                    if(!RealDirectory(Path.GetDirectoryName(path)))throw Invalid();
                    using(var content=item.Value.Open())
                    using(var file=new FileStream(Packages.Extended(path),FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                        created.Add(new CreatedPath{Path=path,Id=Identity(file.SafeFileHandle,false)});
                        CopyEntry(content,file,item.Value.Length,buffer);
                    }
                }
            }
            if(!Valid(stage))throw Invalid();
        }
        static void CleanStage(string home,string stage,List<CreatedPath> created){
            try{
                CheckRoot(home);
                for(int i=created.Count-1;i>=0;i--){
                    var item=created[i];
                    string path=item.Path;
                    if((path!=stage && !path.StartsWith(stage+"\\",StringComparison.OrdinalIgnoreCase)) ||
                        !RealDirectory(Path.GetDirectoryName(path)) || Identity(path,item.Directory)!=item.Id)return;
                    if(item.Directory)Directory.Delete(Packages.Extended(path),false);
                    else File.Delete(Packages.Extended(path));
                }
            }catch(Exception){} // Leave unexpected or locked files alone.
        }
    }
}
