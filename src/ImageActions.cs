// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace AIWhale {
    internal sealed partial class MainForm {
        object ImageView(){
            if(account==null || account.image==null)return null;
            var enabled=ImageAccount.Enabled(account);
            var available=ImageAccount.Available(account);
            var canReadLocal=ImageAccount.CanReadLocal(account);
            var models=ImageAccount.Models(account);
            string model="",issue="";
            bool personal=false,reviewed=false,applied=false,needsConsent=false,defaultOn=false;
            try{
                var home=SharedConfig.Home(false);
                personal=ImageMcp.HasPersonalSkill(home);
                var preference=ImagePreference.Read(account,SessionFor(accountStamp),home);
                defaultOn=ImagePreference.DefaultOn(account,home);
                if(preference!=null){
                    reviewed=preference.reviewed;
                    model=preference.model??"";
                    applied=canReadLocal && activeSwitch==null && ImageRegistration.Applied(home,preference);
                    if(enabled && account.image.group_id>0 && preference.group!=account.image.group_id)
                        issue="图片分组已变化，请关闭后重新开启。";
                }else if(enabled){
                    needsConsent=available;
                    issue=available?"请确认本机直存":"图片分组暂不可用";
                }
            }catch{issue="无法核对本机生图设置，请检查目录及授权。";}
            if(ImageAccount.Legacy(account))issue=ImageAccount.UpgradeNotice;
            if(account.ImageShape==ImageResponseShape.DisableOnly)issue="仅可关闭本机生图";
            var group=account.image.group_name??"";
            if(group.Length>60 || group.Any(Char.IsControl))group="";
            return new {enabled,defaultOn,models,model,groupName=group,personalSkill=personal,reviewed,issue,applied,
                available,canSubmit=available && account.image.can_submit,canReadLocal,needsConsent};
        }

        async Task ChangeImage(Request request){
            if(prefs.mode!="relay" || !usage.Ready || account==null || account.image==null)
                throw new Notice("请先刷新 AI Whale 账户。");
            var stamp=accountStamp;
            var expected=account;
            string action=request.action,model=request.value;
            bool off=action=="image-disable";
            if(!off && ImageAccount.Legacy(expected))throw new Notice(ImageAccount.UpgradeNotice);
            string session=SessionFor(stamp);
            string home=off?null:SharedConfig.Home(false);
            Action guard=()=>{
                if(stamp!=SessionStamp() || (!off && SharedConfig.Home(false)!=home))throw ChangedSession();
            };
            string cleanup="";
            if(off){
                if(!ImageAccount.Enabled(expected)){
                    guard();
                    if(!ImagePreference.DefaultOn(expected,SharedConfig.Home(false)))throw ChangedSession();
                    ImagePreference.SkipDefault();
                    Tip("已关闭默认生图，未创建图片密钥。");
                    return;
                }
                cleanup=await Task.Run(()=>ImageRegistration.Stop());
                ImagePreference.Clear();
                ImagePreference.SkipDefault();
            }
            Account fresh=null;
            Exception failure=null;
            try{
                fresh=await Task.Run(()=>{
                    guard();
                    bool reviewed=false;
                    if(!off){
                        if(SharedConfig.Pending(home))throw new Notice("请先完成通道恢复。");
                        ImageRegistration.RequireHome(home);
                        var old=ImagePreference.Read(expected,session,home);
                        reviewed=action=="image-confirm" || old!=null && old.reviewed;
                        if(action=="image-model" && (old==null || old.group!=expected.image.group_id))
                            throw new Notice("请关闭后重新确认生图通道。");
                        // Detect MCP and Skill collisions before provisioning a key.
                        string text=IO.Utf8.GetString(ImageRegistration.Plain(home,new Provider(home).Read()));
                        if(ImageMcpConfig.Marked(text))throw new Notice(ImageMcpConfig.ConflictMessage);
                        using(ImageMcp.Prepare(home,text,personalSkillReviewed:reviewed)){}
                    }
                    var result=ImageAccount.Change(relayApi,session,expected,action,model,guard);
                    guard();
                    if(!off)ImagePreference.Save(result,session,model,reviewed,home);
                    return result;
                });
            }catch(Exception error){failure=error;}
            if(failure!=null){
                // Never retry an ambiguous enable/disable. A read may still
                // reconcile the remote switch without invalidating chat.
                if(!IsDisposed && stamp==SessionStamp() && prefs.mode=="relay"){
                    try{await Fetch();}catch{}
                }
                if(off)throw new Notice("已停用本机生图，网站开关未确认，请刷新后核对。"+cleanup);
                throw failure as Notice??new Notice("未能保存生图设置，请刷新账户核对。");
            }
            if(IsDisposed || prefs.mode!="relay" || stamp!=SessionStamp())throw ChangedSession();
            usage.RequireScope(request.scope);
            var ticket=usage.Begin(stamp,DateTimeOffset.UtcNow);
            if(!usage.Complete(ticket,SessionStamp(),fresh,DateTimeOffset.UtcNow))throw ChangedSession();
            Tip(off?"已关闭本机生图。"+cleanup:action=="image-model"?
                "生图模型已保存，下次启动 Codex 时生效。":"生图已开启，下次通过 AI Whale 启动 Codex 时生效。");
        }
    }
}
