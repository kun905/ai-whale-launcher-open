// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace AIWhale {
    // This record is read afresh on every invocation, including a cold start of
    // Codex with the launcher closed. No process ID or localhost port is a grant.
    internal sealed class VideoGrant {
        public bool approved {get;set;}
        public string mode {get;set;}
        public string home {get;set;}
        public string installation {get;set;}
        public string session_sha256 {get;set;}
        public string helper_sha256 {get;set;}
        public string activation {get;set;}
        public string[] models {get;set;}
        public long device {get;set;}
        public long group {get;set;}
        internal static string Gate {get{return IO.Data("video-access.dpapi");}}
        internal static string Choice {get{return IO.Data("video-choice.dpapi");}}
        internal static string Executable(string hash){
            if(hash==null || !Regex.IsMatch(hash,@"\A[a-f0-9]{64}\z"))throw Inactive();
            return IO.Data(Path.Combine("VideoMcp","v1-"+hash,"WhaleVideoMcp.exe"));
        }
        internal static Notice Inactive(){
            return new Notice("VIDEO_NOT_CONNECTED · 请在 AI Whale 中核对当前设备的视频开关，并通过启动器重新打开 Codex。");
        }
        internal static VideoGrant Read(string file){
            VideoDownload.CheckPath(file);
            if(!File.Exists(file) || new FileInfo(file).Length>32768)throw Inactive();
            var g=IO.Parse<VideoGrant>(IO.Utf8.GetString(IO.Unprotect(file)));
            if(g==null || g.mode!=VideoPolicy.Mode || g.device<=0 || !VideoPolicy.GroupOK(g.group) ||
                String.IsNullOrEmpty(g.home) || String.IsNullOrEmpty(g.installation) || g.models==null || g.models.Length==0 ||
                !g.models.All(m=>VideoPolicy.Models.Contains(m)))throw Inactive();
            return g;
        }
        internal static byte[] Save(string file,VideoGrant grant,byte[] expected=null){
            VideoDownload.CheckPath(file);
            var bytes=IO.Utf8.GetBytes(grant==null?"{}":IO.Serialize(grant));
            var encrypted=ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser);
            IO.Write(file,encrypted,expected);
            return encrypted;
        }
        internal static void Disarm(byte[] expected=null,bool initialize=false){
            if(initialize || File.Exists(Gate))Save(Gate,null,expected);
        }
        internal void Verify(string session,string path){
            if(!approved || session_sha256!=VideoPolicy.Digest(session) || !VideoPolicy.RequestID(activation) ||
               !String.Equals(Executable(helper_sha256),path,StringComparison.OrdinalIgnoreCase))throw Inactive();
            VideoDownload.CheckPath(path);
            if(IO.HashFile(path)!=helper_sha256)throw Inactive();
        }
        internal static VideoGrant Connect(string executable,out string session){
            try{
                // An arbitrary copy or preview must never read the actual user session.
                if(!String.Equals(executable,Executable(IO.HashFile(executable)),StringComparison.OrdinalIgnoreCase))throw Inactive();
                var g=Read(Gate);
                VideoDownload.CheckPath(IO.SessionFile);
                session=IO.ReadSession();
                g.Verify(session,executable);
                return g;
            }catch{throw Inactive();}
        }
        internal void Recheck(string path,string session){
            string fresh;
            var current=Connect(path,out fresh);
            if(current.activation!=activation || fresh!=session || current.device!=device || current.group!=group)throw Inactive();
        }
    }
}