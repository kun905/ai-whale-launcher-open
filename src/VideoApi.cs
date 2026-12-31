// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace AIWhale {
    internal enum VideoUploadMode { Disabled, Local, RunningHub }
    internal static class VideoPolicy {
        internal const string Mode="text-v1";
        internal const string ReferenceMode="url-v1";
        internal const string RunningHubUpload="runninghub-v1";
        internal const string DefaultModel="rh-seedance-2.0-mini";
        internal static readonly string[] Models={DefaultModel,"rh-seedance-2.0-fast","rh-seedance-2.0",
            "rh-seedance-2.5-flash","rh-seedance-2.5","rh-seedance-2.6-flash","rh-seedance-2.6"};
        internal static readonly string[] Ratios={"16:9","9:16","1:1","4:3","3:4","21:9","adaptive"};
        internal static bool GroupOK(long id){return id>0 && !Group.IsTier(id);}
        internal static bool HasBinding(Account a){
            return a!=null && a.device_id>0 && a.video!=null && a.video.mode==Mode && GroupOK(a.video.group_id);
        }
        internal static string[] Allowed(Account a){
            if(!HasBinding(a) || !a.video.available || a.video.models==null)return new string[0];
            return Models.Where(x=>a.video.models.Contains(x)).ToArray();
        }
        internal static bool SameChoices(Account a,Account b){
            if(a==null || b==null || a.video==null || b.video==null)return (a==null || a.video==null) && (b==null || b.video==null);
            return a.video.enabled==b.video.enabled && a.video.group_id==b.video.group_id &&
                a.video.can_poll==b.video.can_poll && References(a)==References(b) &&
                UploadMode(a)==UploadMode(b) && Allowed(a).SequenceEqual(Allowed(b));
        }
        internal static bool Enabled(Account a){return a!=null && a.video!=null && a.video.enabled;}
        internal static bool References(Account a){return a!=null && a.video!=null && a.video.reference_mode==ReferenceMode;}
        internal static VideoUploadMode UploadMode(Account a){
            if(!References(a) || !Enabled(a) || !a.video.can_submit || Allowed(a).Length==0)return VideoUploadMode.Disabled;
            switch(a.video.upload_mode){
                case "local-v1":return VideoUploadMode.Local;
                case RunningHubUpload:return VideoUploadMode.RunningHub;
                default:return VideoUploadMode.Disabled;
            }
        }
        internal static VideoUploadMode UploadMode(Account a,VideoGrant grant){
            if(!HasBinding(a) || a.device_id!=grant.device || a.video.group_id!=grant.group)return VideoUploadMode.Disabled;
            return UploadMode(a);
        }
        internal static bool RequestID(string id){return id!=null && Regex.IsMatch(id,@"\A[0-9a-f]{32}\z");}
        internal static bool ReceiptID(string id){
            return id!=null && Regex.IsMatch(id,@"\Arhv_[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\z");
        }
        internal static string Money(decimal n){return n.ToString("0.00######",CultureInfo.InvariantCulture);}
        internal static string Label(string m){
            if(!Models.Contains(m))throw new Notice("请从本机可用的视频模型中选择。");
            return "Seedance "+m.Substring("rh-seedance-".Length).Replace("-mini"," Mini").Replace("-fast"," Fast").Replace("-flash"," Flash");
        }
        internal static string Digest(string text){return IO.Hash(IO.Utf8.GetBytes(text));}
        internal static string ID(long id){return id.ToString(CultureInfo.InvariantCulture);}
    }

    internal sealed class VideoInput {
        internal string Prompt,Model,Resolution,Ratio;
        internal int Seconds;
        internal bool Audio;
        internal string FirstFrame,LastFrame;
        internal string[] ReferenceImages=new string[0],ReferenceVideos=new string[0],ReferenceAudios=new string[0];
        internal bool HasFrames {get{return !String.IsNullOrEmpty(FirstFrame);}}
        internal bool HasReferences {get{return ReferenceImages.Length>0 || ReferenceVideos.Length>0 || ReferenceAudios.Length>0;}}
        internal string ReferenceSummary {get{
            if(HasFrames)return "首帧"+(String.IsNullOrEmpty(LastFrame)?"":" + 尾帧");
            if(!HasReferences)return "无参考素材";
            return "参考图 "+ReferenceImages.Length+" 张 · 参考视频 "+ReferenceVideos.Length+" 个 · 参考音频 "+ReferenceAudios.Length+" 个";
        }}
        internal string Summary {get{return VideoPolicy.Label(Model)+"  ·  "+Seconds+" 秒  ·  "+Resolution+"  ·  "+Ratio+"  ·  "+(Audio?"有声":"无声")+"  ·  "+ReferenceSummary;}}
        internal object[] Content(string text){
            var content=new List<object>{new {type="text",text}};
            if(HasFrames){
                content.Add(new {type="image_url",role="first_frame",image_url=new {url=FirstFrame}});
                if(!String.IsNullOrEmpty(LastFrame))content.Add(new {type="image_url",role="last_frame",image_url=new {url=LastFrame}});
            }else{
                foreach(var url in ReferenceImages)content.Add(new {type="image_url",role="reference_image",image_url=new {url}});
                foreach(var url in ReferenceVideos)content.Add(new {type="video_url",role="reference_video",video_url=new {url}});
                foreach(var url in ReferenceAudios)content.Add(new {type="audio_url",role="reference_audio",audio_url=new {url}});
            }
            return content.ToArray();
        }
        internal byte[] Body(){
            return IO.Utf8.GetBytes(IO.Serialize(new {model=Model,duration=Seconds,resolution=Resolution,ratio=Ratio,
                generate_audio=Audio,content=Content(Prompt)}));
        }
        static T Value<T>(IDictionary<string,object> data,string name,T fallback){
            object v;
            if(!data.TryGetValue(name,out v))return fallback;
            if(!(v is T))throw Invalid();
            return (T)v;
        }
        static string[] Strings(IDictionary<string,object> data,string name){
            object raw;
            if(!data.TryGetValue(name,out raw))return new string[0];
            var list=raw as IList;
            if(list==null || list.Count>30 || list.Cast<object>().Any(v=>!(v is string)))throw Invalid();
            return list.Cast<string>().ToArray();
        }
        static string URL(IDictionary<string,object> data,string name){
            object raw;
            if(!data.TryGetValue(name,out raw))return null;
            var value=raw as string;
            if(String.IsNullOrWhiteSpace(value))throw Invalid();
            try{VideoDownload.Address(value.Trim());}catch{throw Invalid();}
            if(value.Length>4096)throw Invalid();
            return value.Trim();
        }
        static string[] URLs(IDictionary<string,object> data,string name){
            var values=Strings(data,name);
            foreach(var value in values){try{VideoDownload.Address(value.Trim());}catch{throw Invalid();}if(value.Trim().Length>4096)throw Invalid();}
            return values.Select(x=>x.Trim()).ToArray();
        }
        static int[] Limits(string model){
            if(model.StartsWith("rh-seedance-2.0",StringComparison.Ordinal))return new[]{9,3,3};
            if(model=="rh-seedance-2.5-flash" || model=="rh-seedance-2.6-flash")return new[]{10,5,5};
            return new[]{30,10,10};
        }
        static Notice Invalid(){return new Notice("请检查视频参数。仅支持 4–15 秒、480p / 720p、指定画面比例和公开 HTTPS 参考地址。首尾帧不能与全能参考混用，暂不接受本地文件路径或自定义输出路径。");}
        internal static VideoInput Parse(IDictionary<string,object> data,string[] allowed,bool estimate){
            var fields=new[]{"prompt","model","duration","resolution","ratio","generate_audio","first_frame_url","last_frame_url","reference_images","reference_videos","reference_audios"};
            if(data==null || data.Keys.Except(fields).Any())throw Invalid();
            var v=new VideoInput();
            v.Model=Value(data,"model",allowed.FirstOrDefault());
            if(!allowed.Contains(v.Model) || !VideoPolicy.Models.Contains(v.Model))throw new Notice("VIDEO_MODEL_UNAVAILABLE · 请刷新启动器中的可用模型。");
            v.Seconds=Value(data,"duration",4);
            v.Ratio=Value(data,"ratio","16:9");
            v.Resolution=Value(data,"resolution",v.Model=="rh-seedance-2.6"?"720p":"480p");
            v.Audio=Value(data,"generate_audio",false);
            v.Prompt=Value(data,"prompt",estimate?"费用预估":"").Trim();
            v.FirstFrame=URL(data,"first_frame_url");
            v.LastFrame=URL(data,"last_frame_url");
            v.ReferenceImages=URLs(data,"reference_images");
            v.ReferenceVideos=URLs(data,"reference_videos");
            v.ReferenceAudios=URLs(data,"reference_audios");
            if(v.Prompt.Length==0 || v.Prompt.Length>4000 || v.Prompt.Count(c=>!Char.IsLowSurrogate(c))>2000 ||
               v.Prompt.Any(c=>Char.IsControl(c) && c!='\n' && c!='\r' && c!='\t') ||
               Regex.IsMatch(v.Prompt,@"[\u202A-\u202E\u2066-\u2069]") ||
               v.Seconds<4 || v.Seconds>15 || !VideoPolicy.Ratios.Contains(v.Ratio) ||
               (v.Resolution!="480p" && v.Resolution!="720p") || (v.Model=="rh-seedance-2.6" && v.Resolution!="720p"))throw Invalid();
            if(String.IsNullOrEmpty(v.FirstFrame) && !String.IsNullOrEmpty(v.LastFrame) ||
               !String.IsNullOrEmpty(v.FirstFrame) && v.ReferenceImages.Length+v.ReferenceVideos.Length+v.ReferenceAudios.Length>0 ||
               !String.IsNullOrEmpty(v.LastFrame) && v.ReferenceImages.Length+v.ReferenceVideos.Length+v.ReferenceAudios.Length>0)throw Invalid();
            var limits=Limits(v.Model);
            if(v.ReferenceImages.Length>limits[0] || v.ReferenceVideos.Length>limits[1] || v.ReferenceAudios.Length>limits[2] ||
               v.Model.StartsWith("rh-seedance-2.0",StringComparison.Ordinal) && v.ReferenceAudios.Length>0 &&
               v.ReferenceImages.Length+v.ReferenceVideos.Length==0)throw Invalid();
            // Pricing does not depend on the prompt. A free estimate never transmits the creative text.
            if(estimate)v.Prompt="费用预估";
            if(v.Body().Length>32768)throw Invalid();
            return v;
        }
    }

    internal sealed class VideoQuote {
        public long device_id {get;set;}
        public long group_id {get;set;}
        public decimal hold_balance {get;set;}
        public decimal? balance {get;set;}
        public string model {get;set;}
        public int duration {get;set;}
        public string ratio {get;set;}
        public string resolution {get;set;}
        public bool? generate_audio {get;set;}
        public string token {get;set;}
        internal string Destination;
        internal void Verify(VideoInput v,long device,long group){
            if(device<=0 || device_id!=device || group_id!=group || !VideoPolicy.GroupOK(group) ||
               model!=v.Model || duration!=v.Seconds || ratio!=v.Ratio || resolution!=v.Resolution ||
               generate_audio!=v.Audio || hold_balance<=0 || !balance.HasValue)
                throw new Notice("VIDEO_QUOTE_CHANGED · 报价与当前设备或参数不符，未提交。");
        }
        internal string Detail {get{return "预计冻结 "+VideoPolicy.Money(hold_balance)+"，当前可用余额 "+VideoPolicy.Money(balance.Value)+"（站内余额单位）。";}}
    }
    internal sealed class VideoResult {
        public sealed class Content {public string video_url {get;set;}}
        public sealed class Error {public string code {get;set;}}
        public sealed class Usage {public decimal? cost_balance {get;set;}}
        public string id {get;set;}
        public string model {get;set;}
        public string status {get;set;}
        public int duration {get;set;}
        public string resolution {get;set;}
        public Content content {get;set;}
        public Error error {get;set;}
        public Usage usage {get;set;}
    }
    // Session only visits /launcher. The gateway accepts a short-lived exact-order
    // permit or a separate read-only permit. Neither ever follows a redirect.
    internal class VideoApi {
        readonly bool references;
        internal VideoApi(bool includeReferences=false){references=includeReferences;}
        const string Tasks="/api/v3/contents/generations/tasks";
        static string Send(string route,string bearer,byte[] body,string id){
            var req=Net.Request(Net.Site+route,body==null?12000:25000);
            req.KeepAlive=false;
            req.Headers[HttpRequestHeader.Authorization]="Bearer "+bearer;
            if(id!=null){
                if(!VideoPolicy.RequestID(id))throw new Notice("视频请求编号无效。");
                req.Headers["Idempotency-Key"]=id;
            }
            try{
                if(body!=null){
                    req.Method="POST";req.ContentType="application/json";req.ContentLength=body.Length;
                    using(var stream=req.GetRequestStream())stream.Write(body,0,body.Length);
                }
                using(var res=(HttpWebResponse)req.GetResponse()){
                    if(res.StatusCode!=HttpStatusCode.OK)throw new Notice("视频服务未返回有效回执。");
                    return IO.Utf8.GetString(Net.Read(res.GetResponseStream(),65536));
                }
            }catch(WebException ex){
                using(var res=ex.Response as HttpWebResponse){
                    int status=res==null?0:(int)res.StatusCode;
                    throw new Notice(status==400?"VIDEO_PARAMETERS · 请检查视频参数。":
                        status==401?"VIDEO_AUTH · 本次授权已失效，请刷新启动器。":
                        status==402?"VIDEO_BALANCE · 可用余额不足，请先充值。":
                        status==403?"VIDEO_UNAVAILABLE · 分组、权限或报价已变化。":
                        status==429?"VIDEO_BUSY · 视频通道繁忙，请先查看已有任务。":
                        "VIDEO_NETWORK · 视频服务暂时不可用。",status);
                }
            }
        }
        internal static byte[] QuoteBody(VideoInput input,byte[] committedBody){return QuoteBody(input,committedBody,false);}
        internal static byte[] QuoteBody(VideoInput input,byte[] committedBody,bool includeReferences){
            var digest=committedBody==null?"":IO.Hash(committedBody);
            if(!includeReferences)return IO.Utf8.GetBytes(IO.Serialize(new {model=input.Model,duration=input.Seconds,resolution=input.Resolution,
                ratio=input.Ratio,generate_audio=input.Audio,request_sha256=digest}));
            return IO.Utf8.GetBytes(IO.Serialize(new {model=input.Model,duration=input.Seconds,resolution=input.Resolution,
                ratio=input.Ratio,generate_audio=input.Audio,content=input.Content("quote"),request_sha256=digest}));
        }
        byte[] QuotePayload(VideoInput input,byte[] committedBody){return QuoteBody(input,committedBody,references);}
        internal virtual VideoQuote Quote(string session,string id,VideoInput input,byte[] committedBody){
            var r=IO.Parse<APIReply<VideoQuote>>(Send("/api/v1/launcher/video-quote",session,QuotePayload(input,committedBody),id));
            if(r==null || r.code!=0 || r.data==null)throw new Notice("VIDEO_QUOTE_UNAVAILABLE · 暂时无法报价，未提交。");
            return r.data;
        }
        internal static bool ValidToken(string token,long device){
            return token!=null && Regex.IsMatch(token,@"\Aawv1_"+VideoPolicy.ID(device)+@":[A-Za-z0-9_-]{43}\.[0-9]{10}\.[A-Za-z0-9_-]{43}\z");
        }
        internal virtual VideoResult Submit(string permit,string id,byte[] body){
            return IO.Parse<VideoResult>(Send(Tasks,permit,body,id));
        }
        internal virtual VideoResult Query(string session,long device,string receipt,string request){
            if(!VideoPolicy.RequestID(request) || (receipt!=null && !VideoPolicy.ReceiptID(receipt)))throw new Notice("本机视频回执无效。");
            var permit=Net.Call<Access>("video-token",null,session).token;
            if(!ValidToken(permit,device))throw new Notice("无法核实视频查询权限。");
            return IO.Parse<VideoResult>(Send(Tasks+"/"+(receipt??("rhv_request_"+request)),permit,null,null));
        }
        internal virtual void Download(string url,string output){VideoDownload.Fetch(url,output);}
    }
}
