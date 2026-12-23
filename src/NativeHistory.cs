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
        public long shortfall {get;set;}
    }

    internal static class NativeHistory {
        sealed class Event {
            public string phase {get;set;}
            public int done {get;set;}
            public int total {get;set;}
        }
        internal static string WorkerPath {
            get {
                string path=IO.Data("WhaleHistory.exe");
                byte[] bytes=Embedded.Read("history");
                if(!File.Exists(path) || IO.HashFile(path)!=IO.Hash(bytes))IO.Write(path,bytes);
                return path;
            }
        }
        internal static NativeHistoryReport Run(string home,string provider,string verb,
            SwitchOperation operation,CancellationToken cancel,Action guard=null) {
            if(String.IsNullOrWhiteSpace(home) || !Path.IsPathRooted(home))throw new Notice("本机 Codex 目录无效。");
            if(provider!="openai" && provider!=Provider.SharedId)throw new Notice("当前服务商不可用于本机同步。");
            if(verb!="sync" && verb!="status" && verb!="recover")throw new Notice("同步操作无效。");
            cancel.ThrowIfCancellationRequested();
            if(home!=HistorySources.SharedHome())throw new Notice("Codex 目录已改变，请重新打开启动器。");
            string worker=WorkerPath;
            bool writes=verb!="status";
            if(writes && (guard==null || operation==null))throw new InvalidOperationException();
            var args=verb+(writes?"-progress":"")+" \""+home+"\""+(verb=="sync"?" "+provider:"");
            var info=StoreApp.Isolated(worker,args,home);
            info.CreateNoWindow=true;
            info.RedirectStandardOutput=info.RedirectStandardError=true;
            info.RedirectStandardInput=writes;
            info.StandardOutputEncoding=IO.Utf8;
            using(var process=Process.Start(info)){
                if(process==null)throw new Notice("无法启动历史组件。");
                process.BeginErrorReadLine();
                // Drain the worker even if a guard refuses the next mutation.
                // Never roll config back while the child is still writing.
                NativeHistoryReport r=null;
                Exception refused=null;
                try{
                    string line;
                    while((line=process.StandardOutput.ReadLine())!=null){
                        bool prompt=false;
                        try{
                            if(line.Length>4096 || r!=null)throw new InvalidDataException();
                            var e=IO.Parse<Event>(line);
                            if(e.phase==null){
                                r=IO.Parse<NativeHistoryReport>(line);
                                continue;
                            }
                            if(!writes)throw new InvalidDataException();
                            prompt=e.phase=="guard";
                            if(prompt){
                                if(refused==null)guard();
                            }else operation.Native(e.phase,e.done,e.total);
                        }catch(Exception ex){
                            if(refused==null)refused=ex;
                            if(!prompt && writes)process.StandardInput.Close();
                        }
                        if(prompt){
                            try{
                                var bytes=IO.Utf8.GetBytes(refused==null?"ok\n":"stop\n");
                                var input=process.StandardInput.BaseStream;
                                input.Write(bytes,0,bytes.Length);input.Flush();
                            }catch(Exception ex){
                                if(refused==null)refused=ex;
                                process.StandardInput.Close();
                            }
                        }
                    }
                }finally{
                    // If decoding fails while the child waits for approval,
                    // EOF revokes its permission. Close both pipes before
                    // waiting so a broken reader cannot leave the child stuck.
                    if(writes)try{process.StandardInput.Close();}catch(IOException){}
                    process.StandardOutput.Close();
                    process.WaitForExit();
                }
                if(refused!=null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(refused).Throw();
                cancel.ThrowIfCancellationRequested();
                if(r==null)throw new Notice("历史组件没有返回有效结果。");
                if(!writes && r.pending)return r;
                if(process.ExitCode==0 && r.ok && r.code==(verb=="sync"?"synced":"ready"))return r;
                if(verb=="recover" && process.ExitCode==0 && r.ok && r.code=="recovered")return r;
                if(r.code=="space")throw new Notice("备份空间不足，还需至少 "+Math.Max(1,Math.Ceiling(r.shortfall/1048576.0))+" MB。请清理空间后再还原设置。");
                if(r.code=="busy")throw new Notice(writes?"对话文件被占用。请退出 Codex 和其他同步工具，再还原设置。":
                    "其他工具正在使用同步目录。请等操作结束，退出其他切换工具后重试。");
                if(verb=="recover" && r.pending)throw new Notice("恢复未完成，已保留原记录和恢复日志。请关闭其他写入工具后重试。");
                if(r.pending)throw new Notice("有待恢复的同步任务，请在「对话与项目」还原设置。");
                if(r.code=="partial")throw new Notice("部分变更已生效。请保留备份，在「对话与项目」还原设置。");
                if(r.code=="invalid")throw new Notice("请检查 Codex 目录权限、链接及数据库路径。");
                throw new Notice("本机对话同步未完成，请先还原设置。");
            }
        }
    }
}
