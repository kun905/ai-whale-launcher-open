// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace AIWhale {
    // One in-memory receipt for a single device. Only the UI thread changes
    // this state. No session hashes, IDs or credentials cross the bridge.
    internal sealed class AccountUsage {
        internal static readonly TimeSpan Lifetime=TimeSpan.FromMinutes(3);
        internal static readonly TimeSpan RefreshInterval=TimeSpan.FromSeconds(90);
        internal Account Data {get;private set;}
        internal string Stamp {get;private set;}
        internal string Scope {get;private set;}
        internal string State {get;private set;}
        internal DateTimeOffset? Updated {get;private set;}
        internal DateTimeOffset? Expires {get;private set;}
        internal string Issue {get;private set;}
        internal bool Loading {get{return State=="loading";}}
        internal bool Unreadable {get;private set;}
        internal bool Ready {get{return State=="ready" && Data!=null;}}
        internal bool CanChange {get{return Ready && Data.groups.Length>0;}}
        internal bool CanLaunch {get{return Ready && Blocked(Data)=="";}}
        internal DateTimeOffset? Attempted {get;private set;}
        int serial;
        bool refreshOnReturn;
        internal AccountUsage(){Reset();}
        static string NewScope(){return Guid.NewGuid().ToString("N");}
        internal void Reset(string stamp=null,string state="idle",string issue=""){
            ++serial;
            Stamp=stamp;Scope=NewScope();
            State=state;Issue=issue;
            Data=null;Updated=null;Expires=null;Attempted=null;refreshOnReturn=false;Unreadable=false;
        }
        internal void ReturnFromWebsite(){refreshOnReturn=true;}
        internal bool ShouldRefresh(DateTimeOffset now,bool activated){
            if(Stamp==null || Loading || Unreadable)return false;
            if(!Attempted.HasValue || now<Attempted.Value || activated && refreshOnReturn)return true;
            var elapsed=now-Attempted.Value;
            return elapsed>=(activated?TimeSpan.FromSeconds(8):RefreshInterval);
        }
        // Clock changes and local midnight trigger a new read. The server
        // alone decides its accounting day. Never synthesize a midnight zero.
        internal bool Observe(string stamp,DateTimeOffset now){
            if(stamp!=Stamp){
                Reset(stamp);
                return true;
            }
            if(!Ready)return false;
            if(Expires<=now || now<Updated.Value || now-Updated.Value>=Lifetime ||
               now.LocalDateTime.Date!=Updated.Value.LocalDateTime.Date){
                State="stale";
                Issue=Expires<=now?"授权到期时间已过，请刷新核对。":"数据已过期，请刷新账户。";
                Attempted=null;
                return true;
            }
            return false;
        }
        internal int Begin(string stamp,DateTimeOffset now){
            Observe(stamp,now);
            if(stamp==null)throw new Notice("请先登录 AI Whale。");
            State="loading";Issue="";Attempted=now;refreshOnReturn=false;
            return ++serial;
        }
        internal bool Owns(int ticket,string stamp){
            if(ticket!=serial || !Loading)return false;
            if(Stamp==stamp)return true;
            Reset(stamp);
            return false;
        }
        static DateTimeOffset? Expiration(string value){
            if(String.IsNullOrWhiteSpace(value))return null;
            DateTimeOffset result;
            if(!Regex.IsMatch(value,@"\A\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d{1,9})?(?:Z|[+-]\d\d:\d\d)\z") ||
                !DateTimeOffset.TryParse(value,CultureInfo.InvariantCulture,DateTimeStyles.None,out result))
                throw new Notice("设备授权时间无法确认，请重新刷新。",502);
            return result.ToUniversalTime();
        }
        static Group[] Allowed(Group[] groups){
            if(groups==null)throw new Notice("未收到可用分组列表，请重新刷新。",502);
            var tiers=groups.Where(g=>g!=null && Group.IsTier(g.id)).GroupBy(g=>g.id).OrderBy(g=>g.Key);
            return tiers.Where(g=>g.Count()==1 && g.First().subscription.HasValue).Select(g=>{
                var item=g.First();
                return new Group{id=item.id,name=item.id==3?"GPT Plus":item.id==6?"GPT Pro":"GPT Pro 200",
                    rate=item.rate>=0?item.rate:null,subscription=item.subscription};
            }).ToArray();
        }
        static bool SameChoices(Account before,Account after){
            return before.device_id==after.device_id && before.name==after.name && before.email==after.email &&
                before.group_id==after.group_id && before.enabled==after.enabled && ImageAccount.SameChoices(before,after) && VideoPolicy.SameChoices(before,after) &&
                before.groups.Length==after.groups.Length && before.groups.Zip(after.groups,
                    (a,b)=>a.id==b.id && a.rate==b.rate && a.subscription==b.subscription).All(match=>match);
        }
        internal static bool SameOffer(Account before,Account after,long id){
            if(before==null || after==null || before.device_id!=after.device_id || after.groups==null)return false;
            var expected=before.groups.FirstOrDefault(g=>g.id==id);
            var actual=Allowed(after.groups).FirstOrDefault(g=>g.id==id);
            return expected!=null && actual!=null && expected.rate==actual.rate && expected.subscription==actual.subscription;
        }
        internal static string Blocked(Account data){
            if(data==null)return "请先刷新账户。";
            if(data.groups.Length==0)return "暂无可用 GPT 分组。";
            var tier=data.groups.FirstOrDefault(g=>g.id==data.group_id);
            if(tier==null)return "请先选择本机分组。";
            if(!data.enabled)return "本机授权或分组不可用，请核对权限和设备限额。";
            if(tier.subscription==true)return "";
            if(!data.balance.HasValue)return "余额暂不可用，请刷新账户。";
            return data.balance>0?"":"余额不足，请充值或选择可用订阅。";
        }
        internal bool Complete(int ticket,string stamp,Account fresh,DateTimeOffset now){
            if(!Owns(ticket,stamp))return false;
            if(fresh==null || fresh.device_id<=0)throw new Notice("设备信息不完整，请重新刷新。",502);
            var expires=Expiration(fresh.expires_at);
            fresh.groups=Allowed(fresh.groups);
            if(Data!=null && !SameChoices(Data,fresh))Scope=NewScope();
            Data=fresh;Updated=now;Expires=expires;
            State="ready";Issue=Blocked(Data);
            if(Expires<=now){
                State="stale";
                Issue="授权到期时间已过，请核对系统时间或刷新账户。";
            }
            return true;
        }
        // 401 is handled only after the caller has verified that the same
        // on-disk authorization still belongs to this operation.
        internal bool Fail(int ticket,string stamp,int status,DateTimeOffset now,bool changingGroup=false){
            if(!Owns(ticket,stamp))return false;
            if(status==-1){
                Reset(stamp,"error","无法读取本机授权，请在网站撤销旧设备后重新登录。");
                Unreadable=true;
            }else if(status==401){
                bool expired=Expires<=now;
                Reset(null,expired?"expired":"revoked",expired?"本机授权已过期，请重新登录。":"本机授权已失效，请重新登录。");
            }else{
                State=status==0?"offline":"error";
                Issue=status==0?"暂时无法连接 AI Whale，请检查网络。":
                    status==403?"账号或分组暂不可用，请刷新核对。":
                    status==429?"刷新过于频繁，请稍后重试。":"暂时无法读取账户，请稍后刷新。";
                if(changingGroup)Issue="换组结果未确认，请刷新后核对实际分组。";
            }
            return true;
        }
        internal void RequireScope(string scope){
            if(Stamp==null || scope!=Scope)throw new Notice("设备或分组信息已变化，请重新确认。");
        }
        internal void RequireLaunch(){
            if(!CanLaunch)throw new Notice(String.IsNullOrEmpty(Issue)?"请先刷新并确认本机分组。":Issue);
        }
        internal void RequireGroup(long group){
            if(!CanChange || !Data.groups.Any(g=>g.id==group))
                throw new Notice("请刷新账户并重新选择可用分组。");
        }
        static string Iso(DateTimeOffset? time){
            return time.HasValue?time.Value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'",CultureInfo.InvariantCulture):null;
        }
        internal object View(){
            return new {state=State,updatedAt=Iso(Updated),expiresAt=Iso(Expires),issue=Issue,
                canLaunch=CanLaunch,canChange=CanChange,scope=Scope};
        }
    }
}
