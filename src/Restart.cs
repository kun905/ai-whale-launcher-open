// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AIWhale {
    internal sealed partial class MainForm {
        // A reply is valid only for this dialog. Neither a PID, an executable
        // path nor an account selection is ever accepted from the WebView.
        sealed class RestartQuestion {
            internal readonly string Id=Guid.NewGuid().ToString("N");
            internal readonly TaskCompletionSource<bool> Answer=
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        RestartQuestion restartQuestion;
        internal Func<Action<CancellationToken>> RestartProbe {get;set;}

        Action<CancellationToken> RunningDesktop(){
            if(RestartProbe!=null)return RestartProbe();
            if(!TrayEnabled)return null;
            var plan=SwitchProcesses.RunningDesktop(programs,desktop);
            if(plan==null)return null;
            return plan.CloseAndWait;
        }
        bool RestartReply(Request r){
            var question=restartQuestion;
            bool now=r.action=="restart-now",later=r.action=="restart-later";
            if(question!=null && (now || later) && r.value==question.Id)
                question.Answer.TrySetResult(now);
            return question!=null || now || later;
        }
        async Task<bool> AskRestart(string reason,Request saved,CodexOffer update=null,bool running=false,bool change=false){
            var question=new RestartQuestion();
            restartQuestion=question;
            FormClosedEventHandler closed=(s,e)=>question.Answer.TrySetResult(false);
            FormClosed+=closed;
            try{
                // Publish the saved choice first. The UI invalidates dialogs
                // belonging to the previous account or device on a state change.
                RenderState(saved);
                if(update==null)Send("restart-question",new {id=question.Id,reason});
                else Send("codex-question",new {id=question.Id,channel=update.App.Channel,
                    current=update.Current,latest=update.Latest,running,change,
                    existing=CodexUpdates.FindUpdated(programs,update.App.Channel,update.Latest)!=null});
                return await question.Answer.Task;
            }finally{
                FormClosed-=closed;
                restartQuestion=null;
            }
        }

        // A changed preference never starts a stopped desktop. The Launch
        // button also uses this path when the app is already running.
        async Task LaunchOrOffer(string reason=null,LocalConversation choice=null,
            bool defaultImages=false,Request saved=null){
            bool requested=reason==null,relay=prefs.mode=="relay";
            if(!requested && (!Ready || (relay?!usage.CanLaunch:!Verified)))return;
            var close=await Task.Run(()=>RunningDesktop());
            if(IsDisposed)return;
            if(close==null){
                if(requested)await ApplyChannel("launch",choice,defaultImages);
                return;
            }
            var home=SharedConfig.Home(false);
            if(SharedConfig.Pending(home))throw new Notice("请先在「对话与项目」还原设置。");
            string scope=relay?usage.Scope:null;
            if(!await AskRestart(reason??"Codex 正在运行。重启后会使用当前选择的账号和设置。",saved)){
                if(!IsDisposed)Tip("未重启 Codex。稍后请退出 Codex，再从启动器打开。");
                return;
            }
            if(IsDisposed || Disposing)return;
            if(SharedConfig.Home(false)!=home || desktop.Stamp()!=visibleStamp)
                throw new Notice("Codex 目录或版本已改变，请重新检测。");
            RequireRelayAction(new Request{action="launch",scope=scope});
            await ApplyChannel("launch",choice,defaultImages,close);
        }
    }
}
