// SPDX-License-Identifier: AGPL-3.0-only
// The native history worker is a restricted build of CodexPlusPlus's
// provider_sync pipeline. It receives an explicit CODEX_HOME path only.
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace AIWhale {
    internal sealed class NativeHistoryReport {
        public bool ok {get;set;}
        public string code {get;set;}
        public int scanned {get;set;}
        public int changed {get;set;}
        public int preserved {get;set;}
        public int rows {get;set;}
        public int locked {get;set;}
        public int missing {get;set;}
        public int compressed {get;set;}
        public bool pending {get;set;}
        public bool backup {get;set;}
        public bool encrypted {get;set;}
    }

    internal static class NativeHistory {
        internal static string WorkerPath {
            get {
                string path=IO.Data("WhaleHistory.exe");
                byte[] bytes=Embedded.Read("history");
                if(!File.Exists(path) || IO.HashFile(path)!=IO.Hash(bytes))IO.Write(path,bytes);
                return path;
            }
        }
        internal static NativeHistoryReport Run(string home,string provider,string verb,
            IProgress<string> progress,CancellationToken cancel) {
            if(String.IsNullOrWhiteSpace(home) || !Path.IsPathRooted(home))throw new Notice("本机 Codex 目录无效。");
            if(provider!="openai" && provider!=Provider.SharedId)throw new Notice("当前服务商不可用于本机同步。");
            if(verb!="sync" && verb!="status" && verb!="recover")throw new Notice("同步操作无效。");
            cancel.ThrowIfCancellationRequested();
            if(home!=HistorySources.SharedHome())throw new Notice("Codex 目录已改变，请重新打开启动器。");
            string worker=WorkerPath;
            var args=verb+" \""+home+"\""+(verb=="sync"?" "+provider:"");
            var info=StoreApp.Isolated(worker,args,home);
            info.CreateNoWindow=true;
            info.RedirectStandardOutput=info.RedirectStandardError=true;
            if(progress!=null)progress.Report("正在检查本机对话和项目…");
            using(var process=Process.Start(info)){
                if(process==null)throw new Notice("无法启动历史组件。");
                var output=process.StandardOutput.ReadToEndAsync();
                process.BeginErrorReadLine();
                // The native journal must finish or roll back before any
                // cancellation is observed by the launcher.
                process.WaitForExit();
                string json=output.Result;
                var r=json.Length<4096?IO.Parse<NativeHistoryReport>(json):null;
                if(r==null)throw new Notice("历史组件没有返回有效结果。");
                if(process.ExitCode==0 && r.ok && r.code==(verb=="sync"?"synced":"ready"))return r;
                if(verb=="recover" && process.ExitCode==0 && r.ok && r.code=="recovered")return r;
                if(r.code=="busy")throw new Notice("对话文件被占用。请退出 Codex 和其他同步工具，再还原设置。");
                if(r.pending)throw new Notice("有待恢复的同步任务，请在「对话与项目」还原设置。");
                if(r.code=="invalid")throw new Notice("请检查 Codex 目录权限、链接及数据库路径。");
                throw new Notice("本机对话同步未完成，请先还原设置。");
            }
        }
        internal static NativeHistoryReport Sync(string home,string provider,IProgress<string> progress,CancellationToken cancel){
            return Run(home,provider,"sync",progress,cancel);
        }
    }
}
