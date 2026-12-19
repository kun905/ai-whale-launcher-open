// SPDX-License-Identifier: AGPL-3.0-only
// Port of plugin_marketplace.rs at BigPizzaV3/CodexPlusPlus 52538d9.
// Copyright (c) 2026 BigPizzaV3 and CodexPlusPlus contributors.
// AI Whale 2026-12-19: use an immutable openai/plugins snapshot, validate
// both catalogs and the CLI result, retain the prior directory. See NOTICE.md.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace AIWhale {
    internal static class CuratedMarket {
        internal const string Revision="9eb71b6f05d57134d5f7ec35875f9e6bf0338eb4";
        internal const string Digest="830c45a0e789fc3e3235d9b73bf9a90d9a10b69cec8a9e40fdb24ead2b2f66cf";
        internal const string Address="https://codeload.github.com/openai/plugins/zip/"+Revision;
        const int DownloadLimit=128*1024*1024;
        const string Official="openai-curated", Api="openai-api-curated";
        sealed class Catalog {
            public string name {get;set;}
            public Plugin[] plugins {get;set;}
        }
        sealed class Plugin {
            public string name {get;set;}
            public Source source {get;set;}
        }
        sealed class PluginDescriptor {
            public string name {get;set;}
        }
        sealed class Source {
            public string source {get;set;}
            public string path {get;set;}
        }
        static string Location(string home){return Path.Combine(home,".tmp","plugins");}
        static bool SamePath(string value,string expected){
            if(String.IsNullOrWhiteSpace(value) || !Path.IsPathRooted(value))return false;
            try{return String.Equals(Path.GetFullPath(value).TrimEnd('\\'),Path.GetFullPath(expected).TrimEnd('\\'),StringComparison.OrdinalIgnoreCase);}
            catch{return false;}
        }
        internal static bool OwnEntry(string home,MarketEntry entry){
            return entry!=null && (entry.name==Official || entry.name==Api) && SamePath(entry.root,Location(home));
        }
        static void CheckPath(string file){
            try{
                if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)
                    throw new Notice("插件目录中包含链接，已停止修复。");
            }catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
        }
        static void CheckRoot(string home){
            Provider.CheckDirectory(home);
            CheckPath(Path.Combine(home,".tmp"));
            CheckPath(Location(home));
            if(File.Exists(Location(home)))throw new Notice("插件目录被同名文件占用，已停止修复。");
        }
        static bool HasCatalog(string root,string file,string key){
            string folder=Path.Combine(root,".agents","plugins");
            CheckPath(Path.Combine(root,".agents"));CheckPath(folder);
            string path=Path.Combine(folder,file);
            CheckPath(path);
            if(!File.Exists(path) || new FileInfo(path).Length>1024*1024)return false;
            var manifest=IO.Parse<Catalog>(File.ReadAllText(path,IO.Utf8));
            if(manifest==null || manifest.name!=key || manifest.plugins==null ||
                manifest.plugins.Length==0 || manifest.plugins.Length>4096)return false;
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string plugins=Path.Combine(root,"plugins");
            CheckPath(plugins);
            if(!Directory.Exists(plugins))return false;
            int local=0;
            foreach(var entry in manifest.plugins){
                if(entry==null || entry.source==null || !Regex.IsMatch(entry.name??"", @"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,119}\z") ||
                    !seen.Add(entry.name))return false;
                if(entry.source.source!="local")continue;
                if(entry.source.path!="./plugins/"+entry.name)return false;
                string dir=Path.Combine(plugins,entry.name);
                CheckPath(dir);CheckPath(Path.Combine(dir,".codex-plugin"));
                string desc=Path.Combine(dir,".codex-plugin","plugin.json");
                CheckPath(desc);
                if(!File.Exists(desc) || new FileInfo(desc).Length>1024*1024)return false;
                var plugin=IO.Parse<PluginDescriptor>(File.ReadAllText(desc,IO.Utf8));
                if(plugin==null || plugin.name!=entry.name)return false;
                local++;
            }
            return local>0;
        }
        internal static bool Valid(string root){
            try{
                CheckPath(root);
                return HasCatalog(root,"marketplace.json",Official) && HasCatalog(root,"api_marketplace.json",Api);
            }catch(Exception){return false;}
        }
        internal static Market Inspect(string home,MarketEntry[] active){
            var status=new Market{name="Codex 官方市场",curated=true,repair=true};
            try{CheckRoot(home);}
            catch(Exception){status.repair=false;status.status="请检查目录权限";return status;}
            string path=Location(home);
            bool registered=active.Any(e=>OwnEntry(home,e));
            if(!Directory.Exists(path))status.status="未初始化";
            else if(!Valid(path))status.status="清单不完整";
            else status.status=registered?"已识别":"未被识别";
            status.ok=registered && status.status=="已识别";
            return status;
        }
        internal static byte[] Download(){
            try {
                var request=Net.Request(Address,90000);
                request.Accept="application/zip";
                using(var resp=(HttpWebResponse)request.GetResponse()){
                    if(resp.StatusCode!=HttpStatusCode.OK || resp.ContentLength>DownloadLimit)
                        throw new Notice("官方插件目录下载异常，未修改本机文件。");
                    return Net.Read(resp.GetResponseStream(),DownloadLimit);
                }
            }catch(Notice){throw;}
            catch{throw new Notice("无法连接 GitHub 获取官方插件目录，请检查网络后重试。");}
        }
        // ZIP entries must remain under the expected GitHub archive root.
        internal static string Relative(string name){
            string prefix="plugins-"+Revision+"/";
            if(!name.StartsWith(prefix,StringComparison.Ordinal) || name.Length>1024 ||
                name.Contains("\\") || name.Contains("%"))throw Invalid();
            var tail=name.Substring(prefix.Length);
            if(tail=="")return "";
            if(tail.EndsWith("/",StringComparison.Ordinal))tail=tail.Substring(0,tail.Length-1);
            if(tail.Split('/').Any(x=>x=="" || x=="." || x==".." || x.Length>240 ||
                x.Equals(".git",StringComparison.OrdinalIgnoreCase) || x.EndsWith(".") || x.EndsWith(" ") ||
                x.IndexOfAny(Path.GetInvalidFileNameChars())!=-1 ||
                Regex.IsMatch(x,@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",RegexOptions.IgnoreCase)))throw Invalid();
            return tail.Replace('/','\\');
        }
        static Notice Invalid(){return new Notice("官方插件目录校验失败，未替换现有文件。");}
        static void Extract(byte[] bytes,string target){
            using(var input=new MemoryStream(bytes,false))
            using(var zip=new ZipArchive(input,ZipArchiveMode.Read)){
                if(zip.Entries.Count>30000)throw Invalid();
                var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                long total=0;
                foreach(var entry in zip.Entries){
                    string relative=Relative(entry.FullName);
                    if(relative=="")continue;
                    if((entry.ExternalAttributes>>28 & 15)==10 || (entry.ExternalAttributes & 0x400)!=0 ||
                        !seen.Add(relative) || entry.Length>32*1024*1024 || (total+=entry.Length)>300L*1024*1024)throw Invalid();
                    string path=Path.GetFullPath(Path.Combine(target,relative));
                    if(!path.StartsWith(target+"\\",StringComparison.OrdinalIgnoreCase))throw Invalid();
                    path=Packages.Extended(path);
                    if(entry.FullName.EndsWith("/",StringComparison.Ordinal)){Directory.CreateDirectory(path);continue;}
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using(var content=entry.Open())
                    using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                        content.CopyTo(file);
                        if(file.Length!=entry.Length)throw Invalid();
                    }
                }
            }
            if(!Valid(target))throw Invalid();
        }
        internal static bool Install(string home,byte[] bytes,Func<bool> check,Action<string> progress){
            if(bytes==null || bytes.Length>DownloadLimit || IO.Hash(bytes)!=Digest)throw Invalid();
            CheckRoot(home);
            string parent=Path.Combine(home,".tmp"),destination=Location(home);
            Directory.CreateDirectory(parent);
            string id=Guid.NewGuid().ToString("N");
            string stage=Path.Combine(parent,"whale-new-"+id);
            string backup=Path.Combine(parent,"whale-before-"+id);
            if(Directory.Exists(stage) || Directory.Exists(backup))throw Invalid();
            bool saved=false,placed=false,retain=false;
            try{
                progress("正在校验并解压官方插件目录…");
                Directory.CreateDirectory(stage);
                CheckPath(stage);
                Extract(bytes,stage);
                progress("正在用 Codex 确认市场…");
                CheckRoot(home);
                if(Directory.Exists(destination)){
                    Directory.Move(destination,backup);saved=true;
                }
                Directory.Move(stage,destination);placed=true;
                if(!check() || !Valid(destination))throw new Notice("当前 Codex 未能识别官方市场，请确认版本和工作区权限。");
                return saved;
            }catch(Exception e){
                try{
                    if(placed){
                        // The application may already have written to this tree.
                        // Keep it on disk if we cannot prove it is unchanged.
                        CheckRoot(home);
                        Directory.Move(destination,stage);
                        retain=true;
                    }
                    if(saved)Directory.Move(backup,destination);
                }catch{
                    throw new Notice("市场未能切换，备份仍在本账号的 .tmp 目录，请先关闭 Codex 再检查。");
                }
                if(e is Notice)throw;
                throw new Notice("未能写入官方市场，请确认磁盘空间、目录权限并退出正在使用它的 Codex。");
            }finally{
                if(!retain){
                    try{
                        CheckRoot(home);CheckPath(stage);
                        if(Directory.Exists(stage))Directory.Delete(Packages.Extended(stage),true);
                    }catch{}
                }
            }
        }
    }
}
