using System;
using System.IO;
using System.Net;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AIWhale {
    internal sealed class Notice : Exception {
        internal readonly int Status;
        internal Notice(string text, int status = 0):base(text) { Status=status; }
    }

    internal static class IO {
        internal static readonly UTF8Encoding Utf8 = new UTF8Encoding(false,true);
        internal static string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AIWhale","Launcher");
        internal static string Data(string name) { return Path.Combine(Root,name); }
        internal static JavaScriptSerializer Json() { return new JavaScriptSerializer {MaxJsonLength=1024*1024,RecursionLimit=32}; }
        internal static string Serialize(object obj) { return Json().Serialize(obj); }
        internal static T Parse<T>(string text) { return Json().Deserialize<T>(text); }
        internal static string Hex(byte[] source) { return BitConverter.ToString(source).Replace("-","").ToLowerInvariant(); }
        internal static string Hash(byte[] bytes) { using(var h=SHA256.Create()) return Hex(h.ComputeHash(bytes)); }
        internal static string HashFile(string file) { using(var h=SHA256.Create()) using(var f=File.OpenRead(file)) return Hex(h.ComputeHash(f)); }
        internal static void Write(string path, byte[] bytes, byte[] expected=null) {
            string dir=Path.GetDirectoryName(path);
            Directory.CreateDirectory(dir);
            string tmp=Path.Combine(dir,".whale-"+Guid.NewGuid().ToString("N")+".tmp");
            try {
                using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                    f.Write(bytes,0,bytes.Length);
                    f.Flush(true);
                }
                if (File.Exists(path)) {
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint)!=0) throw new Notice("目标是链接，已保留原文件。");
                    if (expected!=null && !File.ReadAllBytes(path).SequenceEqual(expected)) throw new Notice("配置刚被其他程序修改，请重试。");
                    File.Replace(tmp,path,null);
                } else if(expected!=null && expected.Length!=0) throw new Notice("原设置已移动，请重新检查。");
                else File.Move(tmp,path);
            } finally { if(File.Exists(tmp)) File.Delete(tmp); }
        }
        internal static void Protect(string target, byte[] bytes) {
            Write(target,ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser));
        }
        internal static byte[] Unprotect(string target) {
            return ProtectedData.Unprotect(File.ReadAllBytes(target),null,DataProtectionScope.CurrentUser);
        }
        internal static string SessionFile { get {return Data("device.dpapi");} }
        internal static string ReadSession() {
            if(!File.Exists(SessionFile)) throw new Notice("请先登录 AI Whale。",401);
            string session;
            try { session=Utf8.GetString(Unprotect(SessionFile)); }
            catch(CryptographicException){throw new Notice("无法解密本机授权，请在网站撤销旧设备后重新登录。",401);}
            if(!Regex.IsMatch(session,@"\Aawdev_[0-9a-f]{64}\z")) throw new Notice("本机授权不可用，请重新登录。",401);
            return session;
        }
        internal static void SaveSession(string session) {
            if(session==null || !Regex.IsMatch(session,@"\Aawdev_[0-9a-f]{64}\z"))throw new Notice("未收到有效的设备授权。");
            Protect(SessionFile,Utf8.GetBytes(session));
        }
    }

    internal sealed class APIReply<T> { public int code {get;set;} public T data {get;set;} }
    internal sealed class Access { public string token {get;set;} }
    internal sealed class Group {
        internal static bool IsTier(long id){return id==3 || id==6 || id==25;}
        public long id {get;set;}
        public string name {get;set;}
        public decimal? rate {get;set;}
        public bool? subscription {get;set;}
    }
    internal sealed class ImageCapabilities {
        public bool available {get;set;}
        public bool enabled {get;set;}
        public bool can_submit {get;set;}
        public bool can_poll {get;set;}
        public long group_id {get;set;}
        public string group_name {get;set;}
        public string[] models {get;set;}
        public string[] operations {get;set;}
        public string billing {get;set;}
        public string mode {get;set;}
    }
    internal sealed class VideoCapabilities {
        public bool available {get;set;}
        public bool enabled {get;set;}
        public bool can_submit {get;set;}
        public bool can_poll {get;set;}
        public long group_id {get;set;}
        public string[] models {get;set;}
        public string mode {get;set;}
        public string reference_mode {get;set;}
        public string upload_mode {get;set;}
    }
    internal enum ImageResponseShape { Other, DisableOnly, Omitted }
    internal sealed class Account {
        public string name {get;set;}
        public string email {get;set;}
        public decimal? balance {get;set;}
        public decimal? today {get;set;}
        public long device_id {get;set;}
        public long group_id {get;set;}
        public string expires_at {get;set;}
        public bool enabled {get;set;}
        public Group[] groups {get;set;}
        public ImageCapabilities image {get;set;}
        public VideoCapabilities video {get;set;}
        internal ImageResponseShape ImageShape {get;set;}
    }
    internal sealed class Pair {
        public string code {get;set;}
        public string secret {get;set;}
        public string ticket {get;set;}
        public int expires_in {get;set;}
    }
    internal sealed class Exchange { public bool pending {get;set;} public string session {get;set;} }

    internal static class Net {
        internal const string Site="https://sub.aigcwhale.top";
        internal const string UserAgent="AIWhaleLauncher/" + Build.Version;
        internal static HttpWebRequest Request(string url,int timeout=15000) {
            var request=(HttpWebRequest)WebRequest.Create(url);
            request.UserAgent=UserAgent;
            request.AllowAutoRedirect=false;
            request.AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate;
            request.Timeout=timeout;
            request.ReadWriteTimeout=timeout;
            request.Method="GET";
            request.Accept="application/json";
            return request;
        }
        internal static byte[] Read(Stream s,int limit) {
            using(var output=new MemoryStream()){
                byte[] buffer=new byte[16384];
                int n;
                while((n=s.Read(buffer,0,buffer.Length))>0) {
                    if(output.Length+n>limit)throw new Notice("响应过大，已停止。");
                    output.Write(buffer,0,n);
                }
                return output.ToArray();
            }
        }
        // This origin and all paths are compiled in. No token crosses a redirect.
        internal static T Call<T>(string endpoint, object body, string session=null) where T:class {
            switch(endpoint){
                case "start": case "exchange": case "status": case "group": case "image": case "video": case "video-token": case "logout": case "token":break;
                default:throw new InvalidOperationException();
            }
            var req=Request(Site+"/api/v1/launcher/"+endpoint,10000);
            if(session!=null)req.Headers[HttpRequestHeader.Authorization]="Bearer "+session;
            try {
                if(endpoint!="status") {
                    req.Method="POST";
                    req.ContentType="application/json";
                    byte[] b=IO.Utf8.GetBytes(IO.Serialize(body??new object()));
                    req.ContentLength=b.Length;
                    using(var stream=req.GetRequestStream())stream.Write(b,0,b.Length);
                }
                using(var res=(HttpWebResponse)req.GetResponse()) {
                    if(res.StatusCode!=HttpStatusCode.OK)throw new Notice("网站未返回预期结果，请稍后重试。",502);
                    var value=IO.Parse<APIReply<T>>(IO.Utf8.GetString(Read(res.GetResponseStream(),256*1024)));
                    if(value==null || value.code!=0 || value.data==null)throw new Notice("授权服务没有返回有效数据。",502);
                    return value.data;
                }
            } catch(WebException ex) {
                using(var res=ex.Response as HttpWebResponse){
                    int status=res==null?0:(int)res.StatusCode;
                    switch(status) {
                        case 401: throw new Notice("本机授权已过期或被撤销，请重新登录。",401);
                        case 403: throw new Notice("账号或分组不可用，请刷新后再试。",403);
                        case 429: throw new Notice("操作较频繁，请稍后再试。",429);
                        default: throw new Notice("暂时无法连接 AI Whale，请检查网络后重试。",status);
                    }
                }
            }
        }
        internal static string Credential(string session=null) {
            var value=Call<Access>("token",null,session??IO.ReadSession()).token;
            if(value==null || !Regex.IsMatch(value,@"\Aaw1_[0-9]{1,19}\.[0-9]{10}\.[A-Za-z0-9_-]{43}\z"))throw new Notice("未收到有效的短期凭证。");
            return value;
        }
    }
}
