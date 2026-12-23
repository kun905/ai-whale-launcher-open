// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace AIWhale {
    internal static partial class Suite {
        const string MockAuthorization="https://auth.openai.com/oauth/authorize?state=mock";

        // A disposable app-server double. No browser, auth files or network.
        static int SimulatedSharedAccount(string home){
            string scenario=File.ReadAllText(Path.Combine(home,"shared-auth.case"));
            bool single=scenario=="single" || scenario=="old" || scenario=="missing";
            bool first=single || scenario=="first" || scenario=="failed" || scenario=="cancel" ||
                scenario=="unsafe" || scenario=="existing";
            bool complete=false;
            bool matchingEmail=new[]{"twins","twins-active","moved","routing","new-user"}.Contains(scenario);
            string current=first?null:scenario=="twins-active"?"two":"one";
            Func<string,string> email=name=>matchingEmail?"same@example.org":"account-"+name+"@example.org";
            Func<string,string> user=name=>scenario=="new-user" && name=="two"?"replacement":
                matchingEmail?"same-user":"user-"+name;
            Func<string,string> workspace=name=>scenario=="moved" && name=="two"?"workspace-changed":"workspace-"+name;
            Func<string,string> display=name=>matchingEmail?"Shared title":"Team "+name;
            Func<string,object> makeSession=name=>new {
                sessionId="session-"+name,userId=user(name),email=email(name),
                isActive=scenario=="inconsistent" || name==current,
                selectedWorkspaceAccountId=scenario=="unbound"?null:scenario=="workspace" && current=="two"?"unexpected":workspace(name),
                workspaces=new[]{new {accountId=workspace(name),name=display(name),
                    isDeactivated=scenario=="inactive" && name=="two",
                    canAccessWithSession=scenario!="inaccessible" || name!="two"}}
            };
            string line;
            while((line=Console.ReadLine())!=null){
                var data=IO.Parse<Dictionary<string,object>>(line);
                string method=(string)data["method"];
                if(method=="initialized")continue;
                object id=data["id"];
                Action<object> reply=result=>Console.WriteLine(IO.Serialize(new {id,result}));
                if(method=="initialize"){
                    if(!line.Contains("\"experimentalApi\":true"))return 8;
                    reply(new {codexHome=home});
                }else if(method=="account/read"){
                    if(!line.Contains("\"refreshToken\":false"))return 9;
                    if(scenario=="existing")reply(new {account=new {type="apiKey"}});
                    else if(scenario=="malformed")reply(new {requiresOpenaiAuth=true});
                    else if(current==null || scenario=="logout")reply(new {account=(object)null});
                    else if(scenario.StartsWith("legacy"))reply(new {account=new {type="chatgpt",planType="plus",
                        email=scenario=="legacy"?"abcdef12@example.org":"abchanged12@example.org",workspaceName="Team"}});
                    else if(scenario=="anonymous")reply(new {account=new {type="chatgpt"}});
                    else reply(new {account=new {type="chatgpt",planType="plus",email=email(current),
                        workspaceName=display(current)},userId=scenario=="mismatch"?"different":user(current),
                        workspaceRouting=new {chatgptAccountId=scenario=="unbound"?null:
                            scenario=="routing" && current=="two"?"workspace-one":workspace(current)}});
                }else if(method=="accountSession/list"){
                    if(!line.Contains("\"refreshWorkspaceMetadata\":false"))return 10;
                    if(scenario=="rpc-failure"){
                        Console.WriteLine(IO.Serialize(new {id,error=new {code=-32603}}));
                    }else if(scenario=="missing" || scenario.StartsWith("legacy")){
                        Console.WriteLine(IO.Serialize(new {id,error=new {code=-32601}}));
                    }else if(scenario=="old")reply(new {sessions=new object[0]});
                    else {
                        var sessions=new List<object>();
                        if(!single && current!=null){
                            sessions.Add(makeSession("one"));
                            if(!first && (complete || (scenario!="add" && scenario!="stale")))sessions.Add(makeSession("two"));
                        }
                        reply(new {sessions,activeSessionId=single || current==null?null:"session-"+current,
                            supportsChatgptAccountSwitching=!single && current!=null && scenario!="disabled"});
                    }
                }else if(method=="account/login/start" || method=="accountSession/add"){
                    if(first ? method!="account/login/start" || !line.Contains("\"type\":\"chatgpt\"")
                        : method!="accountSession/add" || !line.Contains("\"switchToAddedAccount\":true"))return 11;
                    string page=scenario=="unsafe"?"https://example.org/":MockAuthorization;
                    if(first)reply(new {type="chatgpt",loginId="expected",authUrl=page});
                    else reply(new {loginId="expected",authUrl=page});
                    if(scenario=="cancel" || scenario=="unsafe")continue;
                    Console.WriteLine(IO.Serialize(new {method="account/login/completed",@params=new {loginId="other",success=true}}));
                    complete=scenario!="failed";
                    current=first || scenario=="stale"?"one":"two";
                    Console.WriteLine(IO.Serialize(new {method="account/login/completed",@params=new {loginId="expected",success=complete}}));
                }else if(method=="account/login/cancel" && line.Contains("\"loginId\":\"expected\"")){
                    File.WriteAllText(Path.Combine(home,scenario=="relogin"?"switch-cancelled":"cancelled"),"");
                    return 0;
                }else if(method=="accountSession/switch"){
                    if(scenario=="moved" || scenario=="new-user")File.WriteAllText(Path.Combine(home,"unexpected-switch"),"");
                    if(!line.Contains("\"sessionId\":\"session-two\"") || !line.Contains("\"accountId\":\"workspace-two\"") ||
                        !line.Contains("\"allowBrowserLogin\":true"))return 12;
                    if(scenario=="relogin"){
                        reply(new {login_id="expected",auth_url=MockAuthorization});
                        continue;
                    }
                    if(scenario!="wrong")current="two";
                    reply(new {activeSessionId="session-two",sessions=new[]{makeSession("one"),makeSession("two")}});
                }else return 13;
            }
            return 0;
        }

        static void SharedAccounts(StoreApp desktop){
            var cancel=CancellationToken.None;
            string stub=Application.ExecutablePath;
            string home=IO.Data("shared-auth");
            Directory.CreateDirectory(home);
            Action<string> scenario=value=>File.WriteAllText(Path.Combine(home,"shared-auth.case"),value);
            int opened=0;
            Action<string> browser=url=>{if(url!=MockAuthorization)throw new Exception();opened++;};
            Test(CodexAppServer.OfficialPage(MockAuthorization) && new[]{"http://auth.openai.com/oauth/authorize",
                "https://auth.openai.com.evil.example/oauth/authorize","https://user@auth.openai.com/oauth/authorize",
                "https://auth.openai.com:444/oauth/authorize","https://auth.openai.com/logout",MockAuthorization+"\n"}
                .All(url=>!CodexAppServer.OfficialPage(url)),"only the official browser authorization endpoint");
            foreach(string kind in new[]{"old","single","missing"}){
                scenario(kind);
                Test(SharedAuth.Login(stub,home,"",cancel,browser)=="" && !File.Exists(IO.Data("official-labels.dpapi")),
                    "first browser login with no switchable sessions: "+kind);
            }
            scenario("first");
            var one=SharedAuth.Login(stub,home,"Personal",cancel,browser);
            scenario("add");
            var two=SharedAuth.Login(stub,home,"Office",cancel,browser);
            Test(opened==5 && one.Length==32 && two.Length==32 && one!=two,"browser login and add return distinct local IDs");
            scenario("list");
            var snapshot=SharedAuth.List(stub,home,cancel);
            var output=IO.Serialize(snapshot);
            Test(snapshot.current.plan=="Plus" && snapshot.activeId==one && snapshot.profiles.Count==2 &&
                snapshot.profiles[1].title=="Office" && !output.Contains("session-") && !output.Contains("user-") &&
                !output.Contains("account-") && !output.Contains("workspace-"),"only masked summaries and local IDs reach the UI");
            Test(SharedAuth.Select(stub,home,"",cancel).workspace=="Team one" &&
                SharedAuth.Select(stub,home,two,cancel).workspace=="Team two","follow current login or verify selected account and workspace");
            scenario("relogin");
            using(var stop=new CancellationTokenSource()){
                bool cancelled=false;
                try{SharedAuth.Select(stub,home,two,snapshot.ExpectedFor(two),stop.Token,()=>stop.Cancel(),browser);}
                catch(OperationCanceledException){cancelled=true;}
                Test(cancelled && opened==5 && File.Exists(Path.Combine(home,"switch-cancelled")),
                    "cancel browser reauthorization from account switching without opening a live login");
            }
            scenario("twins");
            var twins=SharedAuth.List(stub,home,cancel);
            var pending=twins.ExpectedFor(two);
            Test(twins.supportsSwitching && !twins.singleAccount && pending.CanResume &&
                SharedAuth.Matches(twins,twins.ExpectedFor("")) && !SharedAuth.Matches(twins,pending) &&
                SharedAuth.Available(twins,two,pending) && twins.profiles[0].summary.email==twins.profiles[1].summary.email &&
                twins.profiles[0].summary.workspace==twins.profiles[1].summary.workspace,
                "identical visible email and workspace title cannot substitute for the active workspace");
            Test(SharedAuth.Select(stub,home,two,pending,cancel).workspace=="Shared title",
                "select by stable session and workspace despite matching display labels");
            scenario("twins-active");
            Test(SharedAuth.Matches(SharedAuth.List(stub,home,cancel),pending),
                "independent app-server read confirms the requested workspace");
            foreach(var changed in new[]{"moved","new-user"}){
                scenario(changed);
                Test(!SharedAuth.Available(SharedAuth.List(stub,home,cancel),two,pending) &&
                    Denied(()=>SharedAuth.Select(stub,home,two,pending,cancel)) && !File.Exists(Path.Combine(home,"unexpected-switch")),
                    "refuse changed account or workspace before sending any switch: "+changed);
            }
            scenario("routing");
            Test(Denied(()=>SharedAuth.Select(stub,home,two,pending,cancel)),
                "account/read routing mismatch blocks continuation even if the session list claims success");
            scenario("unbound");
            var unbound=SharedAuth.List(stub,home,cancel);
            Test(unbound.current!=null && !unbound.ExpectedFor("").CanResume &&
                !SharedAuth.Matches(unbound,snapshot.ExpectedFor("")),
                "one available workspace is not proof of the selected workspace");
            scenario("logout");
            var loggedOut=SharedAuth.List(stub,home,cancel);
            Test(loggedOut.current==null && loggedOut.activeId=="" && loggedOut.profiles.Count==0 && !loggedOut.singleAccount &&
                !SharedAuth.Matches(loggedOut,snapshot.ExpectedFor("")) && Denied(()=>SharedAuth.Select(stub,home,one,cancel)),
                "logout clears active and pending identities despite cached sessions");
            foreach(var unknown in new[]{"rpc-failure","anonymous","inconsistent","malformed"}){
                scenario(unknown);
                Test(Denied(()=>SharedAuth.List(stub,home,cancel)),"inconsistent login is not a legacy account: "+unknown);
            }
            foreach(var unusable in new[]{"inactive","inaccessible"}){
                scenario(unusable);
                Test(SharedAuth.List(stub,home,cancel).ExpectedFor(two)==null && Denied(()=>SharedAuth.Select(stub,home,two,cancel)),
                    "cannot select an unavailable workspace: "+unusable);
            }
            scenario("legacy");
            var legacy=SharedAuth.List(stub,home,cancel);
            var bound=legacy.ExpectedFor("");
            Test(legacy.singleAccount && !legacy.supportsSwitching && legacy.profiles.Count==0 && bound!=null &&
                !bound.CanResume && SharedAuth.Select(stub,home,"",bound,cancel).plan=="Plus",
                "legacy account/read can confirm normal launch, no inferred workspace or account switching");
            scenario("legacy-replaced");
            var replaced=SharedAuth.List(stub,home,cancel);
            Test(legacy.current.email==replaced.current.email && !SharedAuth.Matches(replaced,bound) &&
                Denied(()=>SharedAuth.Select(stub,home,"",bound,cancel)),
                "matching masked email cannot conceal a changed legacy login");
            Test(IO.Serialize(pending)=="{}" && !IO.Serialize(twins).Contains("same@example.org") &&
                !IO.Serialize(twins).Contains("workspace-two") && !IO.Serialize(twins).Contains("same-user") &&
                !IO.Serialize(twins).Contains("session-two"),"no identity evidence in bridge JSON");
            scenario("wrong");
            Test(Denied(()=>SharedAuth.Select(stub,home,two,cancel)),"refuse stale session after reported switch");
            scenario("workspace");
            Test(Denied(()=>SharedAuth.Select(stub,home,two,cancel)),"refuse different workspace after switching");
            scenario("mismatch");
            Test(Denied(()=>SharedAuth.Select(stub,home,two,cancel)),"refuse different current ChatGPT identity");
            scenario("disabled");
            var limited=SharedAuth.List(stub,home,cancel);
            Test(limited.singleAccount && !limited.supportsSwitching && limited.profiles.Count==1 &&
                SharedAuth.Select(stub,home,one,cancel).workspace=="Team one" &&
                Denied(()=>SharedAuth.Select(stub,home,two,cancel)) && Denied(()=>SharedAuth.Login(stub,home,"",cancel,browser)),
                "older Codex keeps active account without replacing it");
            scenario("existing");
            Test(Denied(()=>SharedAuth.Login(stub,home,"",cancel,browser)) && opened==5,"never replace an existing non-ChatGPT login");
            scenario("failed");
            Test(Denied(()=>SharedAuth.Login(stub,home,"",cancel,browser)) && opened==6,"ignore unrelated login success");
            scenario("unsafe");
            Test(Denied(()=>SharedAuth.Login(stub,home,"",cancel,browser)) && opened==6 && File.Exists(Path.Combine(home,"cancelled")),
                "reject and cancel unexpected browser destination");
            File.Delete(Path.Combine(home,"cancelled"));
            scenario("cancel");
            using(var stop=new CancellationTokenSource()){
                bool cancelled=false;
                try{SharedAuth.Login(stub,home,"",stop.Token,url=>stop.Cancel());}
                catch(OperationCanceledException){cancelled=true;}
                Test(cancelled && File.Exists(Path.Combine(home,"cancelled")),"cancel the pending official authorization");
            }
            scenario("stale");
            Test(Denied(()=>SharedAuth.Login(stub,home,"Do not save",cancel,browser)),
                "do not relabel previous account when added session was not activated");
            scenario("list");
            SharedAuth.Rename(two," Work ");
            Test(SharedAuth.List(stub,home,cancel).profiles[1].title=="Work" && Denied(()=>SharedAuth.Rename(two,"email@example.org")) &&
                Denied(()=>SharedAuth.Rename(one,new string('a',29))),"validate and persist local account names");
            SharedAuth.Hide(two);
            Test(SharedAuth.List(stub,home,cancel).profiles.Count==1 && Denied(()=>SharedAuth.Select(stub,home,two,cancel)),
                "hidden login cannot be selected from stale UI");
            scenario("add");
            Test(SharedAuth.Login(stub,home,"",cancel,browser)==two,"adding the same account unhides it");
            scenario("list");
            Test(SharedAuth.List(stub,home,cancel).profiles[1].title=="Work","preserve previous local name");
            if(desktop!=null && File.Exists(desktop.CLI)){
                string empty=IO.Data("empty-official");
                Directory.CreateDirectory(empty);
                var clean=SharedAuth.List(desktop.CLI,empty,cancel);
                Test(clean.current==null && clean.profiles.Count==0,"real CLI lists fresh isolated home without starting login");
            }
        }
    }
}
