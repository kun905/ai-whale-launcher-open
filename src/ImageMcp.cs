// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace AIWhale {
    // Keep the verified executable open until the host has started Codex.
    // This class never writes config.toml or changes an account preference.
    internal sealed class ImageMcp : IDisposable {
        internal const string Version="0.3.0";
        internal const int GrantVersion=2;
        // Protocol versions may stay unchanged across launcher releases.
        // Cache only the digest, not the helper bytes, for status refreshes.
        static readonly Lazy<string> bundledHash=new Lazy<string>(()=>IO.Hash(Embedded.Read("imageMcp")));
        internal static string BundledHash {get{return bundledHash.Value;}}
        internal readonly string Executable,Configuration;
        readonly FileStream verified;
        byte[] activation;
        string activationId;
        internal static string Gate {get{return IO.Data("image-access.dpapi");}}

        ImageMcp(string exe,string config,FileStream guard) {
            Executable=exe;
            Configuration=config;
            verified=guard;
        }
        public void Dispose(){verified.Dispose();}

        // Only the launcher will publish an opt-in after verifying the server
        // response for this exact pairing. Signing in alone never calls this.
        internal void Bind(long deviceId,long groupId,string pairedSession,string model,byte[] expected=null){
            if(verified.SafeFileHandle.IsClosed || deviceId<=0 || groupId<=0 || Group.IsTier(groupId) ||
               pairedSession!=IO.ReadSession() ||
               (model!=null && !ImageAccount.Supports(model)))throw Unavailable();
            string target=Gate;
            HistoryFile.ValidatePath(target,IO.Root);
            var grant=new {
                version=GrantVersion,provider="sub2api",device_id=deviceId,group_id=groupId,
                session_sha256=IO.Hash(IO.Utf8.GetBytes(pairedSession)),
                activation=Guid.NewGuid().ToString("N"),
                helper_sha256=IO.HashFile(Executable),model=model
            };
            var encrypted=ProtectedData.Protect(IO.Utf8.GetBytes(IO.Serialize(grant)),null,DataProtectionScope.CurrentUser);
            IO.Write(target,encrypted,expected);
            activation=encrypted;
            activationId=grant.activation;
        }
        // READY must refer to the same grant this instance just wrote. A
        // different live helper can have the same device, model and version.
        internal bool Ready(string session){
            if(activation==null)return false;
            using(HistoryFile.Open(Gate,false,IO.Root))
                return File.ReadAllBytes(Gate).SequenceEqual(activation) && IO.ReadSession()==session &&
                    ImageRegistration.HostReady(activationId);
        }
        internal void AbortActivation(){
            // A delayed handoff failure must never revoke a newer activation.
            if(activation==null)return;
            Disarm(activation);
            activation=null;
        }
        internal static void Disarm(byte[] expected=null,bool initialize=false){
            string target=Gate;
            HistoryFile.ValidatePath(target,IO.Root);
            if(!File.Exists(target)){
                if(!initialize)return;
                expected=new byte[0];
            }
            IO.Write(target,ProtectedData.Protect(IO.Utf8.GetBytes("{}"),null,DataProtectionScope.CurrentUser),expected);
        }

        static Notice Unavailable(){
            return new Notice("无法验证本机生图助手，已停止启用生图。原配置和对话功能不受影响。");
        }

        // Publish only a complete file, never replace an existing executable.
        // Two launcher instances may prepare the same version concurrently.
        internal static void Install(string path,byte[] bytes) {
            var directory=UpdateTarget.DirectoryPath(Path.GetDirectoryName(path));
            Directory.CreateDirectory(directory);
            UpdateTarget.DirectoryPath(directory);
            if(File.Exists(path))return;
            string temp=Path.Combine(directory,".image-"+Guid.NewGuid().ToString("N")+".tmp");
            bool owned=false;
            try{
                using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    owned=true;
                    f.Write(bytes,0,bytes.Length);
                    f.Flush(true);
                }
                try{File.Move(temp,path);owned=false;}
                catch(IOException){if(!File.Exists(path))throw;}
            }finally{if(owned)File.Delete(temp);}
        }

        // Only check the known optional skill's presence. Never read its
        // contents, credentials, or the bundled .system image tools.
        internal static bool HasPersonalSkill(string home){
            string folder=UpdateTarget.DirectoryPath(Path.Combine(home,"skills","aigcwhale-imagegen"));
            try{
                File.GetAttributes(Path.Combine(folder,"SKILL.md"));
                return true;
            }catch(FileNotFoundException){return false;}
            catch(DirectoryNotFoundException){return false;}
        }

        // previousExecutable must come from the launcher's trusted local state.
        // Check for conflicts before installation. Only a deliberate provider
        // selection in the launcher may resolve a known personal skill conflict.
        internal static ImageMcp Prepare(string home,string text,string previousExecutable=null,bool personalSkillReviewed=false){
            string config,path,digest;
            byte[] bytes;
            try{
                if(!personalSkillReviewed && HasPersonalSkill(home))
                    throw new Notice("检测到已有的 AIGCWhale 生图 Skill。已保留原工具，请先确认使用哪条生图通道。");
                bytes=Embedded.Read("imageMcp");
                digest=IO.Hash(bytes);
                path=IO.Data(Path.Combine("ImageMcp","v"+Version+"-"+digest,"WhaleImageMcp.exe"));
                config=ImageMcpConfig.Plan(text,path,previousExecutable);
            }catch(UnauthorizedAccessException){throw Unavailable();}
            catch(IOException){throw Unavailable();}
            catch(InvalidDataException){throw Unavailable();}
            try{
                Install(path,bytes);
                // The same local-file guard as the history reader rejects
                // junctions, reparse points and files with multiple hard links.
                var guard=HistoryFile.Open(path,false,IO.Root);
                try{
                    using(var hash=SHA256.Create()){
                        if(guard.Length!=bytes.Length || IO.Hex(hash.ComputeHash(guard))!=digest)
                            throw Unavailable();
                    }
                    return new ImageMcp(path,config,guard);
                }catch{guard.Dispose();throw;}
            }catch(UnauthorizedAccessException){throw Unavailable();}
            catch(IOException){throw Unavailable();}
            catch(InvalidDataException){throw Unavailable();}
            catch(Notice){throw Unavailable();}
        }
    }
}
