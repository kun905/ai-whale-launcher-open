// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace AIWhale {
    // Encrypted per-order journal. Never persist prompts, URLs, raw responses
    // or bearer tokens. No code path can submit from a saved journal entry.
    internal sealed class VideoJob {
        public string request {get;set;}
        public string receipt {get;set;}
        public string project {get;set;}
        public bool useProject {get;set;}
        public string fingerprint {get;set;}
        public string state {get;set;}
        public long device {get;set;}
        public long group {get;set;}
        public long created {get;set;}
        public long next {get;set;}
        public string model {get;set;}
        public string resolution {get;set;}
        public int duration {get;set;}
        public string ratio {get;set;}
        public bool audio {get;set;}
        public decimal hold {get;set;}
        public decimal? cost {get;set;}
        public int missing {get;set;}
        public bool offline {get;set;}
        public int networkFailures {get;set;}
        public int downloadFailures {get;set;}
        public long reviewStarted {get;set;}
        // Persist backoff across restarts. Manual receipt checks can always run immediately.
        internal void Delay(bool downloading){
            int step=Math.Min(5,Math.Max(0,downloading?downloadFailures:networkFailures));
            if(downloading)downloadFailures=step+1;
            else networkFailures=step+1;
            next=VideoJobs.Now+Math.Min(1800,(downloading?120:60)<<step);
        }
        internal bool Pending {get{return state=="confirming" || state=="running" || state=="queued" ||
            state=="review" || state=="topup" || state=="download";}}
        internal string Detail {get{
            switch(state){
                case "confirming":return "正在核对提交结果，请勿重复生成";
                case "queued":return "排队中";
                case "running":return "生成中";
                case "topup":return "待补足余额，完成后 24 小时内会重试结算，请勿重发";
                case "review":return "待人工核对，请凭任务号联系客服，勿重复提交";
                case "failed":return "生成失败，已释放冻结金额";
                case "rejected":return "未受理，本次未扣费";
                case "not_found":return "多次查单未找到任务，重新生成前请核对账单";
                case "download":return downloadFailures>0?"下载未完成，可点重新下载，无需再生成":"已生成，待下载";
                case "expired":return "已生成，下载链接已过期";
                case "saved":return "已保存";
                default:return "请刷新视频任务";
            }
        }}
        internal string Filename {get{
            if(!VideoPolicy.RequestID(request))throw new Notice("视频编号无效。");
            return "AIWhale-"+DateTimeOffset.FromUnixTimeSeconds(created).UtcDateTime.ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture)+"-"+request+".mp4";
        }}
    }

    internal sealed class VideoJobs {
        readonly VideoApi api;
        readonly string session,folder,output,workspace,home;
        readonly Action guard;
        readonly long device,group;
        internal static long Now {get{return DateTimeOffset.UtcNow.ToUnixTimeSeconds();}}
        internal VideoJobs(VideoApi transport,string paired,long deviceID,long groupID,Action validate,string outputRoot=null,string project=null,string codexHome=null){
            if(deviceID<=0 || !VideoPolicy.GroupOK(groupID) || String.IsNullOrEmpty(paired) || validate==null)throw Invalid();
            workspace=project;home=codexHome;
            api=transport;session=paired;device=deviceID;group=groupID;guard=validate;
            var scope=VideoPolicy.Digest("video-v1/"+device+"/"+group+"/"+session);
            folder=IO.Data(Path.Combine("VideoTasks",scope));
            output=outputRoot??VideoDownload.OutputRoot();
        }
        static Notice Invalid(){return new Notice("VIDEO_TASK_NOT_FOUND · 无法核实本机视频任务，请检查当前设备和账号。");}
        string FileFor(string id){
            if(!VideoPolicy.RequestID(id))throw Invalid();
            var path=Path.Combine(folder,id+".dpapi");
            VideoDownload.CheckPath(path);
            return path;
        }
        IDisposable Lock(string name){
            var path=Path.Combine(folder,name+".lock");
            VideoDownload.CheckPath(path);
            Directory.CreateDirectory(folder);
            VideoDownload.CheckPath(path);
            try{return new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
            catch(IOException){throw new Notice("VIDEO_BUSY · 已有程序在处理这个任务，请稍后查询。",429);}
        }
        VideoJob Load(string id){
            string path=FileFor(id);
            if(!File.Exists(path) || new FileInfo(path).Length>8192)throw Invalid();
            var j=IO.Parse<VideoJob>(IO.Utf8.GetString(IO.Unprotect(path)));
            if(j==null || j.request!=id || j.device!=device || j.group!=group || j.created<=0 ||
               workspace!=null && !String.Equals(workspace,j.project,StringComparison.OrdinalIgnoreCase) ||
               !VideoPolicy.Models.Contains(j.model) || (j.receipt!=null && !VideoPolicy.ReceiptID(j.receipt)))throw Invalid();
            return j;
        }
        void Write(VideoJob job){
            IO.Protect(FileFor(job.request),IO.Utf8.GetBytes(IO.Serialize(job)));
        }
        internal string PathFor(VideoJob job){
            if(job.useProject && String.IsNullOrEmpty(job.project))throw Invalid();
            var path=Path.Combine(job.useProject?Path.Combine(job.project,"videos"):output,job.Filename);
            VideoDownload.CheckPath(path);
            return path;
        }
        internal bool Saved(VideoJob job){
            try{return job.state=="saved" && File.Exists(PathFor(job));}catch{return false;}
        }
        internal object Public(VideoJob j){
            bool saved=Saved(j);
            return new {request_id=j.request,task_id=j.receipt,status=j.state,model=j.model,duration=j.duration,
                resolution=j.resolution,ratio=j.ratio,generate_audio=j.audio,created_at=j.created,
                hold_balance=j.hold,cost_balance=j.cost,local_file=saved?PathFor(j):null,
                message=(j.state=="saved" && !saved?"文件已移动或删除，可尝试重新下载":j.Detail)+(j.offline?" · 上次查询未成功":"")};
        }
        internal IEnumerable<VideoJob> All(){
            VideoDownload.CheckPath(folder);
            if(!Directory.Exists(folder))yield break;
            foreach(var path in Directory.EnumerateFiles(folder,"*.dpapi",SearchOption.TopDirectoryOnly)){
                var id=Path.GetFileNameWithoutExtension(path);
                if(!VideoPolicy.RequestID(id))continue;
                VideoJob j;
                try{j=Load(id);}catch{continue;}
                yield return j;
            }
        }
        internal VideoJob Find(string id){
            guard();
            if(VideoPolicy.RequestID(id))return Load(id);
            if(VideoPolicy.ReceiptID(id)){
                var item=All().FirstOrDefault(j=>j.receipt==id);
                if(item!=null)return item;
            }
            throw Invalid();
        }
        internal VideoQuote Estimate(VideoInput input){
            guard();
            var quote=api.Quote(session,Guid.NewGuid().ToString("N"),input,null);
            quote.Verify(input,device,group);
            guard();
            return quote;
        }
        internal VideoJob Create(VideoInput input,Func<VideoInput,VideoQuote,bool> consent,
            Func<VideoInput> resolveLocal=null,Action keepMedia=null){
            guard();
            var id=Guid.NewGuid().ToString("N");
            byte[] body=input.Body();
            // Stable content IDs for local files. A renewed temporary URL must not
            // bypass the pending-order check after a lost submission response.
            var digest=VideoPolicy.Digest(session+(resolveLocal==null?"/":"/local/")+IO.Hash(body));
            // Serialize confirmation across parallel Codex windows. A repeat
            // while the first request is outstanding only returns its receipt.
            using(Lock("create")){
                guard();
                var existing=All().Where(j=>j.fingerprint==digest && j.Pending).OrderByDescending(j=>j.created).FirstOrDefault();
                if(existing!=null)return existing;
                if(resolveLocal!=null){
                    input=resolveLocal();
                    body=input.Body();
                    guard();
                }
                var quote=api.Quote(session,id,input,body);
                quote.Verify(input,device,group);
                if(quote.balance<quote.hold_balance)throw new Notice("VIDEO_BALANCE · "+quote.Detail+"余额不足，未提交。");
                if(!VideoApi.ValidToken(quote.token,device))throw new Notice("VIDEO_QUOTE_UNAVAILABLE · 无法核实本次授权，未提交。");
                guard();
                string projectFolder=VideoDownload.ProjectOutput(workspace,home);
                quote.Destination=projectFolder??output;
                if(!consent(input,quote))throw new Notice("VIDEO_CANCELLED · 已取消或确认超时，未提交、未扣费。请勿自动重试。");
                guard();
                var job=new VideoJob{request=id,fingerprint=digest,device=device,group=group,model=input.Model,
                    project=workspace,useProject=projectFolder!=null,
                    duration=input.Seconds,resolution=input.Resolution,ratio=input.Ratio,audio=input.Audio,
                    hold=quote.hold_balance,created=Now,next=Now+15,state="confirming"};
                using(Lock(id)){
                    Write(job);
                    if(Load(id).fingerprint!=digest)throw Invalid();
                    guard();
                    VideoResult result;
                    try{result=api.Submit(quote.token,id,body);}
                    catch(Notice e){
                        // A connection reset, timeout, conflict or 5xx might have happened after admission.
                        if(new[]{400,401,402,403,413,422,429}.Contains(e.Status)){
                            job.state="rejected";
                            Write(job);
                            throw;
                        }
                        return job;
                    }catch{return job;}
                    finally{
                        // Only a definitive refusal allows early reclamation.
                        if(keepMedia!=null && job.state!="rejected")keepMedia();
                    }
                    try{Update(job,result);Write(job);}
                    catch{job=Load(id);}
                    return job;
                }
            }
        }
        static void Update(VideoJob job,VideoResult r){
            if(r==null || !VideoPolicy.ReceiptID(r.id) || (job.receipt!=null && r.id!=job.receipt) ||
               job.model!=r.model || job.duration!=r.duration || job.resolution!=r.resolution)throw Invalid();
            string state;
            switch(r.status){
                case "queued":case "running":case "failed":state=r.status;break;
                case "review":state=r.error!=null && r.error.code=="insufficient_settlement_balance"?"topup":"review";break;
                case "succeeded":
                    if(r.usage==null || !r.usage.cost_balance.HasValue || r.usage.cost_balance<0)throw Invalid();
                    state=r.error!=null && r.error.code=="video_expired"?"expired":"download";
                    job.cost=r.usage.cost_balance;
                    break;
                default:throw Invalid();
            }
            job.receipt=r.id;job.state=state;job.missing=0;job.offline=false;
            job.networkFailures=0;
            var now=Now;
            if(state=="review" || state=="topup"){
                if(job.reviewStarted<=0)job.reviewStarted=now;
                job.next=now+(now-job.reviewStarted>=86400?3600:180);
            }else{
                job.reviewStarted=0;
                job.next=now+(state=="download"?0:15);
            }
        }
        internal VideoJob Refresh(string id,bool manual){
            var old=Find(id);
            using(Lock(old.request)){
                var j=Load(old.request);
                if(!j.Pending && !(manual && (j.state=="not_found" || j.state=="saved" && !Saved(j))))return j;
                if(!manual && Now<j.next)return j;
                guard();
                VideoResult result;
                try{
                    result=api.Query(session,device,j.receipt,j.request);
                    Update(j,result);
                }catch(Exception e){
                    var failure=e as Notice;
                    if(j.receipt==null && failure!=null && failure.Status==404){
                        j.missing++;
                        if(j.missing>=3 && Now-j.created>600)j.state="not_found";
                    }
                    j.offline=true;j.Delay(false);Write(j);
                    return j;
                }
                Write(j);
                if(j.state!="download")return j;
                guard();
                try{
                    if(j.useProject){
                        try{
                            var dir=VideoDownload.ProjectOutput(j.project,home);
                            if(dir==null)throw new IOException();
                            Directory.CreateDirectory(dir);
                            VideoDownload.CheckPath(dir);
                            // A missing, read-only or moved project must not lose an expiring receipt.
                            var probe=Path.Combine(dir,".whale-"+Guid.NewGuid().ToString("N")+".tmp");
                            using(new FileStream(probe,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.DeleteOnClose)){}
                        }catch{
                            j.useProject=false;
                            Write(j);
                        }
                    }
                    var path=PathFor(j);
                    if(File.Exists(path)){
                        // A crash can occur after the atomic rename, before the receipt update.
                        using(var stream=File.OpenRead(path))if(!VideoDownload.Complete(stream))throw Invalid();
                    }else{
                        if(result.content==null)throw Invalid();
                        api.Download(result.content.video_url,path);
                    }
                    j.state="saved";j.downloadFailures=0;
                }catch{j.Delay(true);}
                Write(j);
                return j;
            }
        }
    }
}
