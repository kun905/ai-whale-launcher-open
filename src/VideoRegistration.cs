// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace AIWhale {
    internal static class VideoRegistration {
        static readonly Lazy<string> Digest=new Lazy<string>(()=>IO.Hash(Embedded.Read("videoMcp")));
        internal static string Hash {get{return Digest.Value;}}
        internal static string Exe {get{return VideoGrant.Executable(Hash);}}
        internal static bool Same(string a,string b){return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
        static bool Trusted(string path){
            if(String.IsNullOrEmpty(path))return false;
            string folder=Path.GetFileName(Path.GetDirectoryName(path));
            return folder!=null && Regex.IsMatch(folder,@"\Av1-[0-9a-f]{64}\z") &&
                Same(VideoGrant.Executable(folder.Substring(3)),path);
        }
        static VideoGrant Owner(){
            if(!File.Exists(VideoGrant.Choice))return null;
            var g=VideoGrant.Read(VideoGrant.Choice);
            if(!Same(HistorySources.Normalize(g.home),g.home))throw VideoGrant.Inactive();
            return g;
        }
        internal static VideoGrant Preference(Account a,string session,string home){
            if(!VideoPolicy.Enabled(a) || !VideoPolicy.HasBinding(a))return null;
            var g=Owner();
            if(g==null || !g.approved || g.session_sha256!=VideoPolicy.Digest(session) ||
               g.device!=a.device_id || g.group!=a.video.group_id ||
               !Same(g.installation,ImageRegistration.Installation) || !Same(g.home,home))return null;
            return g;
        }
        internal static void RequireHome(string home){
            var g=Owner();
            if(g!=null && !Same(g.home,home))
                throw new Notice("视频设置属于另一个 Codex 目录，请先在原目录关闭视频。");
        }
        internal static void Save(Account a,string session,string home){
            RequireHome(home);
            var models=VideoPolicy.Allowed(a);
            if(!VideoPolicy.Enabled(a) || !a.video.can_poll || models.Length==0 || session!=IO.ReadSession())
                throw new Notice("当前设备的视频授权未得到确认，请刷新账户。");
            VideoGrant.Save(VideoGrant.Choice,new VideoGrant{approved=true,mode=VideoPolicy.Mode,home=home,
                installation=ImageRegistration.Installation,device=a.device_id,group=a.video.group_id,
                session_sha256=VideoPolicy.Digest(session),models=models});
        }
        internal static byte[] Plain(byte[] before){
            string text;
            try{text=IO.Utf8.GetString(before);}catch(System.Text.DecoderFallbackException){return before;}
            if(!ManagedMcpConfig.Video.Marked(text))return before;
            try{return IO.Utf8.GetBytes(ManagedMcpConfig.Video.RemoveManaged(text,Trusted));}
            catch(Notice){Provider.Parse(text);return before;}
        }
        internal static FileStream Prepare(string home,string text,out string config){
            RequireHome(home);
            if(ManagedMcpConfig.Video.Marked(text))throw new Notice("无法核实原视频配置，已保留原文件。");
            config=ManagedMcpConfig.Video.Plan(text,Exe);
            var bytes=Embedded.Read("videoMcp");
            ImageMcp.Install(Exe,bytes);
            var pin=HistoryFile.Open(Exe,false,IO.Root);
            try{
                using(var hash=SHA256.Create())
                    if(pin.Length!=bytes.Length || IO.Hex(hash.ComputeHash(pin))!=Hash)throw VideoGrant.Inactive();
                return pin;
            }catch{pin.Dispose();throw;}
        }
        internal static bool Configured(string home){
            var text=IO.Utf8.GetString(new Provider(home).Read());
            if(!ManagedMcpConfig.Video.Marked(text))return false;
            return Provider.SharedMode(ManagedMcpConfig.Video.Remove(text,Exe))=="relay";
        }
        internal static bool Applied(Account a,string session,string home){
            try{
                if(Preference(a,session,home)==null || !Configured(home))return false;
                var g=VideoGrant.Read(VideoGrant.Gate);
                return g.approved && g.device==a.device_id && g.group==a.video.group_id &&
                    g.session_sha256==VideoPolicy.Digest(session) && g.helper_sha256==Hash &&
                    VideoPolicy.RequestID(g.activation) && Same(g.home,home) && File.Exists(Exe) &&
                    g.models.SequenceEqual(VideoPolicy.Allowed(a));
            }catch{return false;}
        }
        static void Remove(VideoGrant owner,Action guard){
            guard();
            string home=owner.home;
            HistorySources.CheckDirectory(home,home);
            if(SharedConfig.Pending(home))throw new Notice("请先完成通道恢复。");
            var cfg=new Provider(home);
            var before=cfg.Read();
            var text=IO.Utf8.GetString(before);
            if(!ManagedMcpConfig.Video.Marked(text))return;
            var next=IO.Utf8.GetBytes(ManagedMcpConfig.Video.RemoveManaged(text,Trusted));
            if(!before.SequenceEqual(next)){
                SharedConfig.Archive(home,before);
                guard();
                HistorySources.CheckDirectory(home,home);
                IO.Write(cfg.FileName,next,before);
                if(!next.SequenceEqual(cfg.Read()))throw new Notice("视频配置已变化，请重新核对。");
            }
        }
        // First close the local gate, even if Codex is still running. A later
        // guarded channel switch can safely detach a leftover managed block.
        internal static string Stop(bool forget=true){
            VideoGrant.Disarm();
            try{
                var owner=Owner();
                if(owner==null)return "";
                if(forget){owner.approved=false;VideoGrant.Save(VideoGrant.Choice,owner);}
                Remove(owner,SwitchProcesses.RequireIdle);
                if(forget)File.Delete(VideoGrant.Choice);
                return "";
            }catch{return "本机视频已停用，下次切换通道时会核对配置。";}
        }
        internal static void Uninstall(Action guard,string folder){
            var owner=Owner();
            if(owner==null || !Same(folder,owner.installation))return;
            VideoGrant.Disarm();
            Remove(owner,guard);
            File.Delete(VideoGrant.Choice);
        }
    }

    internal sealed class VideoLaunch:IDisposable {
        Account selected;
        string session;
        FileStream pin;
        byte[] inactive,activation;
        internal bool Prepared {get{return pin!=null;}}
        internal string Warning {get;private set;}
        internal void Select(Account a,string paired){selected=a;session=paired;}
        internal string Prepare(string home,string text){
            if(!VideoPolicy.Enabled(selected))return text;
            try{
                var choice=VideoRegistration.Preference(selected,session,home);
                if(choice==null || VideoPolicy.Allowed(selected).Length==0 || !selected.video.can_poll)
                    throw new Notice("视频未连接，请在启动器核对本机视频授权。");
                string result;
                pin=VideoRegistration.Prepare(home,text,out result);
                return result;
            }catch(Notice e){Warning=e.Message;}
            catch{Warning="视频助手暂不可用，已保留对话通道。";}
            return text;
        }
        internal static void Begin(VideoLaunch launch){
            bool prepared=launch!=null && launch.Prepared;
            if(prepared)launch.inactive=VideoGrant.Save(VideoGrant.Gate,null);
            else VideoGrant.Disarm();
        }
        internal void Activate(string home,Account current,Action guard){
            if(!Prepared)return;
            if(guard!=null)guard();
            try{
                var g=VideoRegistration.Preference(current,session,home);
                if(g==null || !current.video.can_poll || !VideoPolicy.Allowed(current).SequenceEqual(VideoPolicy.Allowed(selected)) ||
                   !VideoRegistration.Configured(home) || IO.ReadSession()!=session || pin.SafeFileHandle.IsClosed ||
                   IO.HashFile(VideoRegistration.Exe)!=VideoRegistration.Hash || inactive==null)throw VideoGrant.Inactive();
                g.activation=Guid.NewGuid().ToString("N");
                g.helper_sha256=VideoRegistration.Hash;
                g.models=VideoPolicy.Allowed(current);
                activation=VideoGrant.Save(VideoGrant.Gate,g,inactive);
                if(!VideoRegistration.Applied(current,session,home))throw VideoGrant.Inactive();
            }catch{
                Abort();
                Warning="未能核实本机视频授权。请检查视频开关后重新启动。";
            }
            if(guard!=null)guard();
        }
        internal void Abort(){
            if(activation==null)return;
            try{VideoGrant.Disarm(activation);}catch{Warning="请刷新启动器并核对视频授权。";}
            activation=null;
        }
        public void Dispose(){if(pin!=null)pin.Dispose();}
    }
}