// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using Tomlyn.Model;

namespace AIWhale {
    internal static partial class Suite {
        static void ImageMcpConfigChecks(){
            string old=Path.Combine(IO.Root,"生图 助手","v1","WhaleImageMcp.exe");
            string next=Path.Combine(IO.Root,"生图 助手","v2","WhaleImageMcp.exe");
            const string other="[mcp_servers.reader]\ncommand='viewer'\nargs=['images']\n# imagegen is optional\n";
            foreach(var text in new[]{"","model='gpt-5'","\uFEFF# 说明\r\n[mcp_servers]\r\n",other,
                    "mcp_servers.'x.y'.command='other'\n",Provider.EnableShared(other)}){
                string plan=ImageMcpConfig.Plan(text,old);
                var item=Provider.Table(Provider.Table(Provider.Parse(plan),"mcp_servers"),ImageMcpConfig.Name);
                var args=(TomlArray)item["args"];
                Test(plan.StartsWith(text,StringComparison.Ordinal) && item.Count==2 &&
                    Provider.Value(item,"command")==old && args.Count==1 && (string)args[0]=="stdio" &&
                    ImageMcpConfig.Plan(plan,old)==plan && ImageMcpConfig.Remove(plan,old)==text,
                    "verified image MCP plan preserves and restores "+text.Length+" original characters");
            }
            string suffix="\n# 后加的用户设置\n[projects.'C:\\spaces here']\ntrust_level='trusted'\n";
            string first=ImageMcpConfig.Plan(other,old);
            string updated=ImageMcpConfig.Plan(first+suffix,next,old);
            Test(updated==ImageMcpConfig.Plan(other,next)+suffix && ImageMcpConfig.Remove(updated,next)==other+suffix &&
                ImageMcpConfig.Remove(other+suffix,next)==other+suffix,"upgrade only the owned image MCP block in place");
            Test(Denied(()=>ImageMcpConfig.Plan(first,next)) && Denied(()=>ImageMcpConfig.Remove(first,next)),
                "do not infer previous helper authority from TOML");
            var shared=Provider.EnableShared(first);
            Test(Provider.SharedPlain(shared)==first && Provider.SharedPlain(ImageMcpConfig.Remove(shared,old))==other,
                "shared route and image registration are independently reversible");

            const string foreign="[mcp_servers.ai_whale_image]\ncommand='other'\n";
            foreach(var text in new[]{foreign,"mcp_servers.'ai_whale_image'.url='https://example.invalid'",
                    "[mcp_servers.\"AI-WHALE-IMAGE\"]\nenabled=false",
                    "mcp_servers={ai_whale_image={command='other'}}","mcp_servers='not a table'","[broken",
                    "[mcp_servers.alias]\ncommand='D:\\older\\whaleimagemcp.EXE'",
                    "[mcp_servers.alias]\ncommand='D:/older/WhaleImageMcp'",
                    "[mcp_servers.alias]\ncommand='wrapper'\nargs=['WhaleImageMcp.exe','stdio']",
                    "[mcp_servers.imagegen]\ncommand='abc'", "[mcp_servers.creator]\nenabled_tools=['generate_image']",
                    "[mcp_servers.creator.tools.edit_image]\napproval_mode='prompt'"}){
                Test(Denied(()=>ImageMcpConfig.Plan(text,old)),"image MCP conflict rejected without rewriting user TOML");
            }
            Test(ImageMcpConfig.Remove(foreign,old)==foreign,"never remove an unmarked image MCP");
            string conflict="[mcp_servers.imagegen]\ncommand='other'\n";
            Test(Denied(()=>ImageMcpConfig.Plan(first+conflict,old)) &&
                ImageMcpConfig.Remove(first+conflict,old)==other+conflict,"allow safe removal after a competing MCP appears");
            string inactive=conflict+"enabled=false\n";
            Test(ImageMcpConfig.Remove(ImageMcpConfig.Plan(inactive,old),old)==inactive,"disabled external tool stays disabled");
            string block=ImageMcpConfig.Plan("",old);
            const string end="# <<< AI Whale launcher / image MCP v1";
            string adjacent="model='demo'"+block+other;
            Test(ImageMcpConfig.Remove(adjacent,old)=="model='demo'\n"+other,
                "preserve a separator when a previously final registration gains an adjacent table");
            Test(ImageMcpConfig.Remove(other+end+"\n",old)==other &&
                Denied(()=>ImageMcpConfig.Remove("notes='''\n"+end+"\n'''",old)),
                "Codex CLI removal leaves a harmless closing comment, never edit a multiline literal");
            foreach(var altered in new[]{first.Replace("stdio","custom"),first.Replace("v1\\","fake\\"),
                    first+"enabled = false\n",first+"[mcp_servers.ai_whale_image.env]\nFOO='bar'\n",
                    first.Replace("[\"stdio\"]","[\"stdio\"] # user note"),
                    first.Replace("# <<<","# unexpected"),first+"\n# >>> AI Whale launcher / image MCP v1",
                    "notes='''"+block+"'''", "notes='''"+block+"'''\n[mcp_servers.ai_whale_image]\ncommand='"+
                        old+"'\nargs=['stdio']"}){
                Test(Denied(()=>ImageMcpConfig.Plan(altered,old)) && Denied(()=>ImageMcpConfig.Remove(altered,old)),
                    "damaged or forged image MCP marks fail closed");
            }
            Test(new[]{@"WhaleImageMcp.exe",@"C:WhaleImageMcp.exe",@"\\host\folder\WhaleImageMcp.exe",
                       @"C:\folder\..\WhaleImageMcp.exe",@"C:\file.exe","C:\\path\n\\WhaleImageMcp.exe"}
                .All(path=>Denied(()=>ImageMcpConfig.Plan("",path))),"only canonical local image helper paths accepted");
        }
    }
}
