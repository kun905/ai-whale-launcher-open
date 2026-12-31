// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace AIWhale {
    internal sealed class VideoMcp {
        const int MaxLine=65536;
        readonly object sync=new object();
        readonly VideoUploadCache uploads=new VideoUploadCache();
        readonly Stream stdout;
        CancellationTokenSource active;
        object request;
        bool initialized;
        string identity;
        internal VideoMcp(Stream output){stdout=output;}
        static object Property(string type,string help){return new {type,description=help};}
        static object Tool(string name,string description,Dictionary<string,object> properties,string[] required,bool read){
            return new {name,description,inputSchema=new {type="object",properties,required,additionalProperties=false},
                annotations=new {readOnlyHint=read,destructiveHint=name=="create_video",idempotentHint=read,openWorldHint=name!="list_video_tasks"}};
        }
        internal static object[] Tools(string[] models,bool references,VideoUploadMode mode=VideoUploadMode.Disabled){
            bool local=references && (mode==VideoUploadMode.Local || mode==VideoUploadMode.RunningHub);
            var fields=new Dictionary<string,object>{
                {"model",new {type="string",@enum=models,description="默认 "+models.First()+"。使用给出的真实模型名。"}},
                {"duration",new {type="integer",minimum=4,maximum=15,@default=4,description="秒数"}},
                {"ratio",new {type="string",@enum=VideoPolicy.Ratios,@default="16:9"}},
                {"resolution",new {type="string",@enum=new[]{"480p","720p"},description="通常默认 480p，2.6 标准版仅限 720p。"}},
                {"generate_audio",new {type="boolean",@default=false,description="是否同时生成声音，默认无声。"}}
            };
            if(references){
                fields["first_frame_url"]=new {type="string",format="uri",description="可选。公开 HTTPS 首帧图片地址。启动器不会上传本地文件。"};
                fields["last_frame_url"]=new {type="string",format="uri",description="可选。公开 HTTPS 尾帧图片地址，必须同时提供 first_frame_url。"};
                fields["reference_images"]=new {type="array",items=new {type="string",format="uri"},maxItems=30,description="可选。公开 HTTPS 参考图片地址。与首尾帧互斥。"};
                fields["reference_videos"]=new {type="array",items=new {type="string",format="uri"},maxItems=10,description="可选。公开 HTTPS 参考视频地址。与首尾帧互斥。"};
                fields["reference_audios"]=new {type="array",items=new {type="string",format="uri"},maxItems=10,description="可选。公开 HTTPS 参考音频地址。与首尾帧互斥。"};
            }
            if(local){
                fields["first_frame_path"]=Property("string","用户指定的本地首帧图片路径，和 first_frame_url 二选一。");
                fields["last_frame_path"]=Property("string","本地尾帧图片路径，需同时指定首帧。不要和 last_frame_url 重复。");
                fields["first_frame_url"]=Property("string","公开 HTTPS 首帧地址。使用本地文件时改填 first_frame_path。");
                fields["last_frame_url"]=Property("string","公开 HTTPS 尾帧地址。必须同时提供首帧。");
                fields["reference_images"]=new {type="array",items=new {type="string"},maxItems=30,description="按顺序填本地图片路径或 HTTPS 地址。JPEG、PNG、WebP，每张最多 10 MiB。"};
                fields["reference_videos"]=new {type="array",items=new {type="string"},maxItems=10,description="按顺序填本地 MP4 路径或 HTTPS 地址。每个最多 50 MiB。"};
                fields["reference_audios"]=new {type="array",items=new {type="string"},maxItems=10,description="按顺序填本地 WAV、MP3 路径或 HTTPS 地址。每个最多 10 MiB。"};
            }
            string promptDescription=local?"画面、动作和声音。用图片1、视频1、音频1指代素材，勿在提示词中写入本地路径。":references?
                "单段文字分镜、主体动作、镜头、光线与节奏。参考素材必须使用公开 HTTPS 地址。":
                "单段纯文字分镜、主体动作、镜头、光线与节奏。";
            var create=new Dictionary<string,object>(fields){
                {"prompt",new {type="string",minLength=1,maxLength=2000,description=promptDescription}}
            };
            string estimateDescription=references?
                "AI Whale 视频费用预估。可带首尾帧或参考素材地址，只询价，不提交任务、不扣费。展示站内预计冻结额，并告知最终按实际用量结算。":
                "AI Whale 视频费用预估。当前仅使用文字参数，只询价，不提交任务、不扣费。展示站内预计冻结额，并告知最终按实际用量结算。";
            string createDescription=references?
                "仅当用户明确要求生成视频时调用。每次只创建一条 Seedance 视频，支持首尾帧或公开 HTTPS 参考素材，AI Whale 会在本机另行确认费用。取消、超时、断线或待核对时绝不自动重发，改用 list_video_tasks 和 get_video_task。":
                "仅当用户明确要求生成视频时调用。每次只创建一条 Seedance 视频，AI Whale 会在本机另行确认费用。取消、超时、断线或待核对时绝不自动重发，改用 list_video_tasks 和 get_video_task。";
            if(local){
                string upload=mode==VideoUploadMode.RunningHub?
                    "确认上传后，AI Whale 会将原文件转交 RunningHub。本站凭据 30 分钟有效，官方链接约 1 天后失效。取消生成无法撤回已转交的文件。":
                    "确认上传后，AI Whale 临时保存原文件，链接 30 分钟后失效。";
                string media="仅使用用户明确指定的本地附件路径或 HTTPS 地址。首尾帧与全能参考互斥。本地文件合计最多 80 MiB。"+upload+"取消后不得自动重试。";
                estimateDescription="仅预估冻结额，不提交视频、不扣费。"+media;
                createDescription="仅当用户明确要求时生成一条视频。沿用询价的素材顺序，提交前另行确认费用。结果不明时查原单。"+media;
            }
            return new[]{
                Tool("estimate_video",estimateDescription,
                    fields,new string[0],!local),
                Tool("create_video",createDescription,
                    create,new[]{"prompt"},false),
                Tool("get_video_task","凭 task_id 或 request_id 查进度，成功后优先保存 MP4 到当前项目 videos 目录，下载失败可用同一编号重试。该操作不会重新生成。",
                    new Dictionary<string,object>{{"task_id",Property("string","创建结果的 task_id 或本机 request_id")}},new[]{"task_id"},false),
                Tool("list_video_tasks","列出当前项目和设备最近的 12 条视频任务，重开 Codex 或没收到回执时先用此工具，再查原任务。",new Dictionary<string,object>(),new string[0],true)
            };
        }
        internal static object Invoke(VideoJobs jobs,string[] models,string name,Dictionary<string,object> args,Func<VideoInput,VideoQuote,bool> confirm,VideoUploads media=null){
            switch(name){
                case "estimate_video":{
                    if(args.ContainsKey("prompt"))throw Bad();
                    var v=media==null?VideoInput.Parse(args,models,true):media.Resolve();
                    var q=jobs.Estimate(v);
                    if(media!=null)media.RememberEstimate();
                    return new {model=v.Model,duration=v.Seconds,resolution=v.Resolution,ratio=v.Ratio,generate_audio=v.Audio,reference_summary=v.ReferenceSummary,
                        hold_balance=q.hold_balance,sufficient_balance=q.balance>=q.hold_balance,
                        message="仅询价，未扣费。预计冻结 "+VideoPolicy.Money(q.hold_balance)+" 站内余额，实际结算可能更高。"};
                }
                case "create_video":{
                    var job=media!=null && media.Local?
                        jobs.Create(media.Input,confirm,media.Resolve,media.Submitted):
                        jobs.Create(VideoInput.Parse(args,models,false),confirm);
                    return jobs.Public(job);
                }
                case "get_video_task":{
                    object id;
                    if(args.Count!=1 || !args.TryGetValue("task_id",out id) || !(id is string))throw Bad();
                    return jobs.Public(jobs.Refresh((string)id,true));
                }
                case "list_video_tasks":
                    if(args.Count!=0)throw Bad();
                    return new {tasks=jobs.All().OrderByDescending(j=>j.created).Take(12).Select(j=>jobs.Public(j)).ToArray()};
                default:throw Bad();
            }
        }
        static Notice Bad(){return new Notice("VIDEO_PARAMETERS · 视频工具名称或参数无效。");}
        static object Field(IDictionary<string,object> obj,string key){
            object value;
            return obj!=null && obj.TryGetValue(key,out value)?value:null;
        }
        static bool HasReferenceArguments(IDictionary<string,object> args){
            if(args==null)return false;
            foreach(var key in new[]{"first_frame_url","last_frame_url","first_frame_path","last_frame_path","reference_images","reference_videos","reference_audios"})
                if(args.ContainsKey(key))return true;
            return false;
        }
        static string Exe {get{return Assembly.GetExecutingAssembly().Location;}}
        VideoGrant Current(out string session){
            var grant=VideoGrant.Connect(Exe,out session);
            lock(sync){
                if(identity!=null && identity!=grant.session_sha256)throw VideoGrant.Inactive();
                identity=grant.session_sha256;
            }
            return grant;
        }
        void Call(object id,Dictionary<string,object> data,CancellationTokenSource stop){
            try{
                string session;
                var g=Current(out session);
                string name=Field(data,"name") as string;
                var raw=Field(data,"arguments");
                var args=raw==null?new Dictionary<string,object>():raw as Dictionary<string,object>;
                if(args==null)throw Bad();
                bool references=false;
                var uploadMode=VideoUploadMode.Disabled;
                if((name=="estimate_video" || name=="create_video") && HasReferenceArguments(args)){
                    Account status;
                    try{status=Net.Call<Account>("status",null,session);}
                    catch{throw new Notice("VIDEO_REFERENCE_UNAVAILABLE · 当前服务端尚未开放参考素材，请先刷新启动器后再试。");}
                    references=VideoPolicy.References(status);
                    if(!references)throw new Notice("VIDEO_REFERENCE_UNAVAILABLE · 当前服务端尚未开放参考素材，请先刷新启动器后再试。");
                    uploadMode=VideoPolicy.UploadMode(status,g);
                }
                Action check=()=>{stop.Token.ThrowIfCancellationRequested();g.Recheck(Exe,session);};
                var project=VideoDownload.Project();
                var jobs=new VideoJobs(new VideoApi(references),session,g.device,g.group,check,null,project,g.home);
                check();
                string response;
                using(var media=references?new VideoUploads(session,g.activation+"/"+project,uploads,new VideoUploadClient(),
                    VideoLocal.Ask,check,stop.Token,uploadMode,g.models,name=="estimate_video",args):null){
                    var result=Invoke(jobs,g.models,name,args,(v,q)=>VideoConsent.Ask(v,q,stop.Token),media);
                    check();
                    response=IO.Serialize(result);
                }
                Finish(id,response,false,stop);
            }catch(Notice e){Finish(id,e.Message,true,stop);}
            catch{Finish(id,"VIDEO_UNAVAILABLE · 无法确认本次结果，请查原任务，勿自动重新提交。",true,stop);}
        }
        void Finish(object id,string text,bool failed,CancellationTokenSource stop){
            lock(sync){
                active=null;request=null;
                if(!stop.IsCancellationRequested)Reply(id,new {isError=failed,content=new[]{new {type="text",text}}});
                stop.Dispose();
            }
        }
        void Send(object message){
            var bytes=IO.Utf8.GetBytes(IO.Serialize(message)+"\n");
            lock(sync){
                try{stdout.Write(bytes,0,bytes.Length);stdout.Flush();}
                catch(IOException){if(active!=null)active.Cancel();}
            }
        }
        void Reply(object id,object result){Send(new {jsonrpc="2.0",id,result});}
        void Error(object id,int code,string message){Send(new {jsonrpc="2.0",id,error=new {code,message}});}
        internal void Line(string raw){
            Dictionary<string,object> msg;
            try{msg=IO.Parse<Dictionary<string,object>>(raw);}
            catch{Error(null,-32700,"Parse error");return;}
            object id=Field(msg,"id");
            string method=Field(msg,"method") as string;
            var p=Field(msg,"params") as Dictionary<string,object>;
            if(!Object.Equals(Field(msg,"jsonrpc"),"2.0") || method==null ||
               (id!=null && !(id is int || id is long || id is string)) || id is string && ((string)id).Length>256){
                Error(null,-32600,"Invalid Request");return;
            }
            if(id==null){
                if(method=="notifications/cancelled")lock(sync){
                    if(active!=null && Object.Equals(request,Field(p,"requestId")))active.Cancel();
                }
                return;
            }
            if(method=="initialize"){
                string version=Field(p,"protocolVersion") as string;
                if(!new[]{"2024-11-05","2025-03-26","2025-06-18","2025-11-25"}.Contains(version))version="2025-06-18";
                initialized=true;
                Reply(id,new {protocolVersion=version,capabilities=new {tools=new {listChanged=false}},
                    serverInfo=new {name="ai_whale_video",version=Build.Version},
                    instructions="本机 AI Whale 视频工具。仅在用户明确要求时创建一条视频，报价为冻结金额。取消和不确定结果不得重发，查原编号恢复。"});
                return;
            }
            if(method=="ping"){Reply(id,new Dictionary<string,object>());return;}
            if(!initialized){Error(id,-32002,"Not initialized");return;}
            if(method=="tools/list"){
                string[] models=VideoPolicy.Models;
                bool references=false;
                var uploadMode=VideoUploadMode.Disabled;
                try{
                    string currentSession; var grant=Current(out currentSession);
                    if(grant.models!=null && grant.models.Length>0)models=grant.models;
                    var status=Net.Call<Account>("status",null,currentSession);
                    var allowed=VideoPolicy.Allowed(status);
                    if(allowed.Length>0)models=allowed;
                    references=VideoPolicy.References(status);
                    uploadMode=VideoPolicy.UploadMode(status,grant);
                }catch(Notice){}
                Reply(id,new {tools=Tools(models.Length==0?VideoPolicy.Models:models,references,uploadMode)});return;
            }
            if(method!="tools/call"){Error(id,-32601,"Method not found");return;}
            lock(sync){
                if(active!=null){Error(id,-32000,"Video tool is busy. Check existing tasks before creating another.");return;}
                var stop=new CancellationTokenSource();
                active=stop;request=id;
                var thread=new Thread(()=>Call(id,p,stop)){IsBackground=true};
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
            }
        }
        internal void Run(Stream input){
            byte[] chunk=new byte[8192],line=new byte[MaxLine];int length=0;
            try{
                for(;;){
                    int n=input.Read(chunk,0,chunk.Length);
                    if(n<=0)break;
                    for(int i=0;i<n;i++){
                        if(chunk[i]==10){
                            if(length>MaxLine)Error(null,-32600,"Request too large");
                            else if(length!=0){
                                try{Line(IO.Utf8.GetString(line,0,length));}
                                catch{Error(null,-32600,"Invalid request");}
                            }
                            length=0;
                        }else if(length<=MaxLine){
                            if(length<MaxLine)line[length]=chunk[i];
                            length++;
                        }
                    }
                }
            }finally{lock(sync)if(active!=null)active.Cancel();}
        }
        [STAThread]
        static int Main(string[] args){
            if(args.Length!=1 || args[0]!="stdio")return 2;
            try{
                Application.EnableVisualStyles();
                new VideoMcp(Console.OpenStandardOutput()).Run(Console.OpenStandardInput());
                return 0;
            }catch{return 1;}
        }
    }
}
