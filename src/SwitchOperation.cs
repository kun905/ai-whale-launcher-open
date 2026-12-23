// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Threading;

namespace AIWhale {
    // Only these fields cross the WebView bridge. Paths and raw worker
    // output never become progress messages.
    internal sealed class SwitchStep {
        public string phase {get;set;}
        public int done {get;set;}
        public int total {get;set;}
        public string detail {get;set;}
        public bool canCancel {get;set;}
        public string message {get;set;}
        internal string Heading;
    }

    internal sealed class SwitchOperation {
        readonly object gate=new object();
        readonly IProgress<SwitchStep> progress;
        bool committing,stopped;
        internal readonly bool Importing;
        internal SwitchPreflight Plan;
        internal bool Applied,StartedWrite;
        internal string Space="";
        internal string[] Profiles;
        internal SwitchOperation(IProgress<SwitchStep> sink=null,bool importing=false){
            progress=sink;Importing=importing;
        }
        // Latch cancellation and the transition to commit under one lock.
        // A delayed WebView click cannot interrupt the journal or recovery.
        internal bool RequestStop(){
            lock(gate){
                if(committing)return false;
                stopped=true;
                return true;
            }
        }
        internal void BeginWrite(CancellationToken cancel){
            lock(gate){
                cancel.ThrowIfCancellationRequested();
                if(stopped)throw new OperationCanceledException();
                committing=true;
            }
        }
        internal void SafePoint(){
            lock(gate)committing=false;
        }
        internal bool CanCancel {get{lock(gate)return !committing && !stopped;}}
        internal void Report(string phase,string heading,int done=0,int total=0){
            if(progress==null)return;
            bool counted=total>0 && done>=0 && done<=total;
            progress.Report(new SwitchStep{phase=phase,Heading=heading,detail=Space,canCancel=CanCancel,
                done=counted?done:0,total=counted?total:0,message=""});
        }
        internal void Native(string phase,int done,int total){
            switch(phase){
                case "scan":Report("backup","正在扫描需要备份的对话",done,total);break;
                case "plan":Report("backup","正在核对需要同步的记录");break;
                case "backup":Report("backup","正在备份对话文件头和索引");break;
                case "sync":Report("sync","正在同步通道标识",done,total);break;
                case "index":Report("index","正在更新本机索引");break;
                case "verify":Report("verify","正在校验对话和通道");break;
                case "recover":Report("recover","正在恢复未完成的变更");break;
                default:throw new Notice("历史组件的阶段信息无效，已停止后续操作。");
            }
        }
        internal SwitchStep Result(string phase,string message){
            return new SwitchStep{phase=phase,message=message,detail="",canCancel=false};
        }
    }
}
