// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Threading;
using Tomlyn;
using Tomlyn.Model;
using Tomlyn.Syntax;

namespace AIWhale {
    internal sealed partial class Provider {
        // Only a deliberate launch/switch may replace a foreign route. Never
        // relax SharedPlain: diagnostics and tools still inspect without takeover.
        internal static string LaunchBase(byte[] input){
            string text;
            TomlTable root;
            try{
                text=IO.Utf8.GetString(input).TrimStart('\uFEFF');
                root=Parse(text);
            }catch(System.Text.DecoderFallbackException){return UnreadableBase(input);}
            catch(Notice){return UnreadableBase(input);}
            if(root.ContainsKey("sqlite_home") || root.ContainsKey("experimental_thread_store"))
                throw new Notice("检测到独立数据库目录，已停止切换以免对话写入错误的目录。");

            // Remove whole TOML keys and tables, including quoted names,
            // dotted keys, inline providers, and nested auth definitions.
            bool foreign=false;
            try{
                text=SharedPlain(text);
                root=Parse(text);
            }
            catch(Notice){foreign=true;}
            catch(FormatException){foreign=true;}
            var route=new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal){
                "model_provider","model_providers","profile","openai_base_url","chatgpt_base_url",
                "forced_login_method","model_catalog_json","experimental_bearer_token",
                "api_key","openai_api_key","base_url"
            };
            if(foreign){
                route.Add("model");
                route.Add("review_model");
            }
            var doc=Toml.Parse(text);
            for(int i=doc.KeyValues.ChildrenCount-1;i>=0;i--){
                var kv=(KeyValueSyntax)doc.KeyValues.GetChild(i);
                if(route.Contains(KeyParts(kv.Key)[0]))doc.KeyValues.RemoveChildAt(i);
            }
            for(int i=doc.Tables.ChildrenCount-1;i>=0;i--){
                var table=(TableSyntaxBase)doc.Tables.GetChild(i);
                if(route.Contains(KeyParts(table.Name)[0]))doc.Tables.RemoveChildAt(i);
            }
            StripMarkers(doc);
            foreach(var key in route)root.Remove(key);
            string plain=doc.ToString();
            if(!SameSettings(Parse(plain),root))throw new Notice("无法保留原有的非通道设置，未写入配置。");
            return SharedPlain(plain);
        }
        static string UnreadableBase(byte[] input){
            string raw=System.Text.Encoding.UTF8.GetString(input);
            if(raw.Contains("mcp_servers") || ImageMcpConfig.Marked(raw) || ManagedMcpConfig.Video.Marked(raw))
                throw new Notice("无法解析包含 MCP 设置的 config.toml。已保留原文件，请先检查配置格式。");
            return "";
        }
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
            public bool replacing {get;set;}
            public string homeKey {get;set;}
            public string before {get;set;}
            public string target {get;set;}
        }
        static string Key(string home){return HistorySources.Key(home.TrimEnd('\\'));}
        static string FileFor(string home){return IO.Data("channel-"+Key(home)+".dpapi");}
        internal static string ArchiveFor(string home,byte[] bytes){
            return IO.Data("config-before-"+Key(home)+"-"+IO.Hash(bytes)+".dpapi");
        }
        internal static void Archive(string home,byte[] bytes){
            var path=ArchiveFor(home,bytes);
            HistoryFile.ValidatePath(path,IO.Root);
            if(!File.Exists(path))IO.Protect(path,bytes);
            if(!bytes.SequenceEqual(IO.Unprotect(path)))throw new Notice("旧配置备份验证失败，已停止切换。");
        }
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
        // Keep an orphan native recovery journal visible even when a previous
        // launcher was interrupted before it could persist its DPAPI marker.
        static volatile string pendingHome;
        static bool NativePending(string home){
            return String.Equals(home,pendingHome,StringComparison.OrdinalIgnoreCase);
        }
        internal static bool Pending(string home){var r=Load(home);return NativePending(home) || r!=null && r.pending;}
        internal static bool CheckRecovery(){
            string home=Home(false);
            var saved=Load(home);
            if(saved!=null && saved.pending)return true;
            if(!Directory.Exists(home) || !Directory.Exists(Path.Combine(home,"backups_state","provider-sync")))return false;
            var status=NativeHistory.Run(home,"openai","status",null,CancellationToken.None);
            pendingHome=status.pending?home:null;
            return status.pending;
        }
        internal static object View(NativeHistoryReport report){
            try{
                string home=Home(false);
                var saved=Load(home);
                string mode=new Provider(home).State();
                bool pending=NativePending(home) || saved!=null && saved.pending;
                return new {mode,hasHome=true,report,firstUse=saved==null,pending,canRestore=pending || saved!=null || mode=="relay"};
            }catch{return new {mode="external",pending=true,canRestore=true,firstUse=false};}
        }
        internal static NativeHistoryReport Apply(bool relay,bool restore,Action guard,SwitchOperation operation,CancellationToken cancel,bool replaceRoute=false,ImageLaunch images=null){
            if(operation==null)operation=new SwitchOperation();
            operation.Report("preflight","正在检查通道、文件占用和可用空间");
            guard();
            cancel.ThrowIfCancellationRequested();
            var home=Home(true);
            var cfg=new Provider(home);
            var saved=Load(home);
            if((NativePending(home) || saved!=null && saved.pending) && !restore)throw new Notice("上次切换中断，请在「对话与项目」里先还原设置。");
            if(!String.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CODEX_SQLITE_HOME")) &&
               !String.Equals(HistorySources.Normalize(Environment.GetEnvironmentVariable("CODEX_SQLITE_HOME")),home,StringComparison.OrdinalIgnoreCase))
                throw new Notice("当前索引保存在其他目录，已暂停切换以免遗漏记录。");
            if(restore)relay=false;
            var target=relay?Provider.SharedId:"openai";
            operation.Plan=SwitchPreflight.Inspect(home,target,operation.Importing,cancel,operation.Profiles);
            operation.Space=operation.Plan.Description;
            operation.Report("preflight","正在核对恢复日志和原配置");
            var before=cfg.Read();
            // A failed launch may have rolled back to an arbitrary external
            // config. Recovery may normalize only the exact pre-launch bytes.
            bool recovering=restore && saved!=null && saved.pending && saved.replacing && saved.before==IO.Hash(before);
            bool rebuild=replaceRoute && !restore;
            var channel=VideoRegistration.Plain(ImageRegistration.Plain(home,before));
            var raw=rebuild || recovering?null:IO.Utf8.GetString(channel);
            var plain=rebuild || recovering?Provider.LaunchBase(channel):Provider.SharedPlain(raw);
            var initial=saved??new Record{config=plain,existed=File.Exists(cfg.FileName),homeKey=Key(home)};
            if(restore && raw!=null && saved!=null && (raw==saved.config || raw==Provider.EnableShared(saved.config)))
                plain=saved.config;
            string desired=relay?Provider.EnableShared(plain):plain;
            if(relay && images!=null)desired=images.Prepare(home,desired);
            string imageExe=relay && images!=null?images.Executable:null;
            var next=IO.Utf8.GetBytes(desired);
            var status=NativeHistory.Run(home,target,"status",operation,cancel);
            if(status.pending){
                pendingHome=home;
                if(!restore)throw new Notice("有待恢复的同步任务，请在「对话与项目」还原设置。");
                operation.Plan.Recheck(home,target,cancel);
                guard();
                operation.BeginWrite(cancel);
                operation.StartedWrite=true;
                operation.Report("recover","正在检查上次未完成的变更");
                NativeHistory.Run(home,target,"recover",operation,CancellationToken.None,()=>{
                    guard();
                    if(!before.SequenceEqual(cfg.Read()))throw new Notice("恢复期间配置发生变化，已停止操作。");
                });
                // Successful compensation legitimately changed the snapshot.
                operation.Plan=SwitchPreflight.Inspect(home,target,false,cancel);
                operation.Space=operation.Plan.Description;
            }
            guard();
            cancel.ThrowIfCancellationRequested();
            if(!before.SequenceEqual(cfg.Read()))throw new Notice("Codex 配置已变化，请重新切换。");
            operation.Report("backup","正在备份并核对原通道配置");
            if((rebuild || channel!=before || imageExe!=null || (images!=null && images.Video.Prepared)) && before.Length>0 && !before.SequenceEqual(next))Archive(home,before);
            if(relay)Provider.InstallHelper();
            operation.Plan.Recheck(home,target,cancel);
            guard();
            operation.BeginWrite(cancel);
            operation.Report("backup","正在保存切换记录和通道配置");
            initial.pending=true;
            initial.replacing=rebuild || recovering;
            initial.before=IO.Hash(before);
            initial.target=IO.Hash(next);
            Save(home,initial);
            operation.StartedWrite=true;
            bool written=false,synced=false;
            try{
                VideoLaunch.Begin(relay && images!=null?images.Video:null);
                ImageRegistration.Begin(home,imageExe);
                if(rebuild || !before.SequenceEqual(next) || !File.Exists(cfg.FileName))IO.Write(cfg.FileName,next,before);
                written=true;
                guard();
                if(cfg.State()!=(relay?"relay":"direct"))throw new Notice("无法验证当前通道，请检查配置。");
                Action check=()=>{
                    guard();
                    if(home!=HistorySources.SharedHome() || !next.SequenceEqual(cfg.Read()))
                        throw new Notice("切换时目录或配置发生变化，请核对通道。");
                };
                var result=NativeHistory.Run(home,target,"sync",operation,CancellationToken.None,check);
                synced=true;
                operation.Report("verify","正在核对最终通道和恢复状态");
                check();
                ImageRegistration.Complete(home,imageExe);
                if(imageExe!=null)images.Published(home);
                if(restore){
                    if(!initial.existed && next.Length==0 && cfg.Read().Length==0)File.Delete(cfg.FileName);
                    File.Delete(FileFor(home));
                }else{
                    initial.pending=false;
                    Save(home,initial);
                }
                pendingHome=null;
                operation.Applied=true;
                operation.SafePoint();
                return result;
            }catch(Exception error){
                // Leave the pending marker until recovery has verified the
                // index. Avoid undoing edits by Codex or another program.
                operation.Report("recover","正在保留恢复记录并核对通道配置");
                if(!synced && written && !before.SequenceEqual(next) && next.SequenceEqual(cfg.Read())){
                    // A failed process check is a stop signal for rollback too.
                    if(!(error is OperationCanceledException))guard();
                    IO.Write(cfg.FileName,before,next);
                }
                throw;
            }
        }
    }
}
