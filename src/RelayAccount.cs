// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace AIWhale {
    // Device RPCs only. No site cookies, website token or arbitrary URL.
    internal class RelayApi {
        sealed class GroupReceipt {public bool changed {get;set;}}
        sealed class RevokeReceipt {public bool revoked {get;set;}}
        internal virtual Account Status(string session){
            return ImageAccount.ReadStatus(Net.Call<Dictionary<string,object>>("status",null,session));
        }
        internal virtual void SetImage(string session,bool enabled){
            var receipt=Net.Call<Dictionary<string,object>>("image",new {enabled},session);
            CheckImageReceipt(receipt,enabled);
        }
        internal static void CheckImageReceipt(Dictionary<string,object> receipt,bool expected){
            object raw;
            // Do not let the serializer convert a string or number to a boolean.
            bool? confirmed=receipt!=null && receipt.TryGetValue("enabled",out raw)?(raw as bool?):null;
            if(confirmed!=expected)throw new Notice("未能确认生图开关状态，请刷新账户核对。",502);
        }
        internal virtual void SetVideo(string session,bool enabled){
            var receipt=Net.Call<Dictionary<string,object>>("video",new {enabled},session);
            object result;
            if(receipt==null || !receipt.TryGetValue("enabled",out result) || !Object.Equals(enabled,result))
                throw new Notice("视频开关未得到确认，请刷新账户核对。",502);
        }
        internal virtual void Change(string session,long id){
            if(!Net.Call<GroupReceipt>("group",new {group_id=id},session).changed)
                throw new Notice("未能确认本机换组，请刷新核对。",502);
        }
        internal virtual void Revoke(string session){
            if(!Net.Call<RevokeReceipt>("logout",null,session).revoked)
                throw new Notice("未能确认授权已撤销，请刷新核对。",502);
        }
        internal virtual void CheckAccess(string session){Net.Credential(session);}
    }

    internal sealed partial class MainForm {
        readonly AccountUsage usage=new AccountUsage();
        RelayApi relayApi=new RelayApi();
        Action<string> writeDeviceNumber=System.Windows.Forms.Clipboard.SetText;
        Account account {get{return usage.Data;}}
        string accountStamp {get{return usage.Stamp;}}
        static string SessionStamp(){
            try{return File.Exists(IO.SessionFile)?IO.HashFile(IO.SessionFile):null;}
            catch(IOException){return null;}
            catch(UnauthorizedAccessException){return null;}
        }
        static string SessionFor(string stamp){
            string session;
            try{session=IO.ReadSession();}
            catch(Notice){throw new Notice("无法读取本机授权，请重新登录。",-1);}
            catch(System.Text.DecoderFallbackException){throw new Notice("本机授权格式异常，请重新登录。",-1);}
            if(stamp==null || stamp!=SessionStamp())throw ChangedSession();
            return session;
        }
        static Notice ChangedSession(){return new Notice("本机授权已变化，请重新核对账户。");}

        // Respect the response only if it still belongs to this request AND
        // the encrypted device authorization that initiated the request.
        Notice UsageFailure(int ticket,Exception error,bool changingGroup=false){
            var notice=error as Notice;
            int status=notice==null?502:notice.Status;
            var stamp=SessionStamp();
            if(!usage.Fail(ticket,stamp,status,DateTimeOffset.UtcNow,changingGroup))return ChangedSession();
            if(status==401 && stamp!=null && stamp==SessionStamp()){
                File.Delete(IO.SessionFile);
                VideoRegistration.Stop();
                ImageRegistration.Stop();
                ImagePreference.Clear();
            }
            return new Notice(usage.Issue,status);
        }
        async Task Fetch(long? switchTo=null){
            if(prefs.mode!="relay")throw ChangedSession();
            var stamp=SessionStamp();
            if(switchTo.HasValue){
                if(stamp!=accountStamp)throw ChangedSession();
                usage.RequireGroup(switchTo.Value);
            }
            var previous=account;
            bool sent=false;
            int ticket=usage.Begin(stamp,DateTimeOffset.UtcNow);
            Render();
            try{
                var fresh=await Task.Run(()=>{
                    var session=SessionFor(stamp);
                    if(switchTo.HasValue){
                        var confirmed=relayApi.Status(session);
                        if(!AccountUsage.SameOffer(previous,confirmed,switchTo.Value) ||
                            confirmed.group_id!=previous.group_id)return confirmed;
                        if(stamp!=SessionStamp())throw ChangedSession();
                        sent=true;
                        relayApi.Change(session,switchTo.Value);
                        if(stamp!=SessionStamp())throw ChangedSession();
                    }
                    return relayApi.Status(session);
                });
                if(IsDisposed || prefs.mode!="relay" || !usage.Complete(ticket,SessionStamp(),fresh,DateTimeOffset.UtcNow))
                    throw ChangedSession();
            }catch(Exception error){
                if(IsDisposed || prefs.mode!="relay")throw ChangedSession();
                throw UsageFailure(ticket,error,sent);
            }
            if(!usage.Ready)throw new Notice(usage.Issue);
            if(switchTo.HasValue && !sent)
                throw new Notice("分组权限、计费方式或倍率已变化，未提交换组，请重新核对。");
            if(switchTo.HasValue && (!AccountUsage.SameOffer(previous,account,switchTo.Value) || account.group_id!=switchTo.Value))
                throw new Notice("未确认换组成功，已显示服务端返回的实际分组。");
        }
        async Task CheckRelay(RelaySelection selected,bool credential){
            selected.CheckSession(SessionStamp());
            await Fetch();
            usage.RequireLaunch();
            selected.Check(account,accountStamp);
            if(credential){
                var stamp=accountStamp;
                try{await Task.Run(()=>relayApi.CheckAccess(SessionFor(stamp)));}
                catch(Exception error){
                    if(stamp!=SessionStamp() || stamp!=accountStamp)throw ChangedSession();
                    throw UsageFailure(usage.Begin(stamp,DateTimeOffset.UtcNow),error);
                }
            }
            selected.CheckSession(SessionStamp());
        }
        async Task LogoutRelay(){
            var stamp=accountStamp;
            if(stamp==null || stamp!=SessionStamp())throw ChangedSession();
            int ticket=usage.Begin(stamp,DateTimeOffset.UtcNow);
            Render();
            try{await Task.Run(()=>relayApi.Revoke(SessionFor(stamp)));}
            catch(Notice e){if(e.Status!=401)throw UsageFailure(ticket,e);}
            catch(Exception error){throw UsageFailure(ticket,error);}
            if(!usage.Owns(ticket,SessionStamp()))throw ChangedSession();
            usage.Reset();
            File.Delete(IO.SessionFile);
            string note=await Task.Run(()=>VideoRegistration.Stop()+ImageRegistration.Stop());
            ImagePreference.Clear();
            Tip("本机授权已撤销。"+note);
        }

        // Refreshes never own the global busy lock. A slow website must not
        // prevent switching to an official login. Reset invalidates old polls.
        async Task RefreshUsage(bool manual=false){
            if(usage.Loading || pairing!=null || prefs.mode!="relay" || !hasSession || IsDisposed)return;
            string scope=usage.Scope;
            try{
                await Fetch();
                if(manual)Tip("账户数据已刷新。");
            }catch(Notice ex){
                if(manual && prefs.mode=="relay" && scope==usage.Scope && !usage.Loading)Tip(ex.Message);
            }catch(Exception){
                if(manual && prefs.mode=="relay")Tip("暂时无法刷新账户。");
            }finally{if(!IsDisposed)Render();}
        }
        async void StartUsageRefresh(){
            // RefreshUsage handles all failures and paints the completed state.
            await RefreshUsage();
        }
        async Task PollUsage(bool activated){
            if(!Ready || busy || IsDisposed || diagnosticOpen || previewOpen || prefs.mode!="relay" || pairing!=null)return;
            var now=DateTimeOffset.UtcNow;
            if(usage.Observe(SessionStamp(),now))Render();
            if(WindowState!=System.Windows.Forms.FormWindowState.Minimized && usage.ShouldRefresh(now,activated))
                await RefreshUsage();
        }
        void RequireRelayAction(Request r){
            bool launch=r.action=="launch" || r.action=="history-now" || r.action=="history-list" ||
                r.action=="history-open" || r.action=="history-import";
            bool device=r.action=="logout" || r.action=="group" || r.action=="recharge" || r.action=="copy-device" ||
                r.action=="image-enable" || r.action=="image-confirm" ||
                r.action=="image-disable" || r.action=="image-model" ||
                r.action=="video-enable" || r.action=="video-disable" || r.action=="video-refresh" ||
                r.action=="video-open" || r.action=="video-copy";
            if(prefs.mode!="relay"){
                if(device || !String.IsNullOrEmpty(r.scope))throw ChangedSession();
                return;
            }
            if(!device && !launch)return;
            usage.Observe(SessionStamp(),DateTimeOffset.UtcNow);
            usage.RequireScope(r.scope);
            if(r.action=="copy-device" && (!usage.Ready || account.device_id<=0 || pairing!=null ||
                !String.IsNullOrEmpty(r.value)))throw ChangedSession();
            if(launch)usage.RequireLaunch();
        }
        // The WebView supplies only a scoped click. Never send the identifier,
        // a device grant or a pairing code back in a render or notification.
        void CopyDeviceNumber(){
            try{writeDeviceNumber(account.device_id.ToString(System.Globalization.CultureInfo.InvariantCulture));}
            catch(Exception){throw new Notice("剪贴板不可用，请稍后重试。");}
            Tip("已复制本机设备号。请勿分享配对码或密钥。");
        }
    }
}
