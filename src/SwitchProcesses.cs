// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;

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
        static readonly string[] Names={"Codex","ChatGPT","ChatGPT (Beta)"};

        [DllImport("advapi32.dll")]
        static extern bool OpenProcessToken(IntPtr process,uint access,out IntPtr token);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);
        static bool SameUser(Process process){
            IntPtr token;
            if(!OpenProcessToken(process.Handle,8 /* TOKEN_QUERY */,out token))return false;
            try{
                using(var owner=new WindowsIdentity(token))
                using(var self=WindowsIdentity.GetCurrent())return self.User.Equals(owner.User);
            }finally{CloseHandle(token);}
        }

        // Electron uses the same executable for its renderers. Exclude those
        // and the invisible helper windows, but never choose between two UIs.
        delegate bool VisitWindow(IntPtr window,IntPtr unused);
        [DllImport("user32.dll")] static extern bool EnumWindows(VisitWindow callback,IntPtr unused);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out int pid);
        static bool OnlyWindow(int pid,IntPtr window){
            bool found=false;
            return EnumWindows((handle,unused)=>{
                int owner;
                if(!IsWindowVisible(handle) || GetWindowThreadProcessId(handle,out owner)==0 || owner!=pid)return true;
                if(handle!=window)return false;
                found=true;
                return true;
            },IntPtr.Zero) && found;
        }

        // A prompt is bound to the verified installation and window seen
        // before the user was asked. No PID, path or handle comes from the UI.
        internal sealed class RestartPlan {
            readonly ProgramChoices programs;
            readonly Installation target;
            Installation running;
            int pid;
            long birth;
            IntPtr window;
            bool multiple;
            internal RestartPlan(ProgramChoices choices){
                programs=choices;target=choices.Active;
            }
            internal void Include(Installation item,int id,long start,IntPtr handle){
                if(running!=null && running!=item)multiple=true;
                running=item;
                if(handle==IntPtr.Zero)return;
                if(window!=IntPtr.Zero)multiple=true;
                pid=id;birth=start;window=handle;
            }
            internal bool Running {get{return running!=null;}}
            static Notice Changed(){
                return new Notice("Codex 窗口或启动版本已变化，请重新启动或手动退出 Codex 后再试。");
            }
            void RequestClose(){
                try{
                    using(var proc=Process.GetProcessById(pid)){
                        using(var self=Process.GetCurrentProcess()){
                            if(proc.SessionId!=self.SessionId || !SameUser(proc))throw Changed();
                        }
                        if(proc.StartTime.ToUniversalTime().Ticks!=birth ||
                           !String.Equals(proc.MainModule.FileName,running.PathName,StringComparison.OrdinalIgnoreCase) ||
                           proc.MainWindowHandle!=window || proc.HasExited)throw Changed();
                        if(!OnlyWindow(pid,window) || !proc.CloseMainWindow())
                            throw new Notice("无法安全关闭 Codex，请先保存工作并手动退出所有 Codex 窗口。");
                    }
                }catch(Notice){throw;}catch{throw Changed();}
            }
            internal void CloseAndWait(CancellationToken stop){
                stop.ThrowIfCancellationRequested();
                if(target==null || programs.Active!=target || !Running)throw Changed();
                // The newly selected version may differ from the running one.
                // Verify both before asking the existing instance to exit.
                ProgramChoices.Verify(target);
                Packages.RequireTrusted(target.App);
                ProgramChoices.Verify(running);
                if(running!=target)Packages.RequireTrusted(running.App);
                var current=RunningDesktop(programs,target.App);
                ConfirmAndWait(current,stop,RequestClose,RequireIdle,12000);
            }
            internal void ConfirmAndWait(RestartPlan current,CancellationToken stop,Action close,Action checkIdle,int timeout){
                stop.ThrowIfCancellationRequested();
                if(current!=null){
                    if(multiple || current.multiple)
                        throw new Notice("检测到多个 Codex 窗口或版本，请先保存工作并手动退出。");
                    if(window==IntPtr.Zero || current.window==IntPtr.Zero)
                        throw new Notice("Codex 正在后台运行，请从系统托盘退出 Codex，再从启动器打开。");
                    if(current.target!=target || current.running!=running || current.pid!=pid ||
                       current.birth!=birth || current.window!=window)throw Changed();
                    close();
                }
                // A cancelled close, an independent CLI or a resident tray
                // process may still own user data. Never escalate to a kill.
                var timer=Stopwatch.StartNew();
                while(true){
                    stop.ThrowIfCancellationRequested();
                    try{checkIdle();return;}catch(Notice){}
                    if(timer.ElapsedMilliseconds>=timeout)
                        throw new Notice("Codex 仍在运行。请保存工作，退出 Codex（包括系统托盘和命令行），再从启动器打开。");
                    stop.WaitHandle.WaitOne(250);
                }
            }
        }
        internal static RestartPlan RunningDesktop(ProgramChoices programs,StoreApp desktop){
            if(programs==null || programs.Active==null || programs.Active.App!=desktop)return null;
            var plan=new RestartPlan(programs);
            using(var self=Process.GetCurrentProcess()){
                foreach(var name in Names){
                    Process[] list;
                    try{list=Process.GetProcessesByName(name);}catch{return null;}
                    try{
                        foreach(var p in list){
                            try{
                                if(p.SessionId!=self.SessionId || p.HasExited)continue;
                                var path=p.MainModule.FileName;
                                var item=programs.Verified.FirstOrDefault(i=>String.Equals(i.PathName,path,StringComparison.OrdinalIgnoreCase));
                                if(item==null || !SameUser(p))continue;
                                var start=p.StartTime.ToUniversalTime().Ticks;
                                var window=p.MainWindowHandle;
                                if(!p.HasExited)plan.Include(item,p.Id,start,window);
                            }catch{
                                try{if(p.HasExited)continue;}catch{}
                                return null;
                            }
                        }
                    }finally{foreach(var p in list)p.Dispose();}
                }
            }
            return plan.Running?plan:null;
        }
        internal static void RequireIdle(){
            foreach(string name in Names){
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
