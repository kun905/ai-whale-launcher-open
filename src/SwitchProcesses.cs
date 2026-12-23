// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace AIWhale {
    // An app-server started by this launcher is allowed to index imported
    // files. A reused PID, a different image or an unreadable process is not.
    internal static class SwitchProcesses {
        sealed class Instance {
            internal long Birth;
            internal string PathName;
        }
        static readonly Dictionary<int,Instance> children=new Dictionary<int,Instance>();
        internal static void Track(Process child,string executable){
            var entry=new Instance{Birth=child.StartTime.ToUniversalTime().Ticks,PathName=Path.GetFullPath(executable)};
            lock(children)children[child.Id]=entry;
        }
        internal static void Forget(Process child){
            lock(children)children.Remove(child.Id);
        }
        internal static bool IsChild(int pid,long birth,string image){
            Instance entry;
            lock(children)return children.TryGetValue(pid,out entry) && birth==entry.Birth &&
                String.Equals(image,entry.PathName,StringComparison.OrdinalIgnoreCase);
        }
        internal static void Check(int pid,long birth,string path){
            if(pid<=0 || birth<=0 || String.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path))
                throw Unknown();
            if(IsChild(pid,birth,path))return;
            // The standalone ChatGPT Store app also uses ChatGPT.exe.
            if(path.IndexOf(@"\WindowsApps\OpenAI.ChatGPT-Desktop_",StringComparison.OrdinalIgnoreCase)>=0 &&
               String.Equals(Path.GetFileName(path),"ChatGPT.exe",StringComparison.OrdinalIgnoreCase))return;
            throw new Notice("请保存工作并正常退出 Codex 桌面端和命令行，再重试。启动器不会强制关闭进程。");
        }
        static Notice Unknown(){
            return new Notice("无法确认运行中程序的路径或启动时间。请退出 Codex 和相关工具后重试。");
        }
        internal static void RequireIdle(){
            foreach(string name in new[]{"Codex","ChatGPT","ChatGPT (Beta)"}){
                Process[] list;
                try{list=Process.GetProcessesByName(name);}catch{throw Unknown();}
                try{
                    foreach(var p in list){
                        try{
                            // Keep the same open handle through all checks.
                            if(p.HasExited)continue;
                            long birth=p.StartTime.ToUniversalTime().Ticks;
                            string path=p.MainModule.FileName;
                            if(!p.HasExited)Check(p.Id,birth,path);
                        }catch(Notice){throw;}
                        catch{
                            try{if(p.HasExited)continue;}catch{}
                            throw Unknown();
                        }
                    }
                }finally{foreach(var p in list)p.Dispose();}
            }
        }
    }
}
