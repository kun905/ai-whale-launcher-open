// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using Tomlyn.Model;

namespace AIWhale {
    internal sealed partial class Provider {
        // Reuse the same deep TOML comparison as shared provider switching.
        internal static bool SameMcpSettings(TomlTable a,TomlTable b){return SameSettings(a,b);}
    }

    // Pure planner. The caller supplies paths from its verified installation
    // and previous trusted registration, never from the TOML being inspected.
    internal static class ImageMcpConfig {
        internal const string Name="ai_whale_image";
        const string FileName="WhaleImageMcp.exe";
        const string Start="# >>> AI Whale launcher / image MCP v1";
        const string End="# <<< AI Whale launcher / image MCP v1";
        internal static bool Marked(string text){return text.Contains(Start) || text.Contains(End);}

        static Notice Conflict(){
            return new Notice("生图 MCP 配置已被占用或修改。已保留原配置，本次不启用 AI Whale 生图。");
        }
        static void CheckPath(string path){
            try {
                if(!String.IsNullOrEmpty(path) && path.Length>3 && path[1]==':' && path[2]=='\\' &&
                   path.IndexOf(':',2)<0 && path.IndexOfAny(Path.GetInvalidPathChars())<0 &&
                   Path.GetFullPath(path)==path && Path.GetFileName(path)==FileName)return;
            }catch(ArgumentException){}catch(NotSupportedException){}catch(PathTooLongException){}
            throw new Notice("生图助手的本机路径无效。");
        }
        static string Block(string path,string nl){
            // Both surrounding line breaks belong to this addition, even
            // when the original file had no final newline.
            return nl+Start+nl+"[mcp_servers."+Name+"]"+nl+
                "command = \""+path.Replace("\\","\\\\")+"\""+nl+"args = [\"stdio\"]"+nl+End+nl;
        }

        static bool IsHelper(string command){
            if(command==null)return false;
            // A Windows command can resolve to the same program without .exe.
            string path=command.Trim().Trim('"').Replace('/','\\');
            return path.IndexOf(FileName,StringComparison.OrdinalIgnoreCase)>=0 ||
                String.Equals(path.Substring(path.LastIndexOf('\\')+1),Path.GetFileNameWithoutExtension(FileName),StringComparison.OrdinalIgnoreCase);
        }
        static bool ImageTool(string name){
            return name=="generate_image" || name=="edit_image" || name=="get_image_task";
        }
        static void RequireFree(TomlTable root){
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
        static void Verify(TomlTable full,TomlTable plain,string path){
            var servers=Provider.Table(full,"mcp_servers");
            var entry=Provider.Table(servers,Name);
            if(entry==null || entry.Count!=2 || Provider.Value(entry,"command")!=path ||
               !entry.ContainsKey("args"))throw Conflict();
            var args=entry["args"] as TomlArray;
            if(args==null || args.Count!=1 || !Object.Equals(args[0],"stdio"))throw Conflict();
            servers.Remove(Name);
            if(servers.Count==0 && !plain.ContainsKey("mcp_servers"))full.Remove("mcp_servers");
            if(!Provider.SameMcpSettings(full,plain))throw Conflict();
        }

        internal static string Plan(string text,string executable,string previousExecutable=null){
            CheckPath(executable);
            return Change(text,executable,previousExecutable??executable);
        }
        internal static string Remove(string text,string previousExecutable){
            return Change(text,null,previousExecutable);
        }
        static string Change(string text,string executable,string trustedPath){
            CheckPath(trustedPath);
            if(text==null)throw Conflict();
            var plain=Provider.Parse(text);
            int at=text.Length;
            string nl=text.Contains("\r\n")?"\r\n":"\n";
            if(text.Contains(Start) || text.Contains(End)){
                if(text.IndexOf(Start,StringComparison.Ordinal)!=text.LastIndexOf(Start,StringComparison.Ordinal) ||
                   text.IndexOf(End,StringComparison.Ordinal)!=text.LastIndexOf(End,StringComparison.Ordinal))throw Conflict();
                nl=text.Contains(Start+"\r\n")?"\r\n":"\n";
                string block=Block(trustedPath,nl);
                at=text.IndexOf(block,StringComparison.Ordinal);
                if(at<0)throw Conflict();
                text=text.Remove(at,block.Length);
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
