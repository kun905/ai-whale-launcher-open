using System;
using System.IO;
using System.Threading;
using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace AIWhale {
    internal static class Updates {
        internal const string API="https://api.github.com/repos/kun905/ai-whale-downloads/releases/latest";
        internal const string Releases="https://github.com/kun905/ai-whale-downloads/releases/latest";
        internal const string Base="https://github.com/kun905/ai-whale-downloads/releases/download/";
        internal sealed class Release {
            public string tag_name {get;set;}
            public bool prerelease {get;set;}
            public bool draft {get;set;}
        }
        internal sealed class Manifest {
            public string tag {get;set;}
            public string setup {get;set;}
            public string portable {get;set;}
        }
        internal static bool IsNewer(Release r,string installed) {
            Version v,current;
            if(r==null || r.draft || r.prerelease || !Regex.IsMatch(r.tag_name??"", @"\Av(?:0|[1-9][0-9]{0,4})\.(?:0|[1-9][0-9]{0,4})\.(?:0|[1-9][0-9]{0,4})\z"))return false;
            var local=Regex.Match(installed??"", @"\A(\d+\.\d+\.\d+)(-beta\.\d+)?\z");
            if(!local.Success || !Version.TryParse(r.tag_name.Substring(1),out v) || !Version.TryParse(local.Groups[1].Value,out current))return false;
            return v>current || (v==current && local.Groups[2].Success);
        }
        internal static bool IsPortable { get {return File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"portable.txt"));} }
        internal static string FileName(string tag,bool portable) {
            return "AI-Whale-Launcher-"+tag.Substring(1)+"-windows-x64-"+(portable?"portable.zip":"setup.exe");
        }
        internal static bool Allowed(Uri uri){
            return uri.Scheme=="https" && uri.IsDefaultPort && String.IsNullOrEmpty(uri.UserInfo) &&
                (uri.Host=="github.com" || uri.Host=="api.github.com" || uri.Host=="release-assets.githubusercontent.com" || uri.Host=="objects.githubusercontent.com");
        }
        internal const int Limit=64*1024*1024;
        internal sealed class ProgressInfo {
            public string phase {get;set;}
            public long received {get;set;}
            public long total {get;set;}
            public bool cancellable {get;set;}
            internal ProgressInfo(string phase,long received=0,long total=0){
                this.phase=phase;this.received=received;this.total=total;
                cancellable=phase=="prepare" || phase=="download" || phase=="verify";
            }
        }
        internal static byte[] ReadBody(Stream stream,long length,int limit,CancellationToken token,Action<ProgressInfo> progress){
            if(length>limit || length==0 || length< -1)throw new Notice("更新下载大小不符合要求。");
            long total=Math.Max(0,length);
            var timer=Stopwatch.StartNew();
            using(var buffer=new MemoryStream()){
                byte[] block=new byte[65536];
                if(progress!=null)progress(new ProgressInfo("download",0,total));
                while(true){
                    token.ThrowIfCancellationRequested();
                    int n=stream.Read(block,0,block.Length);
                    if(n==0)break;
                    if(buffer.Length+n>limit || (total>0 && buffer.Length+n>total))throw new Notice("更新包超过预期大小，已停止下载。");
                    buffer.Write(block,0,n);
                    if(progress!=null && timer.ElapsedMilliseconds>=75){
                        progress(new ProgressInfo("download",buffer.Length,total));timer.Restart();
                    }
                }
                token.ThrowIfCancellationRequested();
                if(buffer.Length==0 || (total>0 && buffer.Length!=total))throw new Notice("下载中断，原版本未改动，请重试。");
                if(progress!=null)progress(new ProgressInfo("download",buffer.Length,total));
                return buffer.ToArray();
            }
        }
        static byte[] Get(string url,int limit,int timeout=15000,CancellationToken token=default(CancellationToken),Action<ProgressInfo> progress=null) {
            var uri=new Uri(url);
            for(int i=0;i<=4 && Allowed(uri);i++){
                token.ThrowIfCancellationRequested();
                var req=Net.Request(uri.AbsoluteUri,timeout);
                req.Accept="*/*";
                req.AutomaticDecompression=DecompressionMethods.None;
                using(token.Register(req.Abort))
                using(var res=(HttpWebResponse)req.GetResponse()){
                    if((int)res.StatusCode/100==3){
                        uri=new Uri(uri,res.Headers["Location"]);
                        continue;
                    }
                    if(res.StatusCode!=HttpStatusCode.OK)break;
                    using(var body=res.GetResponseStream())return ReadBody(body,res.ContentLength,limit,token,progress);
                }
            }
            throw new Notice("更新下载地址或文件大小不符合要求。");
        }
        internal static Release Latest() {
            try {
                var r=IO.Parse<Release>(IO.Utf8.GetString(Get(API,1024*1024,12000)));
                if(r==null || String.IsNullOrEmpty(r.tag_name))throw new InvalidDataException();
                return r;
            }catch(Exception){
                try {
                    var raw=Get(Releases+"/download/manifest.json",4096);
                    var sig=Get(Releases+"/download/manifest.sig",1024);
                    return new Release{tag_name=VerifyManifest(raw,sig,null).tag};
                }catch(Exception){throw new Notice("未能连接 GitHub，暂时无法检查启动器更新。");}
            }
        }
        internal static Manifest VerifyManifest(byte[] raw,byte[] sig,string tag) {
            using(var rsa=new RSACryptoServiceProvider(new CspParameters(24))) {
                rsa.PersistKeyInCsp=false;
                rsa.FromXmlString(IO.Utf8.GetString(Embedded.Read("publicKey")));
                if(!rsa.VerifyData(raw,CryptoConfig.MapNameToOID("SHA256"),sig))throw new Notice("新版清单签名校验失败，已停止下载。");
            }
            var m=IO.Parse<Manifest>(IO.Utf8.GetString(raw));
            if(m==null || (tag!=null && m.tag!=tag) ||
                !Regex.IsMatch(m.setup??"", @"\A[a-f0-9]{64}\z") || !Regex.IsMatch(m.portable??"", @"\A[a-f0-9]{64}\z"))
                throw new Notice("签名清单版本不匹配。");
            return m;
        }
        internal static string SaveVerified(string tag,bool portable,byte[] data,Manifest manifest){
            if(manifest==null || tag!=manifest.tag || !IsNewer(new Release{tag_name=tag},Build.Version) ||
                data==null || data.Length==0 || data.Length>Limit || IO.Hash(data)!=(portable?manifest.portable:manifest.setup))
                throw new Notice("文件校验失败，已停止更新。");
            string dir=UpdateTarget.Folder(Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string target=Path.Combine(dir,FileName(tag,portable));
            UpdateTarget.WriteNew(target,data);
            if(IO.HashFile(target)!=(portable?manifest.portable:manifest.setup))throw new Notice("更新包完整性校验失败。");
            return dir;
        }
        // Only the fresh, pre-handoff cache belongs to a cancelled verification.
        internal static void DiscardDownload(string dir,string tag,bool portable){
            try{
                if(!IsNewer(new Release{tag_name=tag},Build.Version) ||
                    !String.Equals(dir,UpdateTarget.Folder(Path.GetFileName(dir)),StringComparison.OrdinalIgnoreCase))return;
                foreach(string file in new[]{FileName(tag,portable),"manifest.json","manifest.sig"})
                    File.Delete(Path.Combine(dir,file));
                Directory.Delete(dir,false);
            }catch(Exception){} // Leave a locked cache alone. Never remove other files.
        }
        internal static string Download(string tag,bool portable,CancellationToken token,Action<ProgressInfo> progress){
            if(!IsNewer(new Release{tag_name=tag},Build.Version))throw new Notice("当前已是最新版本。");
            try{
                string url=Base+tag+"/";
                var raw=Get(url+"manifest.json",4096,15000,token);
                var sig=Get(url+"manifest.sig",1024,15000,token);
                var manifest=VerifyManifest(raw,sig,tag);
                var bytes=Get(url+FileName(tag,portable),Limit,90000,token,progress);
                token.ThrowIfCancellationRequested();
                progress(new ProgressInfo("verify",bytes.Length,bytes.Length));
                string dir=SaveVerified(tag,portable,bytes,manifest);
                UpdateTarget.WriteNew(Path.Combine(dir,"manifest.json"),raw);
                UpdateTarget.WriteNew(Path.Combine(dir,"manifest.sig"),sig);
                return dir;
            }catch(Notice){throw;}
            catch(Exception){
                token.ThrowIfCancellationRequested();
                throw new Notice("无法下载或校验更新包，当前版本未改动。请检查网络和可用空间后重试。");
            }
        }
    }
}
