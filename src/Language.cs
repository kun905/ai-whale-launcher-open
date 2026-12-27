// SPDX-License-Identifier: AGPL-3.0-only
// Port of syncOfficialLocaleSetting, assets/inject/renderer-inject/00-prelude.js
// Copyright (c) 2026 BigPizzaV3 / CodexPlusPlus contributors, 52538d9.
// AI Whale 2026-12-19: per-home settings via official stdio config methods,
// no renderer modifications. Preserve later manual edits.
using System;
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
        }
        internal sealed class View {
            public bool chinese {get;set;}
            public bool managed {get;set;}
            public bool changed {get;set;}
            public bool unavailable {get;set;}
            public string pending {get;set;}
        }
        // The desktop may still be editing config.toml. Store only the
        // requested locale and its original state until a guarded launch.
        internal sealed class Pending {
            public string homeKey {get;set;}
            public string before {get;set;}
            public bool chinese {get;set;}
        }
        internal static Pending Queued(Preferences prefs,string home){
            var next=prefs==null?null:prefs.pendingLanguage;
            return next!=null && next.homeKey==Path.GetFileName(Record(home))?next:null;
        }
        internal static void Queue(Preferences prefs,string home,bool? chinese){
            var old=prefs.pendingLanguage;
            prefs.pendingLanguage=chinese.HasValue?new Pending{
                homeKey=Path.GetFileName(Record(home)),before=ReadLocaleOverride(new Provider(home).Read()),chinese=chinese.Value
            }:null;
            try{prefs.Save();}catch{prefs.pendingLanguage=old;throw;}
        }
        internal static bool ApplyPending(string cli,string home,Pending next){
            var cfg=new Provider(home);
            if(next==null || next.homeKey!=Path.GetFileName(Record(home)) ||
               ReadLocaleOverride(cfg.Read())!=next.before)return false;
            Sync(cli,home,cfg.State()=="relay",next.chinese);
            return true;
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
            if(value==null || value.appliedLocale!=Chinese || !IsLocale(value.previousValue))
                throw new Notice("语言记录无效，已保留现有设置。");
            return value;
        }
        static void WriteManagedLocale(string home,Managed before){
            var file=Record(home);
            if(before!=null)IO.Protect(file,IO.Utf8.GetBytes(IO.Serialize(before)));
            else if(File.Exists(file))File.Delete(file);
        }
        static string ReadLocaleOverride(byte[] contents){
            var config=Provider.Parse(IO.Utf8.GetString(contents));
            var desktop=Provider.Table(config,"desktop");
            if(desktop==null || !desktop.ContainsKey("localeOverride"))return null;
            string value=desktop["localeOverride"] as string;
            if(value==null || !IsLocale(value))throw new Notice("语言设置格式不受支持，原设置已保留。");
            return value;
        }
        internal static View Status(string home,Preferences prefs=null){
            try{
                Provider.CheckDirectory(home);
                var current=ReadLocaleOverride(new Provider(home).Read());
                var managed=ReadManagedLocale(home);
                var next=Queued(prefs,home);
                return new View{chinese=current==Chinese,managed=managed!=null,changed=managed!=null && current!=managed.appliedLocale,
                    pending=next==null?null:next.chinese?"chinese":"restore"};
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
        internal static string Sync(string cli,string home,bool relay,bool enabled){
            Provider.PrepareTools(home,relay);
            var managed=ReadManagedLocale(home);
            var config=new Provider(home);
            var before=config.Read();
            var active=ReadLocaleOverride(before);
            if(!enabled && managed==null)return "此账号没有需要恢复的语言设置。";
            if(enabled && active==Chinese)return "当前账号已使用简体中文。";
            if(!enabled && active!=managed.appliedLocale){
                WriteManagedLocale(home,null);
                return "已保留你自行设置的语言。";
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
            if(!enabled)WriteManagedLocale(home,null);
            return enabled?"已设为简体中文，重新启动该账号的 Codex 后生效。":"已恢复原语言，重启 Codex 后生效。";
        }
    }
}
