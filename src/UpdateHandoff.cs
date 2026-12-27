// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace AIWhale {
    internal static class UpdateHandoff {
        // Start only the compiled-in helper. No URL, file path or command
        // from either release origin or the WebView is passed to the worker.
        internal static void Start(string folder,string tag,bool portable,string destination,CancellationToken cancel){
            cancel.ThrowIfCancellationRequested();
            string id=Path.GetFileName(folder);
            if(!Updates.IsNewer(new Updates.Release{tag_name=tag},Build.Version) ||
                !String.Equals(folder,UpdateTarget.Folder(id),StringComparison.OrdinalIgnoreCase))
                throw new Notice("更新任务信息不一致，已停止更新。");
            string helper=Path.Combine(folder,UpdateTarget.Worker);
            byte[] worker=Embedded.Read("updater");
            UpdateTarget.WriteNew(helper,worker);
            using(var file=UpdateTarget.Open(helper))
            using(var parent=Process.GetCurrentProcess())
            using(var ready=new EventWaitHandle(false,EventResetMode.AutoReset,UpdateTarget.Gate+id+".ready"))
            using(var commit=new EventWaitHandle(false,EventResetMode.AutoReset,UpdateTarget.Gate+id+".commit")){
                if(IO.HashFile(helper)!=IO.Hash(worker))throw new Notice("更新组件校验未通过。");
                var args=parent.Id+" "+parent.StartTime.ToUniversalTime().Ticks+" "+tag+
                    (portable?" portable ":" setup ")+IO.Hash(IO.Utf8.GetBytes(destination));
                var info=new ProcessStartInfo(helper,args){UseShellExecute=false,WorkingDirectory=folder};
                using(var workerProcess=Process.Start(info)){
                    var timer=Stopwatch.StartNew();
                    while(!ready.WaitOne(100)){
                        cancel.ThrowIfCancellationRequested();
                        if(workerProcess.HasExited || timer.ElapsedMilliseconds>30000)
                            throw new Notice("更新组件未能就绪，请检查安装目录、文件占用和可用空间。当前版本未改动。");
                    }
                    cancel.ThrowIfCancellationRequested();
                    if(workerProcess.HasExited || !commit.Set())throw new Notice("更新交接失败，当前版本未改动。");
                }
            }
        }
    }
}
