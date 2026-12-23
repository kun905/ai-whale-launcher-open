// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Linq;

namespace AIWhale {
    // This object never crosses the WebView bridge. The identity visible
    // when the user clicks must survive every subsequent account read.
    internal static class LaunchIdentity {
        internal static void RequireSelection(SharedAuth.Snapshot fresh,string id,
            SharedAuth.Expected selected,bool resume){
            if(!SharedAuth.Available(fresh,id,selected))
                throw new Notice("所选账号已退出或工作区已变化，请重新核对后再启动。");
            if(resume && !selected.CanResume)
                throw new Notice("无法确认工作区，请先启动 Codex，再手动打开这条对话。");
        }
        internal static void RequireActive(SharedAuth.Snapshot fresh,SharedAuth.Expected selected,bool resume){
            if(!SharedAuth.Matches(fresh,selected) || resume && !selected.CanResume)
                throw new Notice("未能确认实际登录账号和工作区，已停止打开 Codex。请重新核对。");
        }
        internal static object View(SharedAuth.Snapshot snapshot,bool confirmed,string id,string issue){
            bool verified=confirmed && snapshot.current!=null && snapshot.ExpectedFor("")!=null;
            var selected=confirmed?snapshot.ExpectedFor(id):null;
            if(confirmed && id!="" && selected==null)issue="待选账号已不可用，请重新选择本机登录。";
            return new {
                verified,activeId=verified?snapshot.activeId:"",
                supportsSwitching=confirmed && snapshot.supportsSwitching,
                singleAccount=confirmed && snapshot.singleAccount,
                canResume=selected!=null && selected.CanResume,issue
            };
        }
    }

    // The server's masked name is a label, not an identifier. Bind the
    // selected tier to the device and the encrypted local session file.
    internal sealed class RelaySelection {
        readonly long device,group;
        readonly string stamp;
        readonly bool? subscription;
        readonly decimal? rate;
        internal static object View(Account data,bool current=true){
            if(data==null)return null;
            return new {
                name=(data.name??"").Contains("@")?OfficialSummary.MaskEmail(data.name):data.name,
                email=OfficialSummary.MaskEmail(data.email),
                data.balance,today=current?data.today:null,data.group_id,data.enabled,data.groups
            };
        }
        internal RelaySelection(Account shown,string sessionStamp){
            if(shown==null || shown.device_id<=0 || String.IsNullOrEmpty(sessionStamp) || !Group.IsTier(shown.group_id))
                throw new Notice("请先登录 AI Whale 并选择本机分组。");
            device=shown.device_id;
            group=shown.group_id;
            stamp=sessionStamp;
            var offer=(shown.groups??new Group[0]).FirstOrDefault(g=>g!=null && g.id==group);
            if(offer==null || !offer.subscription.HasValue)throw new Notice("请先核对本机分组。");
            subscription=offer.subscription;rate=offer.rate;
        }
        internal void CheckSession(string current){
            if(current!=stamp)throw new Notice("本机设备授权已变更，请刷新账号后再启动。");
        }
        internal void Check(Account fresh,string current){
            CheckSession(current);
            if(fresh==null || fresh.device_id!=device || fresh.group_id!=group || !fresh.enabled)
                throw new Notice("设备授权或本机分组已变化，请核对后再启动。");
            var tier=(fresh.groups??new Group[0]).FirstOrDefault(x=>x!=null && x.id==group);
            if(tier==null || tier.subscription!=subscription || tier.rate!=rate)
                throw new Notice("本机分组的计费方式或倍率已变化，请核对后再启动。");
            if(tier.subscription!=true && !(fresh.balance>0))
                throw new Notice("该分组或余额不可用，请检查账号。");
        }
    }
}
