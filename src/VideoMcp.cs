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
        readonly Stream stdout;
        CancellationTokenSource active;
        object request;
        bool initialized;
        string identity;
        internal VideoMcp(Stream output){stdout=output;}
        static object Property(string type,string help){return new {type,description=help};}
        static object Tool(string name,string description,Dictionary<string,object> properties,string[] required,bool read){
            return new {name,description,inputSchema=new {type="object",properties,required,additionalProperties=false},
                annotations=new {readOnlyHint=read,destructiveHint=name=="create_video",idempotentHint=name!="create_video",openWorldHint=name!="list_video_tasks"}};
        }
        internal static object[] Tools(string[] models){
            var fields=new Dictionary<string,object>{
                {"model",new {type="string",@enum=models,description="默认 "+models.First()+"。使用给出的真实模型名。"}},
                {"duration",new {type="integer",minimum=4,maximum=15,@default=4,description="秒数"}},
                {"ratio",new {type="string",@enum=VideoPolicy.Ratios,@default="16:9"}},
                {"resolution",new {type="string",@enum=new[]{"480p","720p"},description="通常默认 480p，2.6 标准版仅限 720p。"}},
                {"generate_audio",new {type="boolean",@default=false,description="是否同时生成声音，默认无声。"}}
            };
            var create=new Dictionary<string,object>(fields){
                {"prompt",new {type="string",minLength=1,maxLength=2000,description="单段纯文字分镜、主体动作、镜头、光线与节奏。不可引用未上传的素材。"}}
            };
            return new[]{
                Tool("estimate_video","AI Whale 文生视频费用预估。只询价，不提交任务、不扣费。展示站内预计冻结额，并告知最终按实际用量结算。",
                    fields,new string[0],true),
                Tool("create_video","仅当用户明确要求生成视频时调用。每次只创建一条 Seedance 视频，AI Whale 会在本机另行确认费用。取消、超时、断线或待核对时绝不自动重发，改用 list_video_tasks 和 get_video_task。暂不支持图片或视频参考。",
                    create,new[]{"prompt"},false),
                Tool("get_video_task","凭 task_id 或 request_id 查进度，成功后优先保存 MP4 到当前项目 videos 目录，下载失败可用同一编号重试。该操作不会重新生成。",
                    new Dictionary<string,object>{{"task_id",Property("string","创建结果的 task_id 或本机 request_id")}},new[]{"task_id"},false),
                Tool("list_video_tasks","列出当前项目和设备最近的 12 条视频任务，重开 Codex 或没收到回执时先用此工具，再查原任务。",new Dictionary<string,object>(),new string[0],true)
            };
        }
        internal static object Invoke(VideoJobs jobs,string[] models,string name,Dictionary<string,object> args,Func<VideoInput,VideoQuote,bool> confirm){
            switch(name){
                case "estimate_video":{
                    if(args.ContainsKey("prompt"))throw Bad();
                    var v=VideoInput.Parse(args,models,true);
                    var q=jobs.Estimate(v);
                    return new {model=v.Model,duration=v.Seconds,resolution=v.Resolution,ratio=v.Ratio,generate_audio=v.Audio,
                        hold_balance=q.hold_balance,sufficient_balance=q.balance>=q.hold_balance,
                        message="仅询价，未扣费。预计冻结 "+VideoPolicy.Money(q.hold_balance)+" 站内余额，实际结算可能更高。"};
                }
                case "create_video":{
                    var v=VideoInput.Parse(args,models,false);
                    var job=jobs.Create(v,confirm);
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
                Action check=()=>{stop.Token.ThrowIfCancellationRequested();g.Recheck(Exe,session);};
                var jobs=new VideoJobs(new VideoApi(),session,g.device,g.group,check,null,VideoDownload.Project(),g.home);
                string name=Field(data,"name") as string;
                var raw=Field(data,"arguments");
                var args=raw==null?new Dictionary<string,object>():raw as Dictionary<string,object>;
                if(args==null)throw Bad();
                check();
                var result=Invoke(jobs,g.models,name,args,(v,q)=>VideoConsent.Ask(v,q,stop.Token));
                check();
                Finish(id,IO.Serialize(result),false,stop);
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
                try{string unused;models=Current(out unused).models;}catch(Notice){}
                Reply(id,new {tools=Tools(models)});return;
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