// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace AIWhale {
    internal static class VideoDownload {
        const long MaxBytes=512L*1024*1024;
        internal static string Project(){
            var path=Directory.GetCurrentDirectory();
            if(path.StartsWith(@"\\?\",StringComparison.Ordinal) && path.Length>6 && path[5]==':')path=path.Substring(4);
            return Path.GetFullPath(path).TrimEnd('\\');
        }
        static bool Within(string parent,string path){
            if(String.IsNullOrEmpty(parent))return false;
            parent=parent.TrimEnd('\\');
            return String.Equals(path,parent,StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(parent+"\\",StringComparison.OrdinalIgnoreCase);
        }
        // Only the inherited Codex process directory is eligible. Never use
        // a folder from the model, from a tool argument or from an API reply.
        internal static string ProjectOutput(string project,string home){
            if(String.IsNullOrWhiteSpace(project) || project.Length>144 || project.Length<4 ||
               !Char.IsLetter(project[0]) || project[1]!=':' || project[2]!='\\')return null;
            if(Within(home,project) || Within(IO.Root,project) ||
               String.Equals(project,Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),StringComparison.OrdinalIgnoreCase))return null;
            foreach(var place in new[]{Environment.SpecialFolder.Windows,Environment.SpecialFolder.ProgramFiles,
                    Environment.SpecialFolder.ProgramFilesX86,Environment.SpecialFolder.CommonApplicationData})
                if(Within(Environment.GetFolderPath(place),project))return null;
            if(project.Split('\\').Any(part=>new[]{".git",".codex",".ssh"}.Contains(part,StringComparer.OrdinalIgnoreCase)))return null;
            try{
                var folder=Path.Combine(project,"videos");
                CheckPath(folder);
                if(!Directory.Exists(project) || File.Exists(folder))return null;
                return folder;
            }catch{return null;}
        }
        internal static string OutputRoot(){
            var videos=Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            if(String.IsNullOrEmpty(videos)){
                var user=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if(String.IsNullOrEmpty(user))throw Invalid();
                videos=Path.Combine(user,"Videos");
            }
            return Path.Combine(videos,"AI Whale");
        }
        static Notice Invalid(){return new Notice("视频文件或下载地址未通过检查，可以在启动器内重新获取，切勿重复生成。");}
        internal static void CheckPath(string path){
            if(String.IsNullOrWhiteSpace(path) || path.Length<4 || path[1]!=':' || path[2]!='\\' ||
               path.IndexOf(':',2)>=0 || Path.GetFullPath(path)!=path)throw Invalid();
            for(var part=path;part!=null;part=Path.GetDirectoryName(part)){
                try{if((File.GetAttributes(part)&FileAttributes.ReparsePoint)!=0)throw Invalid();}
                catch(FileNotFoundException){}
                catch(DirectoryNotFoundException){}
            }
        }
        internal static Uri Address(string url){
            Uri u;
            if(String.IsNullOrEmpty(url) || url.Length>16384 || url.Contains("\\") || url.Any(Char.IsWhiteSpace) ||
               !Uri.TryCreate(url,UriKind.Absolute,out u) || u.Scheme!=Uri.UriSchemeHttps || !u.IsDefaultPort ||
               u.UserInfo!="" || u.Fragment!="" || u.HostNameType!=UriHostNameType.Dns ||
               !u.Host.Contains(".") || u.Host.EndsWith(".") || u.Host.EndsWith(".localhost",StringComparison.OrdinalIgnoreCase) ||
               u.Host.EndsWith(".local",StringComparison.OrdinalIgnoreCase) || u.IsLoopback)throw Invalid();
            return u;
        }
        internal static bool Public(IPAddress ip){
            if(ip==null || IPAddress.IsLoopback(ip))return false;
            if(ip.IsIPv4MappedToIPv6)ip=ip.MapToIPv4();
            var b=ip.GetAddressBytes();
            if(ip.AddressFamily==AddressFamily.InterNetworkV6){
                // Global unicast only. Exclude transition, special and documentation prefixes.
                return (b[0]&0xe0)==0x20 && !(b[0]==0x20 && (b[1]==2 || b[1]==1 &&
                    (b[2]<2 || b[2]==0xd && b[3]==0xb8))) && !(b[0]==0x3f && b[1]==0xff);
            }
            if(ip.AddressFamily!=AddressFamily.InterNetwork)return false;
            return !(b[0]==0 || b[0]==10 || b[0]==127 || b[0]>=224 ||
                b[0]==100 && b[1]>=64 && b[1]<=127 || b[0]==169 && b[1]==254 ||
                b[0]==172 && b[1]>=16 && b[1]<=31 ||
                b[0]==192 && (b[1]==168 || b[1]==0 || b[1]==88 && b[2]==99) ||
                b[0]==198 && (b[1]==18 || b[1]==19 || b[1]==51 && b[2]==100) ||
                b[0]==203 && b[1]==0 && b[2]==113);
        }
        static IPEndPoint Bind(ServicePoint point,IPEndPoint remote,int retry){
            if(!Public(remote.Address) || remote.Port!=443)throw Invalid();
            return null; // Default local interface, after checking the actual resolved peer.
        }
        internal static void Fetch(string url,string path){
            var u=Address(url);
            var request=(HttpWebRequest)WebRequest.Create(u);
            request.Method="GET";
            request.AllowAutoRedirect=false;
            request.AllowReadStreamBuffering=false;
            request.Proxy=null;
            request.Timeout=18000;
            request.ReadWriteTimeout=15000;
            request.KeepAlive=false;
            request.UseDefaultCredentials=false;
            request.Accept="video/mp4,application/octet-stream";
            request.ConnectionGroupName="WhaleVideo-"+Guid.NewGuid().ToString("N");
            request.ServicePoint.BindIPEndPointDelegate=Bind;
            try{
                using(var res=(HttpWebResponse)request.GetResponse()){
                    string type=(res.ContentType??"").Split(';')[0].Trim().ToLowerInvariant();
                    if(res.StatusCode!=HttpStatusCode.OK || (type!="video/mp4" && type!="application/octet-stream" &&
                       type!="binary/octet-stream") || !String.IsNullOrEmpty(res.ContentEncoding))throw Invalid();
                    using(var stream=res.GetResponseStream())Save(stream,res.ContentLength,path);
                }
            }catch(WebException ex){
                if(ex.Response!=null)ex.Response.Dispose();
                throw Invalid();
            }finally{request.ServicePoint.CloseConnectionGroup(request.ConnectionGroupName);}
        }
        static long ReadNumber(Stream f,int bytes){
            long n=0;
            for(int i=0;i<bytes;i++){
                int b=f.ReadByte();
                if(b<0 || n>MaxBytes)throw Invalid();
                n=n*256+b;
            }
            return n;
        }
        // Require a complete ISO BMFF container, not an HTML error page or a partial transfer.
        internal static bool Complete(Stream f){
            if(f.Length<48 || f.Length>MaxBytes)return false;
            f.Position=0;
            bool media=false,index=false;
            int boxes=0;
            byte[] name=new byte[4];
            while(f.Position<f.Length){
                var start=f.Position;
                if(++boxes>8192 || f.Length-start<8)return false;
                long size=ReadNumber(f,4);
                if(f.Read(name,0,4)!=4)return false;
                var tag=Encoding.ASCII.GetString(name);
                if(size==1)size=ReadNumber(f,8);
                else if(size==0)size=f.Length-start;
                if(size<f.Position-start || size>f.Length-start)return false;
                if(start==0 && (tag!="ftyp" || size<16))return false;
                if(tag=="moov" && size>8)index=true;
                if(tag=="mdat" && size>8)media=true;
                f.Position=start+size;
            }
            return media && index;
        }
        internal static void Save(Stream source,long expected,string path){
            if(expected>MaxBytes || expected==0 || expected< -1)throw Invalid();
            CheckPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            CheckPath(path);
            string temp=path+"."+Guid.NewGuid().ToString("N")+".part";
            bool owned=false;
            var time=Stopwatch.StartNew();
            try{
                using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)){
                    owned=true;
                    var buffer=new byte[65536];
                    for(;;){
                        int n=source.Read(buffer,0,buffer.Length);
                        if(n==0)break;
                        if(file.Length+n>MaxBytes || time.Elapsed.TotalSeconds>100)throw Invalid();
                        file.Write(buffer,0,n);
                    }
                    if(expected>=0 && file.Length!=expected || !Complete(file))throw Invalid();
                    file.Flush(true);
                }
                CheckPath(path);
                File.Move(temp,path);
                owned=false;
            }finally{if(owned)File.Delete(temp);}
        }
    }
}