// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AIWhale {
    internal static class VideoAccount {
        internal static Account Switch(RelayApi api,string session,Account expected,bool enable,Action guard){
            guard();
            var current=api.Status(session);
            if(current==null || current.device_id!=expected.device_id || !VideoPolicy.SameChoices(expected,current) ||
               current.video==null)throw new Notice("视频权限已变化，请刷新账户并核对。");
            if(enable && VideoPolicy.Allowed(current).Length==0)throw new Notice("当前设备尚未开放视频。");
            if(current.video.enabled!=enable){
                guard();
                api.SetVideo(session,enable);
                guard();
                current=api.Status(session);
            }
            guard();
            if(current==null || current.device_id!=expected.device_id || VideoPolicy.Enabled(current)!=enable ||
               (enable && (!current.video.can_poll || expected.video.group_id!=current.video.group_id ||
                   !VideoPolicy.Allowed(expected).SequenceEqual(VideoPolicy.Allowed(current)))))
                throw new Notice("未能确认视频开关，请刷新账户核对。");
            return current;
        }
    }

    internal sealed partial class MainForm {
        bool videoChecking;
        string videoStamp;
        object[] videoRows=new object[0];
        long nextVideoScan;
        readonly VideoApi videoApi=new VideoApi();

        object VideoView(){
            if(account==null || account.video==null || accountStamp==null || accountStamp!=SessionStamp())return null;
            var v=account.video;
            var models=VideoPolicy.Allowed(account);
            bool offered=models.Length>0;
            if(!offered && !v.enabled && !v.can_poll)return null;
            bool paired=false,applied=false;
            if(v.enabled && offered){
                try{
                    string session=SessionFor(accountStamp),home=SharedConfig.Home(false);
                    paired=VideoRegistration.Preference(account,session,home)!=null;
                    applied=paired && activeSwitch==null && VideoRegistration.Applied(account,session,home);
                }catch{}
            }
            var jobs=videoStamp==accountStamp?videoRows:new object[0];
            var uploadMode=VideoPolicy.UploadMode(account);
            return new {enabled=v.enabled,available=offered,consent=paired,applied,canSubmit=v.can_submit,
                canPoll=v.can_poll,ready=usage.Ready,models=models.Select(m=>new {id=m,label=VideoPolicy.Label(m)}).ToArray(),
                references=VideoPolicy.References(account),uploads=uploadMode!=VideoUploadMode.Disabled,
                runningHubUploads=uploadMode==VideoUploadMode.RunningHub,tasks=jobs};
        }
        async Task ChangeVideo(Request r){
            if(!usage.Ready || account==null || account.video==null || !String.IsNullOrEmpty(r.value))throw ChangedSession();
            bool enable=r.action=="video-enable";
            var expected=account;
            var stamp=accountStamp;
            var session=SessionFor(stamp);
            string home=enable?SharedConfig.Home(false):null;
            Action guard=()=>{
                if(stamp!=SessionStamp() || enable && home!=SharedConfig.Home(false))throw ChangedSession();
            };
            string cleanup="";
            Account fresh=null;
            Exception failure=null;
            try{
                fresh=await Task.Run(()=>{
                    guard();
                    if(enable){
                        if(SharedConfig.Pending(home))throw new Notice("请先完成通道恢复。");
                        var text=IO.Utf8.GetString(VideoRegistration.Plain(new Provider(home).Read()));
                        string config;
                        using(VideoRegistration.Prepare(home,text,out config)){}
                    }else cleanup=VideoRegistration.Stop();
                    var result=VideoAccount.Switch(relayApi,session,expected,enable,guard);
                    guard();
                    if(enable)VideoRegistration.Save(result,session,home);
                    return result;
                });
            }catch(Exception e){failure=e;}
            if(failure!=null){
                if(!IsDisposed && stamp==SessionStamp() && prefs.mode=="relay"){
                    try{await Fetch();}catch{}
                }
                throw failure as Notice??new Notice("未能确认视频开关状态，请刷新账户核对。");
            }
            if(IsDisposed || prefs.mode!="relay" || stamp!=SessionStamp())throw ChangedSession();
            usage.RequireScope(r.scope);
            var ticket=usage.Begin(stamp,DateTimeOffset.UtcNow);
            if(!usage.Complete(ticket,SessionStamp(),fresh,DateTimeOffset.UtcNow))throw ChangedSession();
            nextVideoScan=0;
            Tip(enable?"本机视频已开启。下次通过 AI Whale 启动 Codex 时生效。":"已关闭新视频生成，原任务仍可查询。"+cleanup);
        }
        VideoJobs DeviceJobs(string stamp,Account a){
            if(!VideoPolicy.HasBinding(a) || !a.video.can_poll)throw new Notice("请先刷新视频授权。");
            var session=SessionFor(stamp);
            return new VideoJobs(videoApi,session,a.device_id,a.video.group_id,()=>{
                if(SessionStamp()!=stamp)throw ChangedSession();
            });
        }
        static object[] RecentVideos(VideoJobs jobs){
            return jobs.All().OrderByDescending(j=>j.Pending).ThenByDescending(j=>j.created).Take(30).Select(j=>(object)new {
                id=j.request,number=(j.receipt??j.request).Substring(0,12),state=j.state,created=j.created,
                details=VideoPolicy.Label(j.model)+" · "+j.duration+" 秒 · "+j.resolution+" · "+j.ratio+(j.audio?" · 有声":""),
                message=(j.state=="saved" && !jobs.Saved(j)?"文件已移动或删除，可重新下载":j.Detail)+(j.offline?" · 上次查询未成功":""),
                charge=j.cost.HasValue?"实扣 "+VideoPolicy.Money(j.cost.Value):j.state=="failed"?"已解冻":j.state=="rejected"?"未扣费":"预估 "+VideoPolicy.Money(j.hold),
                saved=jobs.Saved(j),retry=j.Pending || j.state=="not_found" || j.state=="saved" && !jobs.Saved(j)
            }).ToArray();
        }
        async Task PollVideo(){
            if(videoChecking || busy || IsDisposed || diagnosticOnly || previewOnly || !initialized || prefs.mode!="relay" ||
               pairing!=null || !VideoPolicy.HasBinding(account) || !account.video.can_poll || VideoJobs.Now<nextVideoScan)return;
            var stamp=accountStamp;
            var expected=account;
            if(stamp==null || stamp!=SessionStamp())return;
            videoChecking=true;
            nextVideoScan=VideoJobs.Now+9;
            try{
                var jobs=DeviceJobs(stamp,expected);
                int downloaded=0;
                var rows=await Task.Run(()=>{
                    var due=jobs.All().Where(j=>j.Pending && VideoJobs.Now>=j.next).OrderBy(j=>j.next).Take(3).ToArray();
                    foreach(var j in due){
                        try{if(jobs.Saved(jobs.Refresh(j.request,false)))downloaded++;}catch(Notice){}
                    }
                    return RecentVideos(jobs);
                });
                if(IsDisposed || prefs.mode!="relay" || accountStamp!=stamp || SessionStamp()!=stamp ||
                   account==null || account.device_id!=expected.device_id)return;
                bool changed=videoStamp!=stamp || IO.Serialize(rows)!=IO.Serialize(videoRows);
                videoStamp=stamp;videoRows=rows;
                if(Visible && changed)Render();
                if(downloaded>0 && TrayEnabled && !Visible){
                    try{trayIcon.ShowBalloonTip(6000,"AI Whale 视频已保存","打开启动器的「AI 视频」查看文件。",ToolTipIcon.Info);}
                    catch(System.ComponentModel.Win32Exception){}
                    catch(InvalidOperationException){}
                }
            }catch{/* A failed automatic check cannot change account or chat state. */}
            finally{videoChecking=false;}
        }
        async Task VideoAction(Request r){
            if(!usage.Ready || !VideoPolicy.RequestID(r.value))throw ChangedSession();
            var stamp=accountStamp;
            var jobs=DeviceJobs(stamp,account);
            var j=jobs.Find(r.value);
            if(r.action=="video-copy"){
                Clipboard.SetText(j.receipt??j.request);
                Tip(j.receipt==null?"已复制请求编号。":"已复制视频任务号。");
                return;
            }
            if(r.action=="video-open"){
                if(!jobs.Saved(j))throw new Notice("视频文件已移动或删除，请先重新下载。");
                var explorer=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
                Process.Start(new ProcessStartInfo(explorer,"/select,\""+jobs.PathFor(j)+"\""){UseShellExecute=false});
                return;
            }
            var updated=await Task.Run(()=>jobs.Refresh(j.request,true));
            if(IsDisposed || prefs.mode!="relay" || accountStamp!=stamp || stamp!=SessionStamp())throw ChangedSession();
            usage.RequireScope(r.scope);
            videoStamp=stamp;videoRows=RecentVideos(jobs);
            Tip(updated.offline?"暂未取到最新进度，已保留原任务。":updated.Detail+"。");
        }
    }
}
