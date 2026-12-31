// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Tomlyn.Model;

namespace AIWhale {
    internal sealed partial class Provider {
        // Reuse the same deep TOML comparison as shared provider switching.
        internal static bool SameMcpSettings(TomlTable a,TomlTable b){return SameSettings(a,b);}
    }

    // Only a verified installation supplies the path to publish. An old path
    // read from TOML can identify text to remove, never a program to launch.
    internal static class ImageMcpConfig {
        internal const string Name="ai_whale_image";
        internal const string ConflictMessage="无法确认旧生图配置。请检查 config.toml 中的 ai_whale_image，原设置已保留。";
        static readonly ManagedMcpConfig Image=new ManagedMcpConfig(false);
        internal static bool Marked(string text){return Image.Marked(text);}
        internal static string Plan(string text,string executable,string previousExecutable=null){return Image.Plan(text,executable,previousExecutable);}
        internal static string Remove(string text,string previousExecutable){return Image.Remove(text,previousExecutable);}
        internal static string RemoveManaged(string text,Func<string,bool> managed){return Image.RemoveManaged(text,managed);}
    }

    internal sealed class ManagedMcpConfig {
        internal static readonly ManagedMcpConfig Video=new ManagedMcpConfig(true);
        readonly string Name,FileName,Start,End;
        readonly bool video;
        readonly Regex Section,ClosingLine;
        internal ManagedMcpConfig(bool isVideo){
            video=isVideo;
            Name=video?"ai_whale_video":ImageMcpConfig.Name;
            FileName=video?"WhaleVideoMcp.exe":"WhaleImageMcp.exe";
            string label=video?"video":"image";
            Start="# >>> AI Whale launcher / "+label+" MCP v1";
            End="# <<< AI Whale launcher / "+label+" MCP v1";
            Section=new Regex(
            @"(?m)^[ \t]*"+Regex.Escape(Start)+@"[ \t]*\r?\n"+
            @"[ \t]*\[mcp_servers\."+Name+@"\][ \t]*\r?\n"+
            @"(?:[ \t]*(?:command|args"+(video?"|tool_timeout_sec":"")+@")[ \t]*=[ \t]*(?:[0-9.]+|""[^""\r\n]*""|'[^'\r\n]*'|\[[^#\r\n]*\])[ \t]*\r?\n){" + (video?"3":"2") + "}");
            ClosingLine=new Regex(@"(?m)^[ \t]*"+Regex.Escape(End)+@"[ \t]*(?:\r?\n|\z)");
        }
        internal bool Marked(string text){return text.Contains(Start) || text.Contains(End);}

        Notice Conflict(){
            if(video)return new Notice("视频 MCP 配置已被占用或修改。已保留原配置，本次不启用 AI Whale 视频。");
            return new Notice("生图 MCP 配置已被占用或修改。已保留原配置，本次不启用 AI Whale 生图。");
        }
        void CheckPath(string path){
            try {
                if(!String.IsNullOrEmpty(path) && path.Length>3 && path[1]==':' && path[2]=='\\' &&
                   path.IndexOf(':',2)<0 && path.IndexOfAny(Path.GetInvalidPathChars())<0 &&
                   Path.GetFullPath(path)==path && Path.GetFileName(path)==FileName)return;
            }catch(ArgumentException){}catch(NotSupportedException){}catch(PathTooLongException){}
            throw new Notice((video?"视频":"生图")+"助手的本机路径无效。");
        }
        string Block(string path,string nl){
            // Both surrounding line breaks belong to this addition, even
            // when the original file had no final newline.
            return nl+Start+nl+"[mcp_servers."+Name+"]"+nl+
                "command = \""+path.Replace("\\","\\\\")+"\""+nl+"args = [\"stdio\"]"+nl+
                (video?"tool_timeout_sec = 480"+nl:"")+End+nl;
        }

        bool IsHelper(string command){
            if(command==null)return false;
            // A Windows command can resolve to the same program without .exe.
            string path=command.Trim().Trim('"').Replace('/','\\');
            return path.IndexOf(FileName,StringComparison.OrdinalIgnoreCase)>=0 ||
                String.Equals(path.Substring(path.LastIndexOf('\\')+1),Path.GetFileNameWithoutExtension(FileName),StringComparison.OrdinalIgnoreCase);
        }
        bool ImageTool(string name){
            return name=="generate_image" || name=="edit_image" || name=="get_image_task";
        }
        void RequireFree(TomlTable root){
            if(!root.ContainsKey("mcp_servers"))return;
            var servers=Provider.Table(root,"mcp_servers");
            if(servers==null || servers.Kind==ObjectKind.InlineTable)throw Conflict();
            foreach(var item in servers){
                var server=item.Value as TomlTable;
                string name=item.Key.Trim().Replace('-','_').ToLowerInvariant();
                if(server==null || name==Name)throw Conflict();
                var args=server.ContainsKey("args")?server["args"] as TomlArray:null;
                if(IsHelper(Provider.Value(server,"command")) ||
                   (args!=null && args.OfType<string>().Any(IsHelper)))throw Conflict();

                if(video)continue;
                // Do not infer paid image capability from arbitrary URLs,
                // comments or unrelated image viewers. Check explicit signals.
                object enabled;
                if(server.TryGetValue("enabled",out enabled) && Object.Equals(enabled,false))continue;
                var tools=Provider.Table(server,"tools");
                var allow=server.ContainsKey("enabled_tools")?server["enabled_tools"] as TomlArray:null;
                if(name=="imagegen" || name=="image_gen" || name=="image_generation" || name=="aigcwhale_imagegen" ||
                   (tools!=null && tools.Keys.Any(ImageTool)) || (allow!=null && allow.OfType<string>().Any(ImageTool)))
                    throw new Notice("检测到其他生图工具。已保留原配置，请先确认只启用一条生图通道。");
            }
        }

        // An exact string match alone could refer to text in a multiline
        // literal. Verify the actual server and every unrelated parsed value.
        void Verify(TomlTable full,TomlTable plain,string path){
            var servers=Provider.Table(full,"mcp_servers");
            var entry=Provider.Table(servers,Name);
            if(entry==null || entry.Count!=(video?3:2) || Provider.Value(entry,"command")!=path ||
               !entry.ContainsKey("args"))throw Conflict();
            object timeout;
            if(video && (!entry.TryGetValue("tool_timeout_sec",out timeout) ||
               !(Object.Equals(timeout,210L) || Object.Equals(timeout,210.0) ||
                 Object.Equals(timeout,480L) || Object.Equals(timeout,480.0))))throw Conflict();
            var args=entry["args"] as TomlArray;
            if(args==null || args.Count!=1 || !Object.Equals(args[0],"stdio"))throw Conflict();
            servers.Remove(Name);
            if(servers.Count==0 && !plain.ContainsKey("mcp_servers"))full.Remove("mcp_servers");
            if(!Provider.SameMcpSettings(full,plain))throw Conflict();
        }

        internal string Plan(string text,string executable,string previousExecutable=null){
            CheckPath(executable);
            return Change(text,executable,previousExecutable??executable);
        }
        internal string Remove(string text,string previousExecutable){
            return Change(text,null,previousExecutable);
        }
        // Reinstall can leave config.toml behind without the encrypted owner.
        // No existence check, file read or process start uses this path.
        internal string RemoveManaged(string text,Func<string,bool> managed){
            if(managed==null)throw Conflict();
            return Change(text,null,null,managed);
        }

        // Codex can append unrelated tables before the closing comment.
        // Locate just the header and its managed settings. Verify() below checks
        // their parsed values and the entire document after removal.
        string Detach(string text){
            var section=Section.Match(text);
            var end=ClosingLine.Match(text);
            if(!section.Success || !end.Success || section.Index+section.Length>end.Index)throw Conflict();
            int at=section.Index;
            // Drop the launcher's separator only when the preceding line is
            // blank. Never join two user settings when Codex compacted it.
            if(at>0){
                int line=at-1;
                if(line>0 && text[line-1]=='\r')line--;
                if(line==0 || text[line-1]=='\n')at=line;
            }
            return text.Remove(end.Index,end.Length).Remove(at,section.Index+section.Length-at);
        }
        string Change(string text,string executable,string trustedPath,Func<string,bool> managed=null){
            if(managed==null)CheckPath(trustedPath);
            if(text==null)throw Conflict();
            var plain=Provider.Parse(text);
            int at=text.Length;
            string nl=text.Contains("\r\n")?"\r\n":"\n";
            if(Marked(text)){
                if(text.IndexOf(Start,StringComparison.Ordinal)!=text.LastIndexOf(Start,StringComparison.Ordinal) ||
                   text.IndexOf(End,StringComparison.Ordinal)!=text.LastIndexOf(End,StringComparison.Ordinal))throw Conflict();
                var servers=Provider.Table(plain,"mcp_servers");
                // "codex mcp remove" can leave just our closing comment. Only
                // drop a standalone comment with no change to any TOML value.
                if(executable==null && !text.Contains(Start) && (servers==null || !servers.ContainsKey(Name))){
                    var cleaned=ClosingLine.Replace(text,"",1);
                    if(Marked(cleaned) || !Provider.SameMcpSettings(plain,Provider.Parse(cleaned)))throw Conflict();
                    return cleaned;
                }
                if(managed!=null){
                    trustedPath=Provider.Value(Provider.Table(servers,Name),"command");
                    CheckPath(trustedPath);
                    if(!managed(trustedPath))throw Conflict();
                }
                nl=text.Contains(Start+"\r\n")?"\r\n":"\n";
                string block=Block(trustedPath,nl);
                at=text.IndexOf(block,StringComparison.Ordinal);
                if(video && at<0){
                    // Older owned blocks used a shorter timeout. Upgrade only
                    // known numeric spellings, preserving all unrelated TOML.
                    foreach(string value in new[]{"210","210.0","480.0"}){
                        string prior=block.Replace(nl+"tool_timeout_sec = 480"+nl,nl+"tool_timeout_sec = "+value+nl);
                        at=text.IndexOf(prior,StringComparison.Ordinal);
                        if(at>=0){block=prior;break;}
                    }
                }
                if(executable==null && (at<0 || at+block.Length<text.Length))text=Detach(text);
                else if(at>=0)text=text.Remove(at,block.Length);
                else throw Conflict();
                var original=Provider.Parse(text);
                Verify(plain,original,trustedPath);
                plain=original;
            }
            if(executable==null)return text;
            RequireFree(plain);
            string result=text.Insert(at,Block(executable,nl));
            Verify(Provider.Parse(result),plain,executable);
            return result;
        }
    }
}
