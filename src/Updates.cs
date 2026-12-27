using System;
using System.IO;
using System.Threading;
using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace AIWhale {
    internal static class Updates {
        internal const string Releases=Net.Site+"/launcher-updates/";
        internal const string GitHubLatest="https://github.com/kun905/ai-whale-downloads/releases/latest";
        internal const string Base="https://github.com/kun905/ai-whale-downloads/releases/download/";
        const string StableTag=@"v(?:0|[1-9][0-9]{0,4})\.(?:0|[1-9][0-9]{0,4})\.(?:0|[1-9][0-9]{0,4})";
        static bool Stable(string tag){return Regex.IsMatch(tag??"", @"\A"+StableTag+@"\z");}
        sealed class Index {
            public string manifest {get;set;}
            public string signature {get;set;}
        }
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
            if(r==null || r.draft || r.prerelease || !Stable(r.tag_name))return false;
            var local=Regex.Match(installed??"", @"\A(\d+\.\d+\.\d+)(-beta\.\d+)?\z");
            if(!local.Success || !Version.TryParse(r.tag_name.Substring(1),out v) || !Version.TryParse(local.Groups[1].Value,out current))return false;
            return v>current || (v==current && local.Groups[2].Success);
        }
        internal static bool IsPortable { get {return File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"portable.txt"));} }
        internal static string FileName(string tag,bool portable) {
            return "AI-Whale-Launcher-"+tag.Substring(1)+"-windows-x64-"+(portable?"portable.zip":"setup.exe");
        }
        internal static bool Allowed(Uri uri){
            return uri.IsAbsoluteUri && uri.Scheme=="https" && uri.IsDefaultPort && String.IsNullOrEmpty(uri.UserInfo) &&
                (uri.Host=="github.com" || uri.Host=="release-assets.githubusercontent.com" || uri.Host=="objects.githubusercontent.com");
        }
        internal static bool AllowedMirror(Uri uri){
            if(!uri.IsAbsoluteUri || !uri.OriginalString.StartsWith(Releases,StringComparison.Ordinal))return false;
            var path=uri.OriginalString.Substring(Releases.Length);
            if(path=="latest.json")return true;
            var parts=path.Split('/');
            if(parts.Length!=2 || !Stable(parts[0]))return false;
            return parts[1]=="manifest.json" || parts[1]=="manifest.sig" ||
                parts[1]==FileName(parts[0],false) || parts[1]==FileName(parts[0],true);
        }
        internal const int Limit=64*1024*1024;
        internal sealed class ProgressInfo {
            public string phase {get;set;}
            public long received {get;set;}
            public long total {get;set;}
            public bool cancellable {get;set;}
            internal ProgressInfo(string phase,long received=0,long total=0){
                this.phase=phase;this.received=received;this.total=total;
                cancellable=phase=="prepare" || phase=="fallback" || phase=="download" || phase=="verify";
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
                if(buffer.Length==0 || (total>0 && buffer.Length!=total))throw new Unavailable();
                if(progress!=null)progress(new ProgressInfo("download",buffer.Length,total));
                return buffer.ToArray();
            }
        }
        // Only transport failures can switch origin. Never retry a failed integrity check.
        internal sealed class Unavailable : Exception {}
        internal delegate byte[] Fetch(string url,int limit,int timeout,CancellationToken token,Action<ProgressInfo> progress);
        internal static byte[] Get(string url,int limit,int timeout,CancellationToken token,Action<ProgressInfo> progress) {
            var uri=new Uri(url);
            bool primary=AllowedMirror(uri);
            using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(token)){
              deadline.CancelAfter(limit==Limit?180000:timeout);
              for(int i=0;i<=4 && (primary || Allowed(uri));i++){
                token.ThrowIfCancellationRequested();
                var req=Net.Request(uri.AbsoluteUri,timeout);
                req.Accept="*/*";
                req.AutomaticDecompression=DecompressionMethods.None;
                req.CachePolicy=new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.BypassCache);
                try{
                    using(deadline.Token.Register(req.Abort))
                    using(var res=(HttpWebResponse)req.GetResponse()){
                        if(!primary && (int)res.StatusCode/100==3 && !String.IsNullOrEmpty(res.Headers["Location"])){
                            uri=new Uri(uri,res.Headers["Location"]);
                            continue;
                        }
                        if(res.StatusCode!=HttpStatusCode.OK)break;
                        using(var body=res.GetResponseStream())return ReadBody(body,res.ContentLength,limit,token,progress);
                    }
                }catch(WebException ex){
                    var response=ex.Response as HttpWebResponse;
                    int status=response==null?0:(int)response.StatusCode;
                    if(ex.Response!=null)ex.Response.Close();
                    token.ThrowIfCancellationRequested();
                    if(status==404 || status==408 || status==429 || status>=500 ||
                       (status==0 && ex.Status!=WebExceptionStatus.TrustFailure && ex.Status!=WebExceptionStatus.SecureChannelFailure))
                        throw new Unavailable();
                    throw new Notice("更新站点验证失败或拒绝访问，已停止更新。");
                }catch(IOException){token.ThrowIfCancellationRequested();throw new Unavailable();}
                catch(ObjectDisposedException){
                    token.ThrowIfCancellationRequested();
                    if(deadline.IsCancellationRequested)throw new Unavailable();
                    throw;
                }
              }
            }
            throw new Notice("更新下载地址或文件大小不符合要求。");
        }
        internal static Release Latest(){return Latest(Get);}
        internal static Release Latest(Fetch fetch) {
            try {
                byte[] raw,sig;
                try {
                    // Keep the original signed bytes together even as a release is switched.
                    var index=IO.Parse<Index>(IO.Utf8.GetString(fetch(Releases+"latest.json",8192,6000,CancellationToken.None,null)));
                    raw=Convert.FromBase64String(index.manifest);
                    sig=Convert.FromBase64String(index.signature);
                }catch(Unavailable){
                    raw=fetch(GitHubLatest+"/download/manifest.json",4096,10000,CancellationToken.None,null);
                    sig=fetch(GitHubLatest+"/download/manifest.sig",1024,10000,CancellationToken.None,null);
                }
                var m=VerifyManifest(raw,sig,null);
                if(!Stable(m.tag))throw new Notice("更新清单不是正式版，已停止更新。");
                return new Release{tag_name=m.tag};
            }catch(Notice){throw;}
            catch(Unavailable){throw new Notice("暂时无法连接更新站和备用线路，请稍后重试。");}
            catch(Exception){throw new Notice("更新清单格式或签名异常，已停止更新。");}
        }
        internal static Manifest VerifyManifest(byte[] raw,byte[] sig,string tag) {
            if(raw==null || raw.Length==0 || raw.Length>4096 || sig==null || sig.Length==0 || sig.Length>1024)
                throw new Notice("更新清单或签名大小不符合要求。");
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
        internal sealed class Package {
            internal byte[] raw,sig,data;
            internal Manifest manifest;
        }
        internal static Package FetchPackage(string tag,bool portable,CancellationToken token,Action<ProgressInfo> progress,Fetch fetch){
            if(!Stable(tag))throw new Notice("仅支持更新至正式版。");
            foreach(string origin in new[]{Releases,Base}){
                token.ThrowIfCancellationRequested();
                bool primary=origin==Releases;
                if(!primary && progress!=null)progress(new ProgressInfo("fallback"));
                string url=origin+tag+"/";
                int timeout=primary?6000:10000;
                try{
                    var raw=fetch(url+"manifest.json",4096,timeout,token,null);
                    var sig=fetch(url+"manifest.sig",1024,timeout,token,null);
                    var manifest=VerifyManifest(raw,sig,tag);
                    var data=fetch(url+FileName(tag,portable),Limit,15000,token,progress);
                    token.ThrowIfCancellationRequested();
                    if(progress!=null)progress(new ProgressInfo("verify",data.Length,data.Length));
                    if(IO.Hash(data)!=(portable?manifest.portable:manifest.setup))throw new Notice("文件校验失败，已停止更新。");
                    return new Package{raw=raw,sig=sig,manifest=manifest,data=data};
                }catch(Unavailable){token.ThrowIfCancellationRequested();}
            }
            throw new Notice("更新站和备用线路均未能完成下载，请稍后重试。");
        }
        internal static string Download(string tag,bool portable,CancellationToken token,Action<ProgressInfo> progress){
            if(!IsNewer(new Release{tag_name=tag},Build.Version))throw new Notice("当前已是最新版本。");
            try{
                var pkg=FetchPackage(tag,portable,token,progress,Get);
                token.ThrowIfCancellationRequested();
                string dir=SaveVerified(tag,portable,pkg.data,pkg.manifest);
                UpdateTarget.WriteNew(Path.Combine(dir,"manifest.json"),pkg.raw);
                UpdateTarget.WriteNew(Path.Combine(dir,"manifest.sig"),pkg.sig);
                return dir;
            }catch(Notice){throw;}
            catch(Exception){
                token.ThrowIfCancellationRequested();
                throw new Notice("无法下载或校验更新包，当前版本未改动。请检查网络和可用空间后重试。");
            }
        }
    }
}
