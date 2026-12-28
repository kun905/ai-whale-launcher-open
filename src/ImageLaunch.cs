// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace AIWhale {
    // Prepare under the same backup/commit as the channel. Hold the verified
    // program until the final device check and the Codex launch handoff.
    internal sealed class ImageLaunch:IDisposable {
        internal readonly VideoLaunch Video=new VideoLaunch();
        internal bool AnyPrepared {get{return Executable!=null || Video.Prepared;}}
        ImageMcp helper;
        Account selected;
        string session;
        ImagePreference choice;
        byte[] ownerReceipt,inactiveGrant;
        readonly Func<ProcessStartInfo,string> startHost;
        internal bool HostReady {get;private set;}
        internal string Warning {get;private set;}
        internal string Executable {get{return helper==null?null:helper.Executable;}}

        internal ImageLaunch():this(StartHost){}
        internal ImageLaunch(Func<ProcessStartInfo,string> start){startHost=start;}

        // The host belongs to this activation, not to Codex's stdio process tree.
        // It reads the protected grant itself and receives no launch credentials.
        static ProcessStartInfo HostCommand(string executable){
            var info=new ProcessStartInfo(executable,"local-host"){
                UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(executable),
                RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true
            };
            info.EnvironmentVariables.Clear();
            foreach(string key in new[]{"SystemRoot","SystemDrive","WINDIR","USERPROFILE","APPDATA","LOCALAPPDATA","TEMP","TMP"}){
                var value=Environment.GetEnvironmentVariable(key);
                if(!String.IsNullOrEmpty(value))info.EnvironmentVariables[key]=value;
            }
            return info;
        }
        static string StartHost(ProcessStartInfo info){
            using(var process=Process.Start(info))
            using(var output=process.StandardOutput){
                bool ready=false;
                try{
                    process.StandardInput.Close();
                    process.StandardError.Close();
                    var hello=output.ReadLineAsync();
                    ready=hello.Wait(9000) && hello.Result=="READY" && !process.HasExited;
                    return ready?hello.Result:null;
                }finally{
                    // Only this unready child can be stopped. Older hosts may
                    // still be finishing paid requests from another activation.
                    if(!ready && !process.HasExited)process.Kill();
                }
            }
        }

        internal void Select(Account current,string pairedSession){
            selected=current;
            Video.Select(current,pairedSession);
            session=pairedSession;
        }
        // Called only for the visible AI Whale launch button. Status refresh,
        // account pairing, history sync and official launches never allocate a key.
        internal Account EnableDefault(RelayApi api,Account shown,Account current,string pairedSession,
            string home,Action guard){
            try{
                guard();
                if(!ImageAccount.SameChoices(shown,current) || !ImagePreference.DefaultOn(current,home))
                    throw new Notice("生图设置已变化。");
                ImageRegistration.RequireHome(home);
                var text=IO.Utf8.GetString(ImageRegistration.Plain(home,new Provider(home).Read()));
                if(ImageMcpConfig.Marked(text))throw new Notice("生图配置冲突。");
                using(ImageMcp.Prepare(home,text)){}
                var fresh=ImageAccount.Change(api,pairedSession,current,"image-enable","",guard,()=>{
                    if(!ImagePreference.DefaultOn(current,home) || IO.ReadSession()!=pairedSession)
                        throw new Notice("本机生图设置已变化。");
                    // Only consume the default once the read-only preflight has
                    // passed. Never repeat a write with an ambiguous receipt.
                    ImagePreference.ClaimDefault();
                });
                guard();
                ImagePreference.Save(fresh,pairedSession,"",false,home);
                return fresh;
            }catch(OperationCanceledException){throw;}
            catch(Exception){
                guard();
                Warning="本次仅启用对话。请刷新账户并核对 AI 生图设置。";
                return null;
            }
        }
        internal string Prepare(string home,string route){
            route=Video.Prepare(home,route);
            if(!ImageAccount.Enabled(selected))return route;
            try{
                if(ImageAccount.Legacy(selected))throw new Notice(ImageAccount.UpgradeNotice+"本次仅启用对话。");
                if(selected.ImageShape==ImageResponseShape.DisableOnly)
                    throw new Notice("本机生图暂不可用，可在首页关闭生图。本次仅启用对话。");
                choice=ImagePreference.Read(selected,session,home);
                if(choice==null)throw new Notice("本站生图已开启，请在启动器首页确认本机直存。本次仅启用对话。");
                ImageRegistration.RequireHome(home);
                if(!Allowed(selected))throw new Notice("生图分组或所选模型暂不可用，本次仅启用对话。");
                if(ImageMcpConfig.Marked(route))throw new Notice(ImageMcpConfig.ConflictMessage);
                helper=ImageMcp.Prepare(home,route,personalSkillReviewed:choice.reviewed);
                return helper.Configuration;
            }catch(Notice e){Warning=e.Message;}
            catch(Exception){Warning="未能安全准备生图助手，本次仅启用对话。";}
            return route;
        }
        bool Allowed(Account data){
            return data!=null && data.device_id==choice.device_id && ImageAccount.CanReadLocal(data) &&
                data.image.group_id==choice.group &&
                (choice.model=="" || ImageAccount.Models(data).Contains(choice.model));
        }
        internal void Published(string home){
            ownerReceipt=ImageRegistration.PublishedOwner(home,Executable);
            inactiveGrant=ImageRegistration.InactiveGrant();
        }
        void CheckPublication(string home){
            if(!ownerReceipt.SequenceEqual(ImageRegistration.PublishedOwner(home,Executable)) ||
                !IO.Utf8.GetBytes(helper.Configuration).SequenceEqual(new Provider(home).Read()))
                throw new Notice("Codex 配置已变化，请刷新后重新启动。");
        }
        internal void Activate(string home,Account current,Action guard=null){
            ActivateImage(home,current,guard);
            Video.Activate(home,current,guard);
        }
        void ActivateImage(string home,Account current,Action guard){
            if(helper==null)return;
            // The standalone interop driver publishes without SharedConfig.
            if(ownerReceipt==null)Published(home);
            CheckPublication(home);
            if(!Allowed(current) || !ImageAccount.SameChoices(selected,current)){
                Warning="生图权限已变化，本次仅启用对话。请刷新账户核对。";
            }else{
                try{
                    helper.Bind(choice.device_id,choice.group,session,choice.model==""?null:choice.model,inactiveGrant);
                    if(startHost(HostCommand(Executable))=="READY" && helper.Ready(session)){
                        CheckPublication(home);
                        HostReady=true;
                        return;
                    }
                }catch(Exception){/* Never expose raw host output or system paths. */}
                Warning="本机生图助手未就绪，本次仅启用对话。请退出 Codex 后从启动器重试。";
            }
            try{
                helper.AbortActivation();
                ImageRegistration.RemoveFailed(home,helper,ownerReceipt,guard??SwitchProcesses.RequireIdle);
            }catch(Notice){throw;}
            catch(OperationCanceledException){throw;}
            catch(Exception){throw new Notice("无法安全移除本次未连接的生图配置，请核对授权和 Codex 设置后重试。");}
        }
        internal void Abort(){
            Video.Abort();
            HostReady=false;
            if(helper==null)return;
            try{helper.AbortActivation();}
            catch(Exception){Warning="本机生图助手启动失败，无法核实授权是否已撤销。请在首页关闭生图。";}
        }
        public void Dispose(){Video.Dispose();if(helper!=null)helper.Dispose();}
    }
}
