// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace AIWhale {
    internal static partial class Suite {
        static void ImageMcpChecks(){
            // The Suite process has already replaced IO.Root with its own temporary directory.
            string root=IO.Data("ImageMcp");
            string home=IO.Data("empty-mcp-home");
            string original="# keep me\r\n[mcp_servers.reader]\r\ncommand=\"reader\"";
            Test(Denied(()=>ImageMcp.Prepare(home,"[mcp_servers.ai_whale_image]\ncommand='elsewhere'")) &&
                 !Directory.Exists(root),"image registration conflict before any installation");
            string personal=IO.Data("personal-mcp-home");
            string skill=Path.Combine(personal,"skills","aigcwhale-imagegen","SKILL.md");
            Directory.CreateDirectory(Path.GetDirectoryName(skill));
            File.WriteAllText(skill,"personal fixture");
            using(File.Open(skill,FileMode.Open,FileAccess.Read,FileShare.None)){
                Test(Denied(()=>ImageMcp.Prepare(personal,original)) && !Directory.Exists(root),
                    "known personal skill prevents automatic registration without reading its contents");
            }
            Test(File.ReadAllText(skill)=="personal fixture","preserve personal image skill");
            var bytes=Embedded.Read("imageMcp");
            string digest=IO.Hash(bytes);
            string file=Path.Combine(root,"v"+ImageMcp.Version+"-"+digest,"WhaleImageMcp.exe");
            string[] paths=new string[6];
            Parallel.For(0,paths.Length,i=>{
                using(var first=ImageMcp.Prepare(home,original)){paths[i]=first.Executable;}
            });
            Test(paths.All(x=>x==file) && Directory.GetFiles(root,"*",SearchOption.AllDirectories).Length==1 &&
                 IO.HashFile(file)==digest,"concurrent image helper installations publish a single verified copy");
            string config;
            using(var ready=ImageMcp.Prepare(home,original)){
                config=ready.Configuration;
                bool protectedFile=false;
                try{using(File.OpenWrite(file)){}}
                catch(IOException){protectedFile=true;}
                Test(protectedFile && ImageMcpConfig.Remove(config,file)==original,"image helper held read-only at startup");
                var entry=Provider.Table(Provider.Table(Provider.Parse(config),"mcp_servers"),ImageMcpConfig.Name);
                var start=new ProcessStartInfo(Provider.Value(entry,"command"),"stdio"){
                    UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=IO.Root,
                    RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true
                };
                start.EnvironmentVariables.Clear();
                start.EnvironmentVariables["SystemRoot"]=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                start.EnvironmentVariables["CODEX_HOME"]=IO.Data("fake-home");
                using(var child=Process.Start(start)){
                    child.StandardInput.WriteLine(@"{""jsonrpc"":""2.0"",""id"":1,""method"":""initialize"",""params"":{""protocolVersion"":""2025-11-25"",""capabilities"":{},""clientInfo"":{""name"":""test"",""version"":""1""}}}");
                    child.StandardInput.Close();
                    if(!child.WaitForExit(6000)){child.Kill();throw new Exception("MCP pipe failed to close");}
                    var hello=JObject.Parse(child.StandardOutput.ReadToEnd())["result"]["serverInfo"];
                    Test(child.ExitCode==0 && child.StandardError.ReadToEnd()=="" &&
                        (string)hello["name"]==ImageMcpConfig.Name && (string)hello["version"]==ImageMcp.Version,
                        "embedded image helper negotiates the installed protocol over stdio");
                }
            }
            using(var next=ImageMcp.Prepare(personal,config,personalSkillReviewed:true)){
                Test(next.Configuration==config && next.Executable==file,"recheck hash and reuse image helper");
            }
            string alias=IO.Data("image-duplicate.exe");
            Test(PreflightHardLink(alias,file,IntPtr.Zero) && Denied(()=>ImageMcp.Prepare(home,config)),
                "reject linked image executable even if bytes match");
            File.Delete(alias);
            byte[] changed=(byte[])bytes.Clone();
            changed[changed.Length-1]^=1;
            File.WriteAllBytes(file,changed);
            Test(Denied(()=>ImageMcp.Prepare(home,config)) && IO.HashFile(file)==IO.Hash(changed),
                "image helper fails closed on same-length tampering without overwriting");
            File.Delete(file);
            using(var restored=ImageMcp.Prepare(home,config)){
                Test(IO.HashFile(restored.Executable)==digest && restored.Configuration==config,
                    "missing helper restored from the embedded version");
                string gate=IO.Data("image-access.dpapi");
                Test(!File.Exists(gate) && !File.Exists(IO.SessionFile),"preparation alone does not authorize images");
                string session="awdev_"+new string('e',64);
                IO.SaveSession(session);
                try{
                    Test(Denied(()=>restored.Bind(5,14,session,"unlisted")) &&
                        Denied(()=>restored.Bind(5,14,"other",null)) && !File.Exists(gate),
                        "local opt-in rejects unknown model and stale session");
                    foreach(long group in new long[]{-1,0,3,6,25})
                        Test(Denied(()=>restored.Bind(5,group,session,"gpt-image-2")) && !File.Exists(gate),
                            "image opt-in rejects invalid or chat group "+group);
                    restored.Bind(5,14,session,"gpt-image-2");
                    string clear=IO.Utf8.GetString(IO.Unprotect(gate));
                    var grant=JObject.Parse(clear);
                    Test(!clear.Contains(session) && (string)grant["provider"]=="sub2api" &&
                        (int)grant["version"]==2 && (long)grant["group_id"]==14 &&
                        (long)grant["device_id"]==5 && (string)grant["model"]=="gpt-image-2" &&
                        (string)grant["session_sha256"]==IO.Hash(IO.Utf8.GetBytes(session)) &&
                        (string)grant["helper_sha256"]==digest,
                        "encrypted local opt-in binds the exact helper, device, image group and session fingerprint");
                    restored.Bind(5,14,session,null);
                    var nextGrant=JObject.Parse(IO.Utf8.GetString(IO.Unprotect(gate)));
                    Test((string)nextGrant["activation"]!=(string)grant["activation"],
                        "reactivation cannot authorize an old MCP process");
                    ImageMcp.Disarm();
                    Test(IO.Utf8.GetString(IO.Unprotect(gate))=="{}" && IO.ReadSession()==session,
                        "disarming the image helper preserves chat");
                }finally{File.Delete(gate);File.Delete(IO.SessionFile);}
            }
        }
    }
}
