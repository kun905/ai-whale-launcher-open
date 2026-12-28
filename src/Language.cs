// SPDX-License-Identifier: AGPL-3.0-only
// Port of syncOfficialLocaleSetting, assets/inject/renderer-inject/00-prelude.js
// Copyright (c) 2026 BigPizzaV3 / CodexPlusPlus contributors, 52538d9.
// AI Whale: per-home settings via official stdio config methods. Preserve
// later manual edits. Offline language support requires a separate opt-in.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text.RegularExpressions;

namespace AIWhale {
    internal static class Language {
        internal const string Chinese="zh-CN";
        internal sealed class Managed {
            public string appliedLocale {get;set;}
            public string previousValue {get;set;}
            public string homeKey {get;set;}
            public bool offline {get;set;}
        }
        internal sealed class View {
            public bool chinese {get;set;}
            public bool originalChinese {get;set;}
            public bool managed {get;set;}
            public bool changed {get;set;}
            public bool unavailable {get;set;}
            public bool unsupported {get;set;}
            public string pending {get;set;}
            public bool offline {get;set;}
            public string result {get;set;}
        }
        // A locale preference is never proof that a particular launch succeeded.
        // A launch result belongs to one home and one desktop installation.
        // Only the status string reaches the WebView, never the executable path.
        sealed class Feedback {
            internal string program,version,result;
        }
        static readonly Dictionary<string,Feedback> results=new Dictionary<string,Feedback>(StringComparer.OrdinalIgnoreCase);
        internal static void SetResult(string home,StoreApp app,bool ready){
            string file=Record(home);
            lock(results)results[file]=new Feedback{program=app.PathName,version=app.Version,result=ready?"ready":"unconfirmed"};
        }
        // The desktop may still be editing config.toml. Store only the
        // requested locale and its original state until a guarded launch.
        internal sealed class Pending {
            public string homeKey {get;set;}
            public string before {get;set;}
            public bool chinese {get;set;}
            public bool offline {get;set;}
        }
        internal static Pending Queued(Preferences prefs,string home){
            var next=prefs==null?null:prefs.pendingLanguage;
            return next!=null && next.homeKey==Path.GetFileName(Record(home))?next:null;
        }
        internal static void Queue(Preferences prefs,string home,bool? chinese,bool offline=false){
            var old=prefs.pendingLanguage;
            prefs.pendingLanguage=chinese.HasValue?new Pending{
                homeKey=Path.GetFileName(Record(home)),before=ReadLocaleOverride(new Provider(home).Read()),
                chinese=chinese.Value,offline=chinese.Value && offline
            }:null;
            try{prefs.Save();}catch{prefs.pendingLanguage=old;throw;}
        }
        internal static bool ApplyPending(string cli,string home,Pending next){
            if(next==null || (next.offline && !next.chinese) || next.homeKey!=Path.GetFileName(Record(home)))return false;
            var cfg=new Provider(home);
            // A manual change cancels the queued choice even when the route also changed.
            if(ReadLocaleOverride(cfg.Read())!=next.before)return false;
            return Sync(cli,home,cfg.State()=="relay",next.chinese,next.offline,next)!=null;
        }
        static string Record(string home){
            return IO.Data("locale-"+IO.Hash(IO.Utf8.GetBytes(Path.GetFullPath(home).ToUpperInvariant())).Substring(0,32)+".dpapi");
        }
        static bool IsLocale(string value){
            return value==null || Regex.IsMatch(value,@"\A[A-Za-z0-9_-]{0,48}\z");
        }
        static Managed ReadManagedLocale(string home){
            var file=Record(home);
            if(!File.Exists(file))return null;
            if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0 || new FileInfo(file).Length>4096)
                throw new Notice("语言记录异常，已保留现有设置。");
            var value=IO.Parse<Managed>(IO.Utf8.GetString(IO.Unprotect(file)));
            // Older records carry no home key and authorize normal locale restoration only.
            if(value==null || value.appliedLocale!=Chinese || !IsLocale(value.previousValue) ||
               ((value.offline || value.homeKey!=null) && value.homeKey!=Path.GetFileName(file)))
                throw new Notice("语言记录无效，已保留现有设置。");
            return value;
        }
        static void WriteManagedLocale(string home,Managed value){
            var file=Record(home);
            if(value!=null){
                value.homeKey=Path.GetFileName(file);
                IO.Protect(file,IO.Utf8.GetBytes(IO.Serialize(value)));
            }else if(File.Exists(file))File.Delete(file);
            lock(results)results.Remove(file);
        }
        internal static string DisableOffline(string home){
            var managed=ReadManagedLocale(home);
            if(managed!=null && managed.offline){
                managed.offline=false;
                // The user may have selected Chinese in Codex before opting in.
                WriteManagedLocale(home,managed.previousValue==Chinese?null:managed);
            }
            return "离线加载已关闭。下次启动将使用 Codex 自身的语言设置。";
        }
        static string ReadLocaleOverride(byte[] contents){
            var config=Provider.Parse(IO.Utf8.GetString(contents));
            if(!config.ContainsKey("desktop"))return null;
            var desktop=Provider.Table(config,"desktop");
            if(desktop==null)throw new Notice("桌面设置格式不受支持，原设置已保留。");
            if(!desktop.ContainsKey("localeOverride"))return null;
            string value=desktop["localeOverride"] as string;
            if(value==null || !IsLocale(value))throw new Notice("语言设置格式不受支持，原设置已保留。");
            return value;
        }
        internal static View Status(string home,Preferences prefs=null,StoreApp app=null){
            try{
                Provider.CheckDirectory(home);
                var current=ReadLocaleOverride(new Provider(home).Read());
                var managed=ReadManagedLocale(home);
                var next=Queued(prefs,home);
                bool offline=current==Chinese && managed!=null && managed.offline;
                bool unsupported=app!=null && !OfflineChinese.Supported(app);
                string result=null;
                if(offline && app!=null && !unsupported){
                    Feedback last;
                    string file=Record(home);
                    lock(results)if(results.TryGetValue(file,out last) && last.version==app.Version &&
                        String.Equals(last.program,app.PathName,StringComparison.OrdinalIgnoreCase))result=last.result;
                }
                return new View{chinese=current==Chinese,managed=managed!=null,changed=managed!=null && current!=managed.appliedLocale,
                    unsupported=unsupported,
                    originalChinese=managed!=null && current==Chinese && managed.previousValue==Chinese,
                    offline=offline,result=result,pending=next==null?null:next.offline?"offline":next.chinese?"chinese":"restore"};
            }catch{return new View{unavailable=true};}
        }
        // Codex keeps trailing file comments at EOF. If the managed provider
        // is the last table it can insert [desktop] inside that provider's
        // delimiters. Edit a temporary provider-free copy for this case, then
        // verify and atomically commit with the original delimiters intact.
        static void Apply(string cli,string home,Provider config,byte[] before,string value){
            string temp=null;
            try{
                string target=home;
                if(config.State()=="relay"){
                    temp=IO.Data("locale-stage-"+Guid.NewGuid().ToString("N"));
                    Provider.CheckDirectory(temp);
                    Directory.CreateDirectory(temp);
                    target=temp;
                    IO.Write(new Provider(temp).FileName,IO.Utf8.GetBytes(HistorySources.IsShared(home)?Provider.SharedPlain(IO.Utf8.GetString(before)):Provider.Restore(IO.Utf8.GetString(before))));
                }
                using(var server=new CodexAppServer(cli,target,CancellationToken.None)){
                    string version=server.UserVersion();
                    if(!before.SequenceEqual(config.Read()))throw new Notice("设置刚被其他程序修改，请重新检查。");
                    server.SetLocale(value,version);
                }
                if(temp!=null){
                    var plain=IO.Utf8.GetString(new Provider(temp).Read());
                    bool shared=HistorySources.IsShared(home);
                    var merged=shared?Provider.EnableShared(plain):Provider.Enable(plain);
                    var bytes=IO.Utf8.GetBytes(merged);
                    if(ReadLocaleOverride(bytes)!=value || (shared?Provider.SharedPlain(merged):Provider.Restore(merged))!=plain)
                        throw new Notice("语言变更校验未通过，原有配置已保留。");
                    IO.Write(config.FileName,bytes,before);
                }
            }finally{
                if(temp!=null){
                    try{
                        Provider.CheckDirectory(temp);
                        if(Directory.Exists(temp))Directory.Delete(temp,true);
                    }catch{}
                }
            }
        }
        const string OfflineSaved="已保存简体中文选择，下次从 AI Whale 启动 Codex 时将尝试离线加载。";
        internal static string Sync(string cli,string home,bool relay,bool enabled,bool offline=false){
            return Sync(cli,home,relay,enabled,offline,null);
        }
        static string Sync(string cli,string home,bool relay,bool enabled,bool offline,Pending pending){
            Provider.PrepareTools(home,relay);
            var config=new Provider(home);
            var before=config.Read();
            var active=ReadLocaleOverride(before);
            // Guard the same snapshot used by the write, including after a route switch.
            if(pending!=null && pending.before!=active)return null;
            var managed=ReadManagedLocale(home);
            if(!enabled && managed==null)return "没有需要恢复的语言设置。";
            if(enabled && active==Chinese){
                if(!offline)return managed!=null && managed.offline?DisableOffline(home):"已选择简体中文。";
                if(managed==null || !managed.offline){
                    // Upgrade an existing preference without re-writing config.toml
                    // or losing the language that predates the original selection.
                    if(!before.SequenceEqual(config.Read()))throw new Notice("设置刚被其他程序修改，请重新检查。");
                    WriteManagedLocale(home,new Managed{appliedLocale=Chinese,
                        previousValue=managed==null?Chinese:managed.previousValue,offline=true});
                }
                return OfflineSaved;
            }
            if(!enabled && active!=managed.appliedLocale){
                WriteManagedLocale(home,null);
                return "已保留你自行设置的语言。";
            }
            if(!enabled && managed.previousValue==Chinese){
                WriteManagedLocale(home,null);
                return "已关闭离线加载，保留原来的简体中文设置。";
            }
            string value=enabled?Chinese:managed.previousValue;
            // Persist before the write so an interrupted run can still be undone.
            if(enabled)WriteManagedLocale(home,new Managed{appliedLocale=Chinese,previousValue=active});
            try{Apply(cli,home,config,before,value);}
            catch{
                if(enabled && before.SequenceEqual(config.Read()))WriteManagedLocale(home,managed);
                throw;
            }
            var after=config.Read();
            if(ReadLocaleOverride(after)!=value || config.State()=="external")
                throw new Notice("未能确认语言设置，已保留恢复记录，请检查 Codex 设置。");
            // Commit offline opt-in only after a confirmed, matching config write.
            if(enabled && offline){
                WriteManagedLocale(home,new Managed{appliedLocale=Chinese,previousValue=active,offline=true});
                return OfflineSaved;
            }
            if(!enabled)WriteManagedLocale(home,null);
            return enabled?"已保存简体中文偏好，请重新启动 Codex。":"已恢复原语言，重启 Codex 后生效。";
        }
    }
}
