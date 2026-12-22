// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Threading;
using Tomlyn.Model;

namespace AIWhale {
    internal sealed partial class Provider {
        // Only change the two provider-specific TOML tokens. Never translate
        // arbitrary strings in comments, paths, prompts or other tables.
        static string SharedSelector {get{return "model_provider = \""+SharedId+"\"";}}
        static string ChangeBlock(string text,bool toRelay){
            var from=toRelay?Id:SharedId;
            var to=toRelay?SharedId:Id;
            string a=SelectStart+"\n"+(toRelay?SelectLine:SharedSelector)+"\n";
            string b=SelectStart+"\n"+(toRelay?SharedSelector:SelectLine)+"\n";
            string c="\n"+Block(from)+"\n";
            int i=text.IndexOf(a,StringComparison.Ordinal),j=text.LastIndexOf(c,StringComparison.Ordinal);
            if(i<0 || j<=i || i!=text.LastIndexOf(a,StringComparison.Ordinal) || j!=text.IndexOf(c,StringComparison.Ordinal))
                throw new Notice("通道标记有变化，请核对 Codex 配置。");
            return text.Substring(0,i)+b+text.Substring(i+a.Length,j-i-a.Length)+"\n"+Block(to)+"\n"+text.Substring(j+c.Length);
        }
        internal static string SharedPlain(string text){
            var root=Parse(text);
            if(root.ContainsKey("sqlite_home") || root.ContainsKey("experimental_thread_store"))
                throw new Notice("检测到独立数据库目录，已停止切换。请先确认原版 Codex 的存储位置。");
            var tables=Table(root,"model_providers");
            if(Value(root,"model_provider")!=SharedId){
                if(tables!=null && tables.ContainsKey(SharedId))throw new Notice("通道名称已被其他配置占用，已保留原文件。");
                try{VerifyOfficial(root);}
                catch(Notice){throw new Notice("当前 Codex 由其他服务商或登录配置管理。请先在原管理器恢复官方通道，已保留原配置。");}
                if(text.Contains(Start) || text.Contains(SelectStart))throw new Notice("请先检查已有的 AI Whale 配置标记。");
                return text;
            }
            if(!SameSettings(Table(tables,SharedId),Table(Table(Parse(Block(SharedId)),"model_providers"),SharedId)))
                throw new Notice("当前中转服务地址或授权方式已被改动，已停止切换。");
            string plain;
            try {plain=Restore(ChangeBlock(text,false));}
            catch(Notice){plain=RepairManaged(text,SharedId);}
            VerifyOfficial(Parse(plain));
            return plain;
        }
        internal static string SharedMode(string text){
            SharedPlain(text);
            return Value(Parse(text),"model_provider")==SharedId?"relay":"direct";
        }
        internal static string EnableShared(string text){
            string plain=SharedPlain(text);
            var result=ChangeBlock(Enable(plain),true);
            if(SharedPlain(result)!=plain)throw new Notice("无法验证通道配置的还原结果。");
            return result;
        }
    }

    // A separate journal for each native home complements the native
    // provider-sync journal. Never restore a database over a new conversation.
    internal static class SharedConfig {
        sealed class Record {
            public string config {get;set;}
            public bool existed {get;set;}
            public bool pending {get;set;}
            public string homeKey {get;set;}
            public string before {get;set;}
            public string target {get;set;}
        }
        static string Key(string home){return HistorySources.Key(home.TrimEnd('\\'));}
        static string FileFor(string home){return IO.Data("channel-"+Key(home)+".dpapi");}
        static Record Load(string home){
            var file=FileFor(home);
            if(!File.Exists(file))return null;
            try{
                HistoryFile.ValidatePath(file,IO.Root);
                var state=Newtonsoft.Json.JsonConvert.DeserializeObject<Record>(IO.Utf8.GetString(IO.Unprotect(file)));
                if(state==null || state.homeKey!=Key(home) || state.config==null)throw new InvalidDataException();
                Provider.SharedPlain(state.config);
                return state;
            }catch{throw new Notice("无法验证该目录的加密配置备份，请保留备份并核对 Windows 用户。");}
        }
        static void Save(string home,Record snapshot){
            string file=FileFor(home);
            HistoryFile.ValidatePath(file,IO.Root);
            var bytes=IO.Utf8.GetBytes(Newtonsoft.Json.JsonConvert.SerializeObject(snapshot));
            IO.Protect(file,bytes);
            if(!IO.Unprotect(file).SequenceEqual(bytes))throw new Notice("配置备份验证失败，已停止切换。");
        }
        internal static string Home(bool create){
            var home=HistorySources.Normalize(Provider.DefaultHome());
            if(home==null || !HistorySources.IsShared(home))throw new Notice("请确认本机 Codex 目录，不能使用网络位置或启动器目录。");
            HistorySources.CheckDirectory(home,home);
            if(create)Directory.CreateDirectory(home);
            return home;
        }
        internal static bool Pending(string home){var r=Load(home);return r!=null && r.pending;}
        internal static object View(NativeHistoryReport report){
            try{
                string home=Home(false);
                var saved=Load(home);
                string mode=new Provider(home).State();
                return new {mode,home,report,firstUse=saved==null,pending=saved!=null && saved.pending,canRestore=saved!=null || mode=="relay"};
            }catch{return new {mode="external",pending=false,canRestore=false,firstUse=true};}
        }
        internal static NativeHistoryReport Apply(bool relay,bool restore,Action guard,IProgress<string> progress,CancellationToken cancel){
            guard();
            cancel.ThrowIfCancellationRequested();
            var home=Home(true);
            var cfg=new Provider(home);
            var saved=Load(home);
            if(saved!=null && saved.pending && !restore)throw new Notice("上次切换中断，请在「对话与项目」里先还原设置。");
            if(!String.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CODEX_SQLITE_HOME")) &&
               !String.Equals(HistorySources.Normalize(Environment.GetEnvironmentVariable("CODEX_SQLITE_HOME")),home,StringComparison.OrdinalIgnoreCase))
                throw new Notice("当前索引保存在其他目录，已暂停切换以免遗漏记录。");
            var before=cfg.Read();
            var raw=IO.Utf8.GetString(before);
            var plain=Provider.SharedPlain(raw);
            var initial=saved??new Record{config=plain,existed=File.Exists(cfg.FileName),homeKey=Key(home)};
            if(restore)relay=false;
            if(restore && saved!=null && (raw==saved.config || raw==Provider.EnableShared(saved.config)))
                plain=saved.config;
            string desired=relay?Provider.EnableShared(plain):plain;
            var next=IO.Utf8.GetBytes(desired);
            var target=relay?Provider.SharedId:"openai";
            if(restore)NativeHistory.Run(home,target,"recover",progress,cancel);
            else NativeHistory.Run(home,target,"status",progress,cancel);
            guard();
            cancel.ThrowIfCancellationRequested();
            if(!before.SequenceEqual(cfg.Read()))throw new Notice("Codex 配置已变化，请重新切换。");
            initial.pending=true;
            initial.before=IO.Hash(before);
            initial.target=IO.Hash(next);
            Save(home,initial);
            if(relay)Provider.InstallHelper();
            if(!before.SequenceEqual(next) || !File.Exists(cfg.FileName))IO.Write(cfg.FileName,next,before);
            try{
                guard();
                if(cfg.State()!=(relay?"relay":"direct"))throw new Notice("无法验证当前通道，请检查配置。");
                var result=NativeHistory.Sync(home,target,progress,CancellationToken.None);
                if(!next.SequenceEqual(cfg.Read()))throw new Notice("配置在切换时发生变化，请核对通道。");
                initial.pending=false;
                Save(home,initial);
                if(restore){
                    if(!initial.existed && next.Length==0 && cfg.Read().Length==0)File.Delete(cfg.FileName);
                    File.Delete(FileFor(home));
                }
                return result;
            }catch{
                // Leave the pending marker until recovery has verified the
                // index. Avoid undoing edits by Codex or another program.
                if(!before.SequenceEqual(next) && next.SequenceEqual(cfg.Read()))IO.Write(cfg.FileName,before,next);
                throw;
            }
        }
    }
}
