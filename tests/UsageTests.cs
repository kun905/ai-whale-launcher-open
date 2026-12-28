// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.WinForms;
using Newtonsoft.Json.Linq;

namespace AIWhale {
    internal sealed partial class MainForm {
        internal AccountUsage ConfigureUsageFixture(RelayApi fake,Action<string> copy){
            relayApi=fake;
            writeDeviceNumber=copy;
            prefs.mode="relay";
            return usage;
        }
        internal Task UsagePollForTest(bool activated){return PollUsage(activated);}
        internal void UsageCheckForTest(Request r){RequireRelayAction(r);}
    }

    internal static partial class Suite {
        static Account Receipt(long tier=6){
            var item=IO.Parse<Account>(@"{""device_id"":1029,""balance"":17.80,""today"":0.004,
                ""name"":""Fixture"",""email"":""private@example.com"",""group_id"":6,""enabled"":true,
                ""expires_at"":""2036-04-03T06:07:08.123456789+08:00"",
                ""groups"":[{""id"":25,""rate"":0.7,""subscription"":true},
                {""id"":6,""rate"":0.35,""subscription"":false},
                {""id"":3,""rate"":0.15,""subscription"":false},
                {""id"":14,""rate"":0.1,""subscription"":false}]}");
            item.group_id=tier;
            return item;
        }
        static void UsageTests(){
            var now=new DateTimeOffset(2026,12,23,10,30,0,TimeSpan.Zero);
            var u=new AccountUsage();
            const string stamp="private-fixture-marker";
            Action<Account> load=receipt=>{
                int ticket=u.Begin(stamp,now);
                if(!u.Complete(ticket,stamp,receipt,now))throw new Exception("Dropped current receipt");
            };
            int initial=u.Begin(stamp,now);
            Test(u.State=="loading" && u.Data==null && !u.CanLaunch && !u.CanChange && u.Updated==null,
                "first refresh has no invented amounts");
            Test(u.Fail(initial,stamp,0,now) && u.State=="offline" && u.Data==null && u.Updated==null,
                "initial offline failure has no fabricated balance or success time");
            load(Receipt());
            var data=u.Data;
            Test(u.Ready && u.CanChange && u.CanLaunch && data.balance==17.80m && data.today==.004m &&
                data.groups.Select(g=>g.id).SequenceEqual(new long[]{3,6,25}) && data.groups[1].rate==.35m,
                "server grants only the three supported tiers and supplies their actual rates");
            string json=IO.Serialize(new {account=RelaySelection.View(data),usage=u.View()});
            Test(!json.Contains("device_id") && !json.Contains("1029") && !json.Contains("private@") &&
                !json.Contains(stamp) && json.Contains("2036-04-02T22:07:08.123Z") && json.Contains("2026-12-23T10:30:00.000Z"),
                "Go nanosecond expiry and success time reach the UI as UTC without private identifiers");
            Test(!u.ShouldRefresh(now.AddSeconds(7),true) && !u.ShouldRefresh(now.AddSeconds(89),false) &&
                u.ShouldRefresh(now.AddSeconds(90),false),"foreground and periodic polls are bounded");
            u.ReturnFromWebsite();
            Test(u.ShouldRefresh(now.AddSeconds(1),true),"returning from checkout requests an immediate authoritative read");
            int id=u.Begin(stamp,now.AddSeconds(2));
            Test(!u.CanLaunch && !u.CanChange && !u.ShouldRefresh(now.AddMinutes(1),true) && u.Data==data,
                "in-flight refresh keeps prior labels and disallows billing actions");
            Test(u.Fail(id,stamp,0,now.AddSeconds(3)) && u.State=="offline" && u.Data.balance==17.8m &&
                u.Updated==now && Denied(()=>u.RequireLaunch()) && Denied(()=>u.RequireGroup(6)),
                "offline cached balance retains only its original time and never authorizes actions");
            foreach(int status in new[]{403,429,503}){
                id=u.Begin(stamp,now);
                Test(u.Fail(id,stamp,status,now) && u.State=="error" && u.Stamp==stamp &&
                    u.Updated==now && !u.CanLaunch && u.Data==data,"transient or permission error retains authorization "+status);
            }
            now=now.AddMinutes(1);
            var paid=Receipt();paid.balance=40;
            load(paid);
            Test(u.Data.balance==40 && u.Updated==now && u.CanLaunch,"new receipt after checkout replaces cached data");
            Test(u.Observe(stamp,now.AddMinutes(3)) && u.State=="stale" && !u.CanLaunch && !u.CanChange,
                "a suspended window cannot use expired data");
            now=new DateTimeOffset(new DateTime(2026,12,23,23,59,58,DateTimeKind.Local));
            load(Receipt());
            Test(u.Observe(stamp,now.AddSeconds(3)) && !u.Ready &&
                JObject.Parse(IO.Serialize(RelaySelection.View(u.Data,u.Ready)))["today"].Type==JTokenType.Null,
                "midnight hides yesterday's total without inventing a server day boundary");
            now=now.AddSeconds(4);
            var next=Receipt();next.today=3.81m;
            load(next);
            Test(u.Data.today==3.81m && u.Updated==now,"after midnight only the site can set the new daily amount");
            var zero=Receipt();zero.balance=0;zero.today=0;
            load(zero);
            Test(!u.CanLaunch && u.CanChange && u.Data.balance==0 && u.Data.today==0,
                "real zero is retained and blocks a balance-funded launch");
            var sub=Receipt(25);sub.balance=0;
            load(sub);
            Test(u.CanLaunch,"subscription tier can pass preflight with zero cash balance");
            sub.enabled=false;
            load(sub);
            Test(!u.CanLaunch && u.CanChange && !u.Issue.Contains("耗尽"),
                "disabled or exhausted device blocks launch without claiming a cause or resetting a limit");
            var first=Receipt(0);first.enabled=false;
            load(first);
            Test(!u.CanLaunch && u.CanChange,"unassigned device can still choose an authorized group");
            var limited=Receipt();limited.groups=limited.groups.Where(x=>x.id==3).ToArray();
            load(limited);
            u.RequireGroup(3);
            Test(!u.CanLaunch && Denied(()=>u.RequireGroup(6)) && Denied(()=>u.RequireGroup(25)) &&
                Denied(()=>u.RequireGroup(14)),"removed privileges and foreign group IDs cannot be posted");
            var dupe=Receipt();dupe.groups=dupe.groups.Concat(new[]{new Group{id=6,subscription=true}}).ToArray();
            load(dupe);
            Test(!u.CanLaunch && Denied(()=>u.RequireGroup(6)),"duplicate billing mode entries are not selectable");
            var original=Receipt(25);var selection=new RelaySelection(original,stamp);
            var changed=Receipt(25);changed.groups[0].subscription=false;
            Test(!AccountUsage.SameOffer(original,changed,25) && Denied(()=>selection.Check(changed,stamp)),
                "a switch from subscription to balance with the same group ID needs confirmation");
            changed=Receipt(25);changed.groups[0].rate=.92m;
            Test(!AccountUsage.SameOffer(original,changed,25) && Denied(()=>selection.Check(changed,stamp)),
                "a new peak multiplier with the same group ID needs confirmation");
            var missing=IO.Parse<Account>(@"{""device_id"":13,""enabled"":true,""group_id"":3,""groups"":[{""id"":3,""subscription"":false}]}");
            load(missing);
            Test(!u.CanLaunch && u.Data.balance==null && u.Data.today==null && u.Data.groups[0].rate==null && u.Expires==null,
                "missing amounts, multipliers and grant dates stay unknown");
            Test(Denied(()=>load(new Account())) && Denied(()=>load(new Account{device_id=7})) &&
                Denied(()=>load(new Account{device_id=8,expires_at="bad",groups=new Group[0]})),
                "invalid device, missing list and malformed expiry cannot become successful reads");
            load(Receipt());
            var scope=u.Scope;
            var newer=Receipt();newer.device_id++;
            load(newer);
            Test(Denied(()=>u.RequireScope(scope)) && u.Data==newer,"device changes invalidate old confirmation dialogs");
            var firstTicket=u.Begin(stamp,now);
            var lastTicket=u.Begin(stamp,now);
            Test(u.Complete(lastTicket,stamp,paid,now) && !u.Complete(firstTicket,stamp,zero,now) &&
                !u.Fail(firstTicket,stamp,401,now) && u.Data==paid,"late success and late rejection cannot replace a newer response");
            var old=u.Begin(stamp,now);
            Test(!u.Complete(old,"another",Receipt(),now) && u.Data==null && u.Updated==null &&
                u.Expires==null && !u.CanChange && !u.CanLaunch,"new session clears old balance, groups and timestamps");
            load(Receipt());
            Test(u.Fail(u.Begin(stamp,now),stamp,401,now) && u.State=="revoked" && u.Data==null && u.Stamp==null,
                "unauthorized receipt drops cached identity immediately");
            var expiring=Receipt();expiring.expires_at=now.AddSeconds(2).ToString("o");
            load(expiring);
            Test(u.Observe(stamp,now.AddSeconds(3)) && u.State=="stale" && !u.CanLaunch && u.Stamp==stamp,
                "local clock alone cannot revoke a grant or permit an expired one");
            Test(u.Fail(u.Begin(stamp,now.AddSeconds(4)),stamp,401,now.AddSeconds(4)) && u.State=="expired" &&
                u.Data==null && u.Stamp==null,"site denial confirms expired authorization");
            Test(u.Fail(u.Begin(stamp,now),stamp,-1,now) && u.Unreadable && u.Stamp==stamp && !u.ShouldRefresh(now,true),
                "local decryption problems do not assert server revocation");
            UsageWindow();
        }
        sealed class FixtureApi:RelayApi {
            internal long tier=6;
            internal int failure,changes,requests;
            internal int imageWrites,unexpected,revocations;
            internal bool expectLogout,allowAccess;
            internal bool offerImages,imageEnabled,offerVideo,videoEnabled;
            internal int videoWrites;
            internal string imageMode="local";
            internal bool ignore,offline,priceChange,loseReply;
            internal readonly ManualResetEvent held=new ManualResetEvent(false),release=new ManualResetEvent(false);
            internal bool delay;
            internal override Account Status(string session){
                Interlocked.Increment(ref requests);
                if(delay){
                    held.Set();
                    if(!release.WaitOne(10000))throw new TimeoutException();
                    throw new Notice("late obsolete session",401);
                }
                if(offline)throw new Notice("unreachable");
                if(failure!=0)throw new Notice("fixture rejection",failure);
                var data=Receipt(tier);
                if(priceChange)data.groups[0].rate=.99m;
                if(offerVideo)data.video=VideoUser(videoEnabled).video;
                if(offerImages)data.image=new ImageCapabilities{
                    available=true,enabled=imageEnabled,can_submit=imageEnabled,can_poll=false,
                    group_id=14,group_name="测试图片组",mode=imageMode,billing="balance",
                    models=new[]{"gpt-image-2","gpt-image-2.5-flare"},
                    operations=new[]{"generate_image","edit_image","get_image_task"}
                };
                return data;
            }
            internal override void SetVideo(string session,bool enabled){
                Interlocked.Increment(ref videoWrites);
                videoEnabled=enabled;
            }
            internal override void SetImage(string session,bool enabled){
                Interlocked.Increment(ref imageWrites);
                imageEnabled=enabled;
            }
            internal override void Change(string session,long id){
                changes++;
                if(!ignore)tier=id;
                if(loseReply)throw new Notice("connection dropped");
            }
            internal override void CheckAccess(string session){
                if(allowAccess)return;
                unexpected++;throw new InvalidOperationException("unexpected token request");
            }
            internal override void Revoke(string session){
                if(!expectLogout){unexpected++;throw new InvalidOperationException("unexpected revocation");}
                revocations++;
            }
        }
        static void UsageWindow(){
            var home=FolderIn(SourceFolder(),"usage");
            Environment.SetEnvironmentVariable("CODEX_HOME",home);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            IO.SaveSession("awdev_"+new string('a',64));
            var api=new FixtureApi();
            var host=new MainForm();
            int copies=0;
            string number=null;
            var current=host.ConfigureUsageFixture(api,text=>{number=text;copies++;});
            host.ShowInTaskbar=false;
            host.StartPosition=FormStartPosition.Manual;
            host.Location=new System.Drawing.Point(-9000,-9000);
            var view=(WebView2)host.Controls[0];
            Exception fault=null;
            host.Shown+=async (s,e)=>{
                try{
                    for(int i=0;i<100 && view.CoreWebView2==null;i++)await Task.Delay(100);
                    var web=view.CoreWebView2;
                    if(web==null)throw new Exception("WebView2 unavailable");
                    Func<string,Task<string>> click=key=>web.ExecuteScriptAsync("document.getElementById('wl-"+key+"').click()");
                    const string high="document.querySelector(\"#wl-tiers [data-value='25']\")";
                    Func<int,Task> choose=async id=>{
                        await click("details");
                        await web.ExecuteScriptAsync("document.querySelector(\"#wl-tiers [data-value='"+id+"']\").click()");
                    };
                    const string ready="document.querySelector('#wl-usage-status').dataset.state==='ready' && !document.querySelector('#wl-refresh').disabled";
                    await WaitForControl(web,ready);
                    Test(await web.ExecuteScriptAsync("document.querySelector('#wl-money').textContent==='$17.80' && document.querySelectorAll('.wl-tier').length===3")=="true",
                        "native bridge renders only the granted wallet and three tiers");
                    Test(Denied(()=>host.UsageCheckForTest(new Request{action="launch",scope="obsolete"})),
                        "native host rejects an old UI action even with valid credentials");
                    Test(Denied(()=>host.UsageCheckForTest(new Request{action="copy-device",scope="obsolete"})) &&
                        Denied(()=>host.UsageCheckForTest(new Request{action="copy-device",scope=current.Scope,value="foreign"})),
                        "device copy rejects changed scope and does not accept a WebView-provided number");
                    await click("copy-device");
                    await WaitForControl(web,ready+" && document.querySelector('#wl-toast').textContent.includes('已复制本机设备号')");
                    Test(number=="1029" && copies==1 && api.unexpected==0 &&
                        await web.ExecuteScriptAsync("!document.body.textContent.includes('1029')")=="true",
                        "only the decimal device ID goes to the isolated clipboard, never the WebView");
                    const string toggle="document.querySelector('#wl-quick-toggle')";
                    const string dialog="document.querySelector('#wl-dialog').open";
                    const string imageReady=ready+" && !document.querySelector('#wl-image').hidden && !"+toggle+".disabled";
                    var originalScope=current.Scope;
                    var originalSession=IO.HashFile(IO.SessionFile);
                    string imageConfig=Path.Combine(home,"config.toml");
                    Func<string> configStamp=()=>File.Exists(imageConfig)?IO.HashFile(imageConfig):null;
                    var originalConfig=configStamp();
                    Test(await web.ExecuteScriptAsync("document.querySelector('#wl-image').hidden")=="true",
                        "legacy device status hides image controls");
                    api.offerImages=true;
                    api.imageMode="async";
                    await click("refresh");
                    await WaitForControl(web,ready+" && document.querySelector('#wl-image-issue').textContent.includes('升级') && "+toggle+".disabled");
                    Test(api.imageWrites==0 && current.CanLaunch,"legacy image gateway blocks image activation but preserves chat");
                    api.imageMode="local";
                    await click("refresh");
                    await WaitForControl(web,imageReady+" && "+toggle+".getAttribute('aria-checked')==='true'");
                    Test(api.imageWrites==0 && current.Scope!=originalScope &&
                        await web.ExecuteScriptAsync("document.querySelectorAll('#wl-image-model button').length===3")=="true",
                        "native status exposes only auto and the two offered image models without provisioning");
                    foreach(var action in new[]{"image-enable","image-confirm","image-model","image-disable"})
                        Test(Denied(()=>host.UsageCheckForTest(new Request{action=action,scope=originalScope})),
                            "image action rejects an obsolete device scope "+action);
                    await click("quick-toggle");
                    await WaitForControl(web,imageReady+" && "+toggle+".getAttribute('aria-checked')==='false'");
                    await click("refresh");
                    await WaitForControl(web,imageReady+" && "+toggle+".getAttribute('aria-checked')==='false'");
                    Test(!ImagePreference.DefaultOn(current.Data,home) && api.imageWrites==0 && configStamp()==originalConfig,
                        "opting out before first launch persists without creating an image key or touching Codex");
                    await click("quick-toggle");
                    await WaitForControl(web,dialog+" && document.querySelector('#wl-detail').textContent.includes('测试图片组')"+
                        " && document.querySelector('#wl-detail').textContent.includes('无法找回')");
                    await click("stay");
                    await WaitForControl(web,"!"+dialog);
                    Test(!api.imageEnabled && api.imageWrites==0 &&
                        ImagePreference.Read(current.Data,IO.ReadSession(),home)==null,
                        "cancelling image consent leaves the device and local preference unchanged");
                    var missingHelper=IO.Data(Path.Combine("ImageMcp","v0.3.0-"+new string('e',64),"WhaleImageMcp.exe"));
                    File.WriteAllText(imageConfig,ImageMcpConfig.Plan("# previous install\n",missingHelper),IO.Utf8);
                    originalConfig=configStamp();
                    await click("quick-toggle");
                    await WaitForControl(web,dialog);
                    await click("accept");
                    await WaitForControl(web,imageReady+" && "+toggle+".getAttribute('aria-checked')==='true'");
                    var preference=ImagePreference.Read(current.Data,IO.ReadSession(),home);
                    Test(api.imageEnabled && api.imageWrites==1 && preference!=null && preference.model=="" &&
                        configStamp()==originalConfig && !File.Exists(missingHelper) &&
                        current.Data.image.enabled && !ImageRegistration.Applied(home,preference),
                        "reinstall toggle saves auto once without editing Codex or activating the missing helper");
                    int closed=0;
                    host.RestartProbe=()=>token=>closed++;
                    await click("quick-image");
                    const string flare="document.querySelector(\"#wl-image-model [data-value='gpt-image-2.5-flare']\")";
                    await web.ExecuteScriptAsync(flare+".click()");
                    await WaitForControl(web,dialog+" && document.querySelector('#wl-detail').textContent.includes('生图模型')");
                    await web.ExecuteScriptAsync("document.getElementById('wl-dialog').dispatchEvent(new Event('cancel'))");
                    await WaitForControl(web,imageReady+" && "+flare+".getAttribute('aria-pressed')==='true'");
                    preference=ImagePreference.Read(current.Data,IO.ReadSession(),home);
                    Test(closed==0 && api.imageWrites==1 && preference!=null && preference.model=="gpt-image-2.5-flare",
                        "model selection persists in the encrypted native preference without another enable");
                    api.allowAccess=true;
                    host.RestartProbe=()=>token=>{closed++;throw new Notice("模拟桌面保持运行");};
                    await click("primary");
                    await WaitForControl(web,dialog+" && !!document.querySelector('#wl-dialog[data-restart]')");
                    await click("accept");
                    await WaitForControl(web,imageReady+" && document.getElementById('wl-switch-message').textContent.includes('模拟桌面保持运行')");
                    Test(closed==1 && host.Visible && configStamp()==originalConfig && !SharedConfig.Pending(home),
                        "confirmed restart requests normal close once and leaves UI and config intact when refused");
                    api.allowAccess=false;
                    await click("quick-toggle");
                    await WaitForControl(web,dialog);
                    Test(await web.ExecuteScriptAsync("document.querySelector('#wl-stay').textContent==='取消'")=="true",
                        "dismissing a restart prompt restores normal confirmation controls");
                    await click("accept");
                    await WaitForControl(web,imageReady+" && "+toggle+".getAttribute('aria-checked')==='false'");
                    Test(api.imageWrites==2 && !api.imageEnabled && !current.Data.image.enabled &&
                        ImagePreference.Read(current.Data,IO.ReadSession(),home)==null &&
                        IO.HashFile(IO.SessionFile)==originalSession && api.unexpected==0 && api.changes==0 &&
                        current.CanLaunch && current.Data.group_id==6 && configStamp()==originalConfig,
                        "disable clears only images and leaves chat credentials, tier and Codex config untouched");
                    api.offerVideo=true;
                    await click("refresh");
                    const string videoReady=ready+" && !document.querySelector('#wl-quick-video').hidden && !document.querySelector('#wl-video-toggle').disabled";
                    await WaitForControl(web,videoReady);
                    await click("quick-video");
                    await click("video-toggle");
                    await WaitForControl(web,dialog+" && document.querySelector('#wl-detail').textContent.includes('冻结')");
                    await click("stay");
                    await WaitForControl(web,"!"+dialog);
                    Test(api.videoWrites==0 && !File.Exists(VideoGrant.Choice) &&
                         Denied(()=>host.UsageCheckForTest(new Request{action="video-enable",scope="old"})),
                        "video consent cancellation and stale scope leave device unchanged");
                    await click("video-toggle");
                    await WaitForControl(web,dialog);
                    await click("accept");
                    await WaitForControl(web,dialog+" && !!document.querySelector('#wl-dialog[data-restart]')");
                    await click("stay");
                    await WaitForControl(web,videoReady+" && document.querySelector('#wl-video-toggle').getAttribute('aria-checked')==='true'");
                    Test(api.videoWrites==1 && VideoRegistration.Preference(current.Data,IO.ReadSession(),home)!=null &&
                        api.imageWrites==2 && closed==1 && configStamp()==originalConfig &&
                        IO.HashFile(IO.SessionFile)==originalSession && api.unexpected==0 && api.changes==0,
                        "native bridge persists explicit video consent without altering chat, image or Codex before restart");
                    await click("video-toggle");
                    await WaitForControl(web,dialog);
                    await click("accept");
                    await WaitForControl(web,videoReady+" && document.querySelector('#wl-video-toggle').getAttribute('aria-checked')==='false'");
                    Test(api.videoWrites==2 && !api.videoEnabled && !VideoPolicy.Enabled(current.Data) &&
                        api.imageWrites==2 && current.Data.group_id==6 && configStamp()==originalConfig,
                        "video off is independent from image and tier selection");
                    await click("sheet-close");
                    api.offerVideo=false;
                    api.offerImages=false;
                    host.RestartProbe=null;
                    await click("refresh");
                    await WaitForControl(web,ready+" && document.querySelector('#wl-image').hidden");
                    var previousScope=current.Scope;
                    api.priceChange=true;
                    await choose(25);
                    await WaitForControl(web,ready+" && "+high+".querySelector('strong').textContent.includes('0.99')");
                    Test(api.changes==0 && current.Scope!=previousScope && current.Data.group_id==6,
                        "changed target rate is re-read before a group POST and requires new consent");
                    api.ignore=true;
                    await choose(25);
                    await WaitForControl(web,ready+" && document.querySelector('#wl-toast').textContent.includes('未确认换组')");
                    Test(api.changes==1 && current.Data.group_id==6,"unconfirmed group write displays actual previous group");
                    api.ignore=false;
                    await choose(25);
                    await WaitForControl(web,ready+" && "+high+".getAttribute('aria-pressed')==='true'");
                    Test(api.changes==2 && current.Data.group_id==25 &&
                        await web.ExecuteScriptAsync("document.querySelector('#wl-toast').textContent.includes('下一次请求')")=="true",
                        "group confirmation and next-request message follow real readback");
                    api.loseReply=true;
                    await choose(3);
                    await WaitForControl(web,"document.querySelector('#wl-message').textContent.includes('换组结果未确认')");
                    Test(!current.CanLaunch && current.Data.group_id==25 && api.tier==3,
                        "lost group response never assumes the POST failed or succeeded");
                    api.loseReply=false;
                    await click("refresh");await WaitForControl(web,ready);
                    Test(current.Data.group_id==3 && current.CanLaunch,"next status reconciles the actual group after a lost response");
                    var last=current.Updated;
                    api.offline=true;
                    await click("refresh");
                    await WaitForControl(web,"document.querySelector('#wl-usage-status').dataset.state==='offline'");
                    Test(Denied(()=>host.UsageCheckForTest(new Request{action="copy-device",scope=current.Scope})),
                        "an offline cached device cannot be copied");
                    Test(current.Updated==last && File.Exists(IO.SessionFile) &&
                        await web.ExecuteScriptAsync("document.querySelector('#wl-primary').disabled && document.querySelector('#wl-money').textContent==='$17.80'")=="true",
                        "native offline state keeps prior receipt and disables launch");
                    api.offline=false;
                    current.ReturnFromWebsite();await host.UsagePollForTest(true);
                    await WaitForControl(web,ready);
                    Test(current.Updated>last && current.CanLaunch,"focus after website visit forces a new status request");
                    api.delay=true;
                    await click("refresh");
                    for(int i=0;i<100 && !api.held.WaitOne(0);i++)await Task.Delay(20);
                    if(!api.held.WaitOne(0))throw new Exception("missing delayed poll");
                    await click("direct");
                    await WaitForControl(web,"document.querySelector('#wl-direct').dataset.active==='true' && !document.querySelector('#wl-relay').disabled");
                    Test(Denied(()=>host.UsageCheckForTest(new Request{action="copy-device",scope=current.Scope})) &&
                        await web.ExecuteScriptAsync("document.querySelector('#wl-copy-device').hidden")=="true" && copies==1,
                        "official mode hides the device number action and rejects forged clicks");
                    var reads=api.requests;
                    await host.UsagePollForTest(true);
                    Test(current.Data==null && api.requests==reads,"official mode stays responsive and never polls device usage");
                    IO.SaveSession("awdev_"+new string('b',64));
                    api.delay=false;
                    await click("relay");await WaitForControl(web,ready);
                    var newMarker=IO.HashFile(IO.SessionFile);
                    api.release.Set();await Task.Delay(250);
                    Test(current.Ready && current.Stamp==newMarker && IO.HashFile(IO.SessionFile)==newMarker,
                        "late 401 cannot remove or change a new session");
                    api.failure=401;
                    await click("refresh");
                    await WaitForControl(web,"document.querySelector('#wl-guide-title').textContent.includes('授权已失效')");
                    Test(!File.Exists(IO.SessionFile) && current.Data==null && current.Updated==null &&
                        await web.ExecuteScriptAsync("!document.querySelector('#wl-money').textContent && !document.querySelector('#wl-tiers').childElementCount")=="true",
                        "current authorization rejection clears device and wallet together");
                    File.WriteAllText(IO.SessionFile,"invalid fixture");
                    var count=api.requests;
                    await host.UsagePollForTest(true);
                    Test(api.requests==count && current.Unreadable && File.Exists(IO.SessionFile),
                        "damaged local fixture never contacts the website or deletes the unreadable credential");
                    api.failure=0;
                    api.expectLogout=true;
                    api.offerImages=true;
                    api.imageEnabled=true;
                    var paired="awdev_"+new string('c',64);
                    IO.SaveSession(paired);
                    await host.UsagePollForTest(true);
                    Test(current.Ready && ImageAccount.Enabled(current.Data),
                        "freshly paired test session reloads the device before logout");
                    await WaitForControl(web,imageReady+" && !document.querySelector('#wl-image-choose').hidden");
                    var finalUser=current.Data;
                    await click("image-choose");
                    await WaitForControl(web,dialog+" && document.querySelector('#wl-detail').textContent.includes('沿用')");
                    await click("accept");
                    await WaitForControl(web,imageReady+" && document.querySelector('#wl-image-choose').hidden");
                    Test(api.imageWrites==2 && ImagePreference.Read(finalUser,paired,home)!=null,
                        "an authorized device can confirm local storage without rotating the remote key");
                    using(var image=ImageMcp.Prepare(home,""))image.Bind(finalUser.device_id,finalUser.image.group_id,paired,null);
                    await click("logout");
                    await WaitForControl(web,dialog);
                    await click("accept");
                    await WaitForControl(web,"document.querySelector('#wl-image').hidden && !document.querySelector('#wl-relay').disabled");
                    Test(api.revocations==1 && !File.Exists(IO.SessionFile) &&
                        ImagePreference.Read(finalUser,paired,home)==null &&
                        IO.Utf8.GetString(IO.Unprotect(IO.Data("image-access.dpapi")))=="{}",
                        "confirmed logout clears the image grant and opt-in along with the device session");
                }catch(Exception ex){fault=ex;}
                finally{api.release.Set();host.Close();}
            };
            Application.Run(host);
            if(fault!=null)throw fault;
        }
    }
}
