// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Threading;

namespace AIWhale {
    internal static partial class Suite {
        // No real desktop enumeration, messaging or process termination.
        static void RestartProcessChecks(){
            var previous=new Installation{App=new StoreApp(),ValidatedStamp="old",Channel="msix"};
            var target=new Installation{App=new StoreApp(),ValidatedStamp="selected",Channel="portable"};
            var programs=new ProgramChoices(new[]{previous,target},target,"portable",null);
            Func<Installation,int,long,int,SwitchProcesses.RestartPlan> snapshot=(item,pid,start,window)=>{
                var plan=new SwitchProcesses.RestartPlan(programs);
                plan.Include(item,pid,start,new IntPtr(window));
                return plan;
            };
            var offered=snapshot(previous,21,32,43);
            var same=snapshot(previous,21,32,43);
            same.Include(previous,22,33,IntPtr.Zero);
            int closes=0,checks=0;
            Action close=()=>closes++;
            Action idle=()=>checks++;
            var stop=CancellationToken.None;
            offered.ConfirmAndWait(same,stop,close,idle,0);
            Test(closes==1 && checks==1,"only the confirmed previous desktop receives one normal close despite renderers");
            offered.ConfirmAndWait(null,stop,close,idle,0);
            Test(closes==1 && checks==2,"a manual close during the prompt still requires an idle check");
            var multiple=snapshot(previous,21,32,43);
            multiple.Include(previous,22,33,new IntPtr(44));
            var twoVersions=snapshot(previous,21,32,43);
            twoVersions.Include(target,22,33,IntPtr.Zero);
            foreach(var changed in new[]{snapshot(target,21,32,43),snapshot(previous,99,32,43),
                snapshot(previous,21,99,43),snapshot(previous,21,32,99),snapshot(previous,21,32,0),multiple,twoVersions}){
                Test(Denied(()=>offered.ConfirmAndWait(changed,stop,close,idle,0)) && closes==1 && checks==2,
                    "do not close a different build, process, birth, window, background instance or multiple desktops");
            }
            using(var cancel=new CancellationTokenSource()){
                cancel.Cancel();
                bool cancelled=false;
                try{offered.ConfirmAndWait(same,cancel.Token,close,idle,0);}
                catch(OperationCanceledException){cancelled=true;}
                Test(cancelled && closes==1 && checks==2,"cancelling before a restart cannot close the desktop");
            }
            Test(Denied(()=>offered.ConfirmAndWait(same,stop,close,()=>{throw new Notice("busy");},0)) && closes==2,
                "a tray resident or independent CLI times out without a second close");
        }
    }
}
