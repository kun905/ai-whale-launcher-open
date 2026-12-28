// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;

namespace AIWhale {
    // Only a local owner can attest an active grant or authorize uninstall.
    // A guarded relaunch can also replace a verified leftover registration.
    internal static class ImageRegistration {
        sealed class Owner {
            public string home {get;set;}
            public string installation {get;set;}
            public string executable {get;set;}
            public string previous {get;set;}
        }
        sealed class Grant {
            public int version {get;set;}
            public string provider {get;set;}
            public long device_id {get;set;}
            public long group_id {get;set;}
            public string session_sha256 {get;set;}
            public string helper_sha256 {get;set;}
            public string activation {get;set;}
            public string model {get;set;}
        }
        static string OwnerPath {get{return IO.Data("image-owner.dpapi");}}
        internal static string Installation {get{return AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');}}
        static bool Same(string a,string b){return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
        static bool Trusted(string file){
            if(String.IsNullOrEmpty(file) || Path.GetFileName(file)!="WhaleImageMcp.exe")return false;
            var folder=Path.GetDirectoryName(file);
            return Same(Path.GetDirectoryName(folder),IO.Data("ImageMcp")) &&
                Regex.IsMatch(Path.GetFileName(folder),@"\Av\d+\.\d+\.\d+-[a-f0-9]{64}\z");
        }
        static Owner Load(){
            if(!File.Exists(OwnerPath))return null;
            try{
                HistoryFile.ValidatePath(OwnerPath,IO.Root);
                var o=IO.Parse<Owner>(IO.Utf8.GetString(IO.Unprotect(OwnerPath)));
                if(String.IsNullOrEmpty(o.home))return null;
                if(!Same(HistorySources.Normalize(o.home),o.home) || !Trusted(o.executable) ||
                   (o.previous!=null && !Trusted(o.previous)) || String.IsNullOrEmpty(o.installation))
                    throw new InvalidDataException();
                return o;
            }catch{throw new Notice("无法确认原生图配置的归属，已保留现有配置。");}
        }
        static void Save(Owner owner,byte[] expected=null){
            HistoryFile.ValidatePath(OwnerPath,IO.Root);
            var bytes=IO.Utf8.GetBytes(owner==null?"{}":IO.Serialize(owner));
            IO.Write(OwnerPath,ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser),expected);
            if(!bytes.SequenceEqual(IO.Unprotect(OwnerPath)))throw new Notice("无法核验本机生图配置记录。");
        }

        static string Strip(string text,Owner owner){
            try{return ImageMcpConfig.Remove(text,owner.executable);}
            catch(Notice){
                if(owner.previous==null)throw;
                return ImageMcpConfig.Remove(text,owner.previous);
            }
        }
        internal static byte[] Plain(string home,byte[] before){
            var owner=Load();
            if(owner!=null && !Same(owner.home,home))return before;
            string text;
            try{text=IO.Utf8.GetString(before);}
            catch(System.Text.DecoderFallbackException){return before;}
            if(!ImageMcpConfig.Marked(text))return before;
            try{return IO.Utf8.GetBytes(ImageMcpConfig.RemoveManaged(text,Trusted));}
            catch(Notice){
                // A manually edited, valid entry has become user-owned.
                // Keep it verbatim and let the image preflight report conflict.
                Provider.Parse(text);
                return before;
            }
        }
        internal static void RequireHome(string home){
            var owner=Load();
            if(owner!=null && !Same(owner.home,home))
                throw new Notice("生图配置属于另一个 Codex 目录，请先关闭原目录的生图。");
        }

        // Record both versions before publication, so a process interruption
        // before or after IO.Write can still be recovered without guessing.
        internal static void Begin(string home,string executable){
            // Publish an explicit empty marker even on first use. It can be
            // pinned while a failed activation rolls back its own TOML block.
            ImageMcp.Disarm(initialize:executable!=null);
            if(executable==null)return;
            var current=Load();
            if(!Trusted(executable) || current!=null && !Same(current.home,home))
                throw new Notice("原生图配置属于另一个 Codex 目录，请先在原目录关闭生图。");
            Save(new Owner{home=home,installation=Installation,executable=executable,
                previous=current==null?null:current.executable});
        }
        internal static void Complete(string home,string executable){
            var current=Load();
            if(current==null || !Same(current.home,home))return;
            if(executable==null)Save(null);
            else if(current.previous!=null){current.previous=null;Save(current);}
        }

        // A new publication rewrites the protected owner even if it points to
        // the same helper. A delayed failure cannot claim that registration.
        internal static byte[] PublishedOwner(string home,string executable){
            using(HistoryFile.Open(OwnerPath,false,IO.Root)){
                var owner=Load();
                if(owner==null || owner.previous!=null || !Same(owner.home,home) ||
                   !Same(owner.installation,Installation) || !Same(owner.executable,executable))throw Changed();
                return File.ReadAllBytes(OwnerPath);
            }
        }
        static Notice Changed(){return new Notice("本机生图配置或授权已变化，请核对后重新启动。");}
        internal static byte[] InactiveGrant(){
            using(HistoryFile.Open(ImageMcp.Gate,false,IO.Root)){
                if(IO.Utf8.GetString(IO.Unprotect(ImageMcp.Gate))!="{}")throw Changed();
                return File.ReadAllBytes(ImageMcp.Gate);
            }
        }
        internal static void RemoveFailed(string home,ImageMcp helper,byte[] receipt,Action guard){
            guard();
            var cfg=new Provider(home);
            var before=IO.Utf8.GetBytes(helper.Configuration);
            if(!before.SequenceEqual(cfg.Read()))throw Changed();
            var next=IO.Utf8.GetBytes(ImageMcpConfig.Remove(helper.Configuration,helper.Executable));
            SharedConfig.Archive(home,before);
            guard();
            HistorySources.CheckDirectory(home,home);
            if(SharedConfig.Pending(home))throw Changed();
            // Never call Remove/Stop here: those intentionally revoke any
            // active grant. Hold the inactive file across both replacements.
            using(HistoryFile.Open(ImageMcp.Gate,false,IO.Root)){
                InactiveGrant();
                using(HistoryFile.Open(OwnerPath,false,IO.Root)){
                    if(!receipt.SequenceEqual(PublishedOwner(home,helper.Executable)))throw Changed();
                    IO.Write(cfg.FileName,next,before);
                    if(!next.SequenceEqual(cfg.Read()))throw Changed();
                }
                Save(null,receipt);
            }
        }

        // For an image-only change, never re-run the account or history switch.
        // During a live Codex session revoke local access first. The next
        // guarded switch removes any pending block from the shared file.
        internal static void Remove(Action guard,string installation=null){
            var owner=Load();
            if(installation!=null && owner==null){
                // An active grant without its owner could belong to a different
                // installation. Require a deliberate disable before uninstall.
                var gate=IO.Data("image-access.dpapi");
                HistoryFile.ValidatePath(gate,IO.Root);
                if(File.Exists(gate) && IO.Utf8.GetString(IO.Unprotect(gate))!="{}")
                    throw new Notice("无法核对生图配置归属，请先在启动器关闭生图。");
                return;
            }
            if(installation!=null && !Same(owner.installation,installation))return;
            ImageMcp.Disarm();
            if(owner==null)return;
            var home=owner.home;
            guard();
            HistorySources.CheckDirectory(home,home);
            if(SharedConfig.Pending(home))throw new Notice("请先完成通道恢复，再清理生图配置。");
            var cfg=new Provider(home);
            var before=cfg.Read();
            var next=IO.Utf8.GetBytes(Strip(IO.Utf8.GetString(before),owner));
            if(!before.SequenceEqual(next)){
                SharedConfig.Archive(home,before);
                guard();
                HistorySources.CheckDirectory(home,home);
                IO.Write(cfg.FileName,next,before);
                if(!next.SequenceEqual(cfg.Read()))throw new Notice("生图配置已变化，请退出 Codex 后重试。");
            }
            Save(null);
        }
        internal static string Stop(){
            try{Remove(SwitchProcesses.RequireIdle);return "";}
            catch{
                ImageMcp.Disarm();
                return "生图授权已停用。请退出 Codex，下一次切换时将重新核对生图配置。";
            }
        }
        internal static void Uninstall(Action guard,string installation){
            if(String.IsNullOrEmpty(installation))throw new Notice("无法确认卸载目录。");
            Remove(guard,installation);
            ImagePreference.Clear(installation);
        }

        // An old encrypted grant can survive a restart. Open only the current
        // host's event without setting or consuming its dispatch notification.
        internal static bool HostReady(string activation){
            if(activation==null || !Regex.IsMatch(activation,@"\A[a-f0-9]{32}\z"))return false;
            try{
                EventWaitHandle signal;
                if(!EventWaitHandle.TryOpenExisting(@"Local\AIWhale.Image."+activation,
                    EventWaitHandleRights.Synchronize,out signal))return false;
                signal.Dispose();
                return true;
            }catch(UnauthorizedAccessException){return false;}
            catch(IOException){return false;}
        }
        internal static bool Applied(string home,ImagePreference pref){
            if(pref==null)return false;
            var owner=Load();
            var file=IO.Data("image-access.dpapi");
            if(owner==null || !Same(owner.home,home) || !File.Exists(file))return false;
            HistoryFile.ValidatePath(file,IO.Root);
            var grant=IO.Parse<Grant>(IO.Utf8.GetString(IO.Unprotect(file)));
            if(grant==null || grant.version!=ImageMcp.GrantVersion || grant.provider!="sub2api" ||
               grant.group_id<=0 || Group.IsTier(grant.group_id) || grant.group_id!=pref.group ||
               grant.device_id!=pref.device_id || grant.session_sha256!=pref.session_sha256 ||
               (grant.model??"")!=pref.model || !HostReady(grant.activation) ||
               grant.helper_sha256!=ImageMcp.BundledHash ||
               Path.GetFileName(Path.GetDirectoryName(owner.executable))!="v"+ImageMcp.Version+"-"+grant.helper_sha256 ||
               !File.Exists(owner.executable))return false;
            var text=IO.Utf8.GetString(new Provider(home).Read());
            if(!ImageMcpConfig.Marked(text))return false;
            try{return Provider.SharedMode(ImageMcpConfig.Remove(text,owner.executable))=="relay";}
            catch(Notice){return false;}
        }
    }

    internal sealed class ImagePreference {
        public string mode {get;set;}
        public long device_id {get;set;}
        public string session_sha256 {get;set;}
        public string model {get;set;}
        public bool reviewed {get;set;}
        public string installation {get;set;}
        public string homeKey {get;set;}
        public long group {get;set;}
        static string FileName {get{return IO.Data("image-choice.dpapi");}}
        // v0.4.0 left an encrypted {} on explicit disable. An existing choice,
        // including a cleared or unreadable one, must never trigger auto-enrolment.
        internal static bool DefaultOn(Account account,string home){
            if(!ImageAccount.Available(account) || ImageAccount.Enabled(account) ||
                !account.enabled || String.IsNullOrEmpty(home))return false;
            try{
                if(SharedConfig.Pending(home) || ImageMcp.HasPersonalSkill(home))return false;
                HistoryFile.ValidatePath(FileName,IO.Root);
                try{File.GetAttributes(FileName);return false;}
                catch(FileNotFoundException){return true;}
            }catch{return false;}
        }
        internal static void ClaimDefault(){
            HistoryFile.ValidatePath(FileName,IO.Root);
            var marker=System.Security.Cryptography.ProtectedData.Protect(IO.Utf8.GetBytes("{}"),null,
                System.Security.Cryptography.DataProtectionScope.CurrentUser);
            // Never overwrite a preference saved from another copy of the launcher.
            using(var stream=new FileStream(FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                stream.Write(marker,0,marker.Length);
                stream.Flush(true);
            }
        }
        internal static void SkipDefault(){
            if(!File.Exists(FileName))ClaimDefault();
        }
        internal static ImagePreference Read(Account account,string session,string home){
            if(!File.Exists(FileName) || account==null || account.image==null || account.image.mode!=ImageAccount.LocalMode)return null;
            HistoryFile.ValidatePath(FileName,IO.Root);
            var p=IO.Parse<ImagePreference>(IO.Utf8.GetString(IO.Unprotect(FileName)));
            if(p==null || p.mode!=ImageAccount.LocalMode || p.device_id!=account.device_id ||
                p.session_sha256!=IO.Hash(IO.Utf8.GetBytes(session)))return null;
            if(p.homeKey!=HistorySources.Key(home) ||
                !String.Equals(p.installation,ImageRegistration.Installation,StringComparison.OrdinalIgnoreCase))return null;
            return p;
        }
        internal static void Save(Account current,string session,string model,bool reviewed,string home){
            if(IO.ReadSession()!=session || !ImageAccount.Enabled(current) || !ImageAccount.Available(current) ||
                (model!="" && !ImageAccount.Models(current).Contains(model)))throw new Notice("设备或图片模型已变化，请重新核对。");
            var p=new ImagePreference{mode=ImageAccount.LocalMode,device_id=current.device_id,session_sha256=IO.Hash(IO.Utf8.GetBytes(session)),
                group=current.image.group_id,model=model,reviewed=reviewed,homeKey=HistorySources.Key(home),
                installation=ImageRegistration.Installation};
            HistoryFile.ValidatePath(FileName,IO.Root);
            IO.Protect(FileName,IO.Utf8.GetBytes(IO.Serialize(p)));
        }
        internal static void Clear(string installation=null){
            if(!File.Exists(FileName))return;
            HistoryFile.ValidatePath(FileName,IO.Root);
            if(installation!=null){
                var p=IO.Parse<ImagePreference>(IO.Utf8.GetString(IO.Unprotect(FileName)));
                if(p==null || !String.Equals(p.installation,installation,StringComparison.OrdinalIgnoreCase))return;
            }
            IO.Protect(FileName,IO.Utf8.GetBytes("{}"));
        }
    }
}
