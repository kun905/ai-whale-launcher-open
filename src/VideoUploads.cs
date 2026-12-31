// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;

namespace AIWhale {
    internal sealed class VideoMaterial {
        public string url {get;set;}
        public string sha256 {get;set;}
        public long expires_at {get;set;}
        internal const string Prefix=Net.Site+"/api/v1/launcher/video-material?token=";
        internal bool Trusted {get{return url!=null && url.StartsWith(Prefix,StringComparison.Ordinal) &&
            Regex.IsMatch(url.Substring(Prefix.Length),@"\A[0-9a-f]{64}\z");}}
        internal bool Usable(VideoLocal file){
            return Trusted && sha256==file.Sha256 && expires_at>VideoJobs.Now+300 && expires_at<=VideoJobs.Now+1920;
        }
    }

    // Only fixed launcher endpoints receive a session. Neither response bodies
    // nor remote URLs are included in user-facing errors or job journals.
    internal class VideoUploadClient {
        internal static HttpWebRequest UploadRequest(string session,VideoLocal file,VideoUploadMode mode){
            if(mode!=VideoUploadMode.Local && mode!=VideoUploadMode.RunningHub)throw Failure(403);
            var req=Net.Request(Net.Site+"/api/v1/launcher/video-upload?kind="+file.Kind,120000);
            req.Method="POST";
            req.Headers[HttpRequestHeader.Authorization]="Bearer "+session;
            // The launcher never receives a RunningHub API key or sends its
            // device credential to a provider URL. Only Sub2API forwards bytes.
            if(mode==VideoUploadMode.RunningHub)req.Headers["X-AIWhale-Upload-Mode"]=VideoPolicy.RunningHubUpload;
            req.ContentType=file.Mime;
            req.ContentLength=file.Bytes.Length;
            req.AllowWriteStreamBuffering=false;
            req.KeepAlive=false;
            return req;
        }
        internal virtual VideoMaterial Upload(string session,VideoLocal file,VideoUploadMode mode,CancellationToken cancel){
            var req=UploadRequest(session,file,mode);
            try{
                using(cancel.Register(req.Abort)){
                    cancel.ThrowIfCancellationRequested();
                    using(var stream=req.GetRequestStream())stream.Write(file.Bytes,0,file.Bytes.Length);
                    using(var res=(HttpWebResponse)req.GetResponse()){
                        if(res.StatusCode!=HttpStatusCode.OK)throw Failure((int)res.StatusCode);
                        var r=IO.Parse<APIReply<VideoMaterial>>(IO.Utf8.GetString(Net.Read(res.GetResponseStream(),8192)));
                        if(r==null || r.code!=0 || r.data==null)throw Failure(0);
                        return r.data;
                    }
                }
            }catch(WebException e){
                using(var res=e.Response as HttpWebResponse){throw Failure(res==null?0:(int)res.StatusCode);}
            }catch(Notice){throw;}
            catch{throw Failure(0);}
        }
        internal virtual void Release(string session,VideoMaterial media,CancellationToken cancel){
            if(!media.Trusted)return;
            var req=Net.Request(media.url,2500);
            req.Method="DELETE";
            req.Headers[HttpRequestHeader.Authorization]="Bearer "+session;
            try{
                using(cancel.Register(req.Abort))
                using(var res=(HttpWebResponse)req.GetResponse()){}
            }catch(WebException e){if(e.Response!=null)e.Response.Close();}
        }
        static Notice Failure(int status){
            var reason=status==413?"文件超过上传上限。":status==415 || status==400?"文件格式或内容不受支持。":
                status==401 || status==403?"请检查当前设备授权和视频开关。":
                status==409?"上传方式已变化，请刷新账户后核对。":
                status==429?"上传过于频繁或临时空间不足，请稍后再试。":"请检查网络和服务状态。";
            return new Notice("VIDEO_UPLOAD_FAILED · 素材未能上传。"+reason+"未提交视频，请勿自动重试。",status);
        }
    }

    // One uncommitted estimate per MCP process. Consent applies only to the
    // selected upload mode, grant, project, roles, order, paths and bytes.
    internal sealed class VideoUploadCache {
        internal string key;
        internal VideoMaterial[] media;
        internal long until;
        internal void Clear(){key=null;media=null;until=0;}
    }

    internal sealed class VideoUploads:IDisposable {
        readonly VideoUploadClient client;
        readonly VideoUploadCache cache;
        readonly Func<VideoLocal[],VideoUploadMode,CancellationToken,bool> ask;
        readonly string session,scope;
        readonly Action guard;
        readonly CancellationToken stop;
        readonly List<VideoMaterial> owned=new List<VideoMaterial>();
        readonly List<VideoLocal> files=new List<VideoLocal>();
        readonly List<Action<string>> slots=new List<Action<string>>();
        readonly List<string> roles=new List<string>();
        readonly Dictionary<string,object> args;
        readonly string[] models;
        readonly bool estimate;
        readonly VideoUploadMode mode;
        int total;
        string key;
        internal VideoInput Input {get;private set;}
        internal bool Local {get{return files.Count!=0;}}
        internal VideoUploads(string session,string scope,VideoUploadCache cache,VideoUploadClient client,
            Func<VideoLocal[],VideoUploadMode,CancellationToken,bool> ask,Action guard,CancellationToken stop,
            VideoUploadMode mode,string[] models,bool estimate,Dictionary<string,object> source){
            this.session=session;this.scope=scope;this.cache=cache;this.client=client;
            this.ask=ask;this.guard=guard;this.stop=stop;this.mode=mode;
            this.estimate=estimate;this.models=models;
            args=new Dictionary<string,object>(source);
            bool first=args.ContainsKey("first_frame_path") || args.ContainsKey("first_frame_url");
            bool last=args.ContainsKey("last_frame_path") || args.ContainsKey("last_frame_url");
            if((last && !first) || (first && new[]{"reference_images","reference_videos","reference_audios"}.Any(
                field=>args.ContainsKey(field) && args[field] is IList && ((IList)args[field]).Count>0)))
                throw new Notice("VIDEO_PARAMETERS · 尾帧需要首帧，且首尾帧不能与全能参考混用。");
            Frame("first_frame");Frame("last_frame");
            References("reference_images","image");
            References("reference_videos","video");
            References("reference_audios","audio");
            // Validate model, role combinations, counts, prompt and URL syntax
            // before the first consent request or upload. Never send this draft.
            Input=VideoInput.Parse(args,models,estimate);
        }
        static Notice Invalid(){return new Notice("VIDEO_PARAMETERS · 请检查首尾帧或参考素材的格式和数量。");}
        void Bind(string path,string kind,string role,Action<string> set){
            if(mode!=VideoUploadMode.Local && mode!=VideoUploadMode.RunningHub)
                throw new Notice("VIDEO_UPLOAD_UNAVAILABLE · 当前设备或服务端尚未开放本地上传。请检查视频开关，或使用可公开访问的 HTTPS 素材链接。");
            if(String.IsNullOrWhiteSpace(path) || path.Length>4096)throw Invalid();
            stop.ThrowIfCancellationRequested();
            var file=VideoLocal.Read(path,kind);
            total+=file.Bytes.Length;
            if(total>80*1024*1024)throw new Notice("VIDEO_MEDIA_LIMIT · 本次本地素材合计不能超过 80 MiB。");
            files.Add(file);roles.Add(role);slots.Add(set);
            set("https://local.invalid/"+file.Sha256);
        }
        void Frame(string name){
            object value;
            if(!args.TryGetValue(name+"_path",out value))return;
            if(args.ContainsKey(name+"_url"))throw Invalid();
            args.Remove(name+"_path");
            Bind(value as string,"image",name,url=>args[name+"_url"]=url);
        }
        void References(string field,string kind){
            object value;
            if(!args.TryGetValue(field,out value))return;
            var list=value as IList;
            if(list==null || list.Count>(kind=="image"?30:10))throw Invalid();
            var values=new string[list.Count];
            for(int i=0;i<values.Length;i++){
                int index=i;
                string item=list[i] as string;
                if(String.IsNullOrWhiteSpace(item))throw Invalid();
                if(item.TrimStart().StartsWith("https://",StringComparison.OrdinalIgnoreCase))values[i]=item;
                else Bind(item,kind,field+"/"+i,url=>values[index]=url);
            }
            args[field]=values;
        }
        internal VideoInput Resolve(){
            guard();stop.ThrowIfCancellationRequested();
            if(!Local)return Input;
            key=VideoPolicy.Digest(IO.Serialize(new {scope,mode,grant=VideoPolicy.Digest(session),files=files.Select((f,i)=>new {role=roles[i],f.Path,f.Sha256}).ToArray()}));
            if(cache.key==key && cache.until>VideoJobs.Now && cache.media!=null && cache.media.Length==files.Count &&
                cache.media.Select((m,i)=>m.Usable(files[i])).All(x=>x)){
                owned.AddRange(cache.media);
                cache.Clear();
            }else{
                cache.Clear();
                if(!ask(files.ToArray(),mode,stop) || stop.IsCancellationRequested)
                    throw new Notice("VIDEO_UPLOAD_CANCELLED · 已取消或确认超时，未上传、未扣费。请勿自动重试。");
                using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop)){
                    deadline.CancelAfter(150000);
                    foreach(var file in files){
                        guard();deadline.Token.ThrowIfCancellationRequested();
                        var media=client.Upload(session,file,mode,deadline.Token);
                        if(media!=null && media.Trusted)owned.Add(media);
                        if(media==null || !media.Usable(file))
                            throw new Notice("VIDEO_UPLOAD_INVALID · 无法核实文件或上传凭据，未提交视频。");
                    }
                }
            }
            guard();stop.ThrowIfCancellationRequested();
            for(int i=0;i<slots.Count;i++)slots[i](owned[i].url);
            return VideoInput.Parse(args,models,estimate);
        }
        internal void RememberEstimate(){
            if(!Local)return;
            // Only a successfully quoted set may be reused for a subsequent create.
            cache.key=key;cache.until=VideoJobs.Now+600;cache.media=owned.ToArray();
            owned.Clear();
        }
        // Once submission starts, a timeout may mean the provider already has
        // the task. Leave release of the short-lived handle to the server.
        internal void Submitted(){owned.Clear();}
        public void Dispose(){
            if(owned.Count==0)return;
            using(var budget=new CancellationTokenSource(6000)){
                foreach(var m in owned){
                    if(budget.IsCancellationRequested)break;
                    try{client.Release(session,m,budget.Token);}catch{} // Server TTL remains the fallback.
                }
            }
            owned.Clear();
        }
    }
}
