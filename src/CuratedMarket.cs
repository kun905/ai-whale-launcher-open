// SPDX-License-Identifier: AGPL-3.0-only
// Port of plugin_marketplace.rs at BigPizzaV3/CodexPlusPlus 52538d9.
// Copyright (c) 2026 BigPizzaV3 and CodexPlusPlus contributors.
// AI Whale 2026-12-19: use an immutable openai/plugins snapshot, validate
// both catalogs and the CLI result, retain the prior directory. See NOTICE.md.
// AI Whale M6.2: distinguish local roots, validate manifest paths and roll back failed swaps.
using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using System.Linq;
using System.Text.RegularExpressions;

namespace AIWhale {
    internal static partial class CuratedMarket {
        internal const string Revision="9eb71b6f05d57134d5f7ec35875f9e6bf0338eb4";
        internal const string Digest="830c45a0e789fc3e3235d9b73bf9a90d9a10b69cec8a9e40fdb24ead2b2f66cf";
        internal const string Address="https://codeload.github.com/openai/plugins/zip/"+Revision;
        const int DownloadLimit=128*1024*1024;
        const string Official="openai-curated", Api="openai-api-curated";
        // CLI paths can use either slash and the extended Win32 drive prefix.
        // Validate *before* resolving paths so UNC, parent hops and aliases
        // cannot be folded into a trusted directory.
        static string LocalRoot(string value){
            if(String.IsNullOrWhiteSpace(value) || value.Length>4096 || value!=value.Trim())return null;
            string raw=value.Replace('/','\\');
            if(raw.StartsWith(@"\\?\",StringComparison.Ordinal))raw=raw.Substring(4);
            if(!Regex.IsMatch(raw,@"\A[A-Za-z]:\\") ||
                raw.Substring(3).TrimEnd('\\').Split('\\').Any(x=>!Segment(x)))return null;
            try{
                var type=new DriveInfo(raw.Substring(0,3)).DriveType;
                if(type!=DriveType.Fixed && type!=DriveType.Removable)return null;
                return Path.GetFullPath(raw.TrimEnd('\\'));
            }catch(Exception){return null;}
        }
        static string Location(string home){return Path.Combine(home,".tmp","plugins");}
        internal static bool ReservedName(string name){
            return String.Equals(name,Official,StringComparison.OrdinalIgnoreCase) ||
                String.Equals(name,Api,StringComparison.OrdinalIgnoreCase);
        }
        internal static bool GitTarget(string home,string name,string root){
            try{
                if(!Segment(name) || ReservedName(name))return false;
                string tmp=Path.Combine(home,".tmp"),markets=Path.Combine(tmp,"marketplaces");
                string target=Path.Combine(markets,name);
                if(root!=null && !String.Equals(LocalRoot(root),target,StringComparison.OrdinalIgnoreCase))return false;
                if(!String.Equals(LocalRoot(home),home,StringComparison.OrdinalIgnoreCase) || !RealDirectory(home))return false;
                Provider.CheckDirectory(home);
                if(DirectoryPresent(tmp) && DirectoryPresent(markets))DirectoryPresent(target);
                return true;
            }catch(Exception){return false;}
        }
        internal static bool OwnEntry(string home,MarketEntry entry){
            if(entry==null || (entry.name!=Official && entry.name!=Api))return false;
            var root=LocalRoot(entry.root);
            return root!=null && String.Equals(root,Location(home),StringComparison.OrdinalIgnoreCase);
        }
        static bool DirectoryPresent(string path){
            try{
                var attr=File.GetAttributes(Packages.Extended(path));
                if((attr&FileAttributes.ReparsePoint)!=0)throw new Notice("插件目录包含链接，请先检查本机目录。");
                if((attr&FileAttributes.Directory)==0)throw new Notice("插件目录被同名文件占用，请先检查本机目录。");
                return true;
            }catch(FileNotFoundException){return false;}catch(DirectoryNotFoundException){return false;}
        }
        static bool RealDirectory(string path){
            if(path==null)return false;
            var chain=new Stack<string>();
            for(var dir=new DirectoryInfo(path);dir!=null;dir=dir.Parent)chain.Push(dir.FullName);
            foreach(var dir in chain)if(!DirectoryPresent(dir))return false;
            return true;
        }
        static void CheckRoot(string home){
            if(!String.Equals(home,LocalRoot(home),StringComparison.OrdinalIgnoreCase) || !RealDirectory(home))
                throw new Notice("请检查本机 Codex 目录。");
            Provider.CheckDirectory(home);
            if(DirectoryPresent(Path.Combine(home,".tmp")))DirectoryPresent(Location(home));
        }
        internal static bool HasManifest(string root){
            try{
                var folder=LocalRoot(root);
                if(!RealDirectory(folder))return false;
                foreach(var relative in new[]{@".agents\plugins",@".claude-plugin"}){
                    string dir=Path.Combine(folder,relative);
                    if(!RealDirectory(dir))continue;
                    var file=Path.Combine(dir,"marketplace.json");
                    HistoryFile.ValidatePath(file,folder);
                    if(File.Exists(file))return true;
                }
            }catch(Exception){}
            return false;
        }
        static JObject Manifest(string root,string path){
            using(var file=HistoryFile.Open(path,false,root)){
                if(file.Length>1024*1024)throw Invalid();
                string json=IO.Utf8.GetString(Net.Read(file,1024*1024)).TrimStart('\uFEFF');
                return ProjectSource.Parse(json) as JObject;
            }
        }
        static string Field(JObject obj,string key){
            var token=obj==null?null:obj[key];
            return token!=null && token.Type==JTokenType.String?(string)token:null;
        }
        static bool HasCatalog(string root,string file,string key){
            var manifest=Manifest(root,Path.Combine(root,".agents","plugins",file));
            if(Field(manifest,"name")!=key)return false;
            var entries=manifest["plugins"] as JArray;
            if(entries==null || entries.Count==0 || entries.Count>4096)return false;
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int local=0;
            foreach(var item in entries){
                var entry=item as JObject;
                string name=Field(entry,"name");
                if(!Regex.IsMatch(name??"", @"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,119}\z") ||
                    !Segment(name) || !seen.Add(name))return false;
                var source=entry["source"] as JObject;
                string kind=Field(source,"source");
                // Remote references are metadata only. Never follow or install them.
                if(kind=="url" || kind=="git-subdir"){
                    Uri uri;
                    if(!Uri.TryCreate(Field(source,"url"),UriKind.Absolute,out uri) || uri.Scheme!="https" ||
                       uri.UserInfo!="" || uri.Host=="")return false;
                    if(kind=="git-subdir" && (Field(source,"path")??"").Split('/').Any(x=>!Segment(x)))return false;
                    continue;
                }
                if(kind!="local" || Field(source,"path")!="./plugins/"+name)return false;
                string path=Path.Combine(root,"plugins",name,".codex-plugin","plugin.json");
                if(Field(Manifest(root,path),"name")!=name)return false;
                local++;
            }
            return local>0;
        }
        internal static bool Valid(string root){
            try{
                return String.Equals(LocalRoot(root),root,StringComparison.OrdinalIgnoreCase) && RealDirectory(root) &&
                    HasCatalog(root,"marketplace.json",Official) && HasCatalog(root,"api_marketplace.json",Api);
            }catch(Exception){return false;}
        }
        internal static Market Inspect(string home,MarketEntry[] active){
            var status=new Market{name="Codex 官方市场",curated=true,repair=true};
            try{CheckRoot(home);}
            catch(Exception){status.repair=false;status.status="请检查目录或权限";return status;}
            if(active.Any(e=>e!=null && ReservedName(e.name) && !OwnEntry(home,e))){
                status.repair=false;status.status="同名来源路径不符";return status;
            }
            string path=Location(home);
            bool registered=active.Any(e=>OwnEntry(home,e));
            if(!Directory.Exists(path))status.status="未初始化";
            else if(!Valid(path))status.status="清单不完整";
            else{status.ok=registered;status.status=registered?"已识别":"未被识别";}
            return status;
        }
        static Notice Invalid(){return new Notice("官方插件目录校验失败，未替换现有文件。");}
        internal static string CurrentDirectoryId(string home){
            CheckRoot(home);
            return DirectoryPresent(Location(home))?Identity(Location(home)):null;
        }
        internal static bool Install(string home,byte[] bytes,Func<bool> check,Action<string> progress,Action beforeCommit=null){
            Verify(bytes);
            CheckRoot(home);
            string parent=Path.Combine(home,".tmp");
            Directory.CreateDirectory(parent);
            CheckRoot(home);
            string id=Guid.NewGuid().ToString("N");
            string stage=Path.Combine(parent,"whale-new-"+id);
            string backup=Path.Combine(parent,"whale-before-"+id);
            string original=CurrentDirectoryId(home);
            var created=new List<CreatedPath>();
            bool staged=false;
            try{
                progress("正在校验并解压官方插件目录…");
                CheckRoot(home);
                Extract(bytes,stage,created);
                staged=true;
                progress("正在用 Codex 确认市场…");
                if(beforeCommit!=null)beforeCommit();
                return Commit(home,stage,backup,check,original,created[0].Id);
            }catch(Notice){throw;}
            catch(Exception){throw new Notice("无法解压官方插件目录，请检查下载、磁盘空间和目录权限。");}
            finally{
                // Only remove files created during extraction. Once a directory
                // could have been visible to Codex, keep it for inspection.
                if(!staged)CleanStage(home,stage,created);
            }
        }
        static bool Commit(string home,string stage,string backup,Func<bool> check,string original,string replacement){
            string destination=Location(home);
            bool saved=false,placed=false;
            try{
                if(CurrentDirectoryId(home)!=original || DirectoryPresent(backup) ||
                    !Valid(stage) || Identity(stage)!=replacement)throw Invalid();
                if(original!=null){
                    Directory.Move(destination,backup);
                    saved=true;
                    if(Identity(backup)!=original)throw Invalid();
                }
                Directory.Move(stage,destination);
                placed=true;
                if(CurrentDirectoryId(home)!=replacement || !check() || CurrentDirectoryId(home)!=replacement ||
                    !Valid(destination) || (saved && Identity(backup)!=original))
                    throw new Notice("当前 Codex 未能识别官方市场，请检查版本和目录权限。");
                return saved;
            }catch(Exception e){
                try{
                    if(placed){
                        string current=CurrentDirectoryId(home);
                        if(current!=null){
                            if(current!=replacement)throw Invalid();
                            Directory.Move(destination,stage);
                        }
                    }
                    if(saved){
                        CheckRoot(home);
                        if(Identity(backup)!=original || DirectoryPresent(destination))throw Invalid();
                        Directory.Move(backup,destination);
                        if(CurrentDirectoryId(home)!=original)throw Invalid();
                    }
                }catch{
                    throw new Notice(saved?
                        "未能自动还原市场。请退出 Codex，保留 .tmp 下的 plugins 和 "+Path.GetFileName(backup)+"，先检查目录占用。":
                        "未能撤回新目录。请退出 Codex，保留 .tmp 下的 plugins 并检查目录占用。");
                }
                if(saved)throw new Notice("市场切换或验证失败，已还原原目录。请检查 Codex 版本、目录权限和文件占用。");
                if(e is Notice)throw;
                throw new Notice("未能写入官方市场，请检查权限并退出正在使用它的 Codex。");
            }
        }
    }
}
