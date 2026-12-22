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
            string current=first?null:"one";
            Func<string,object> makeSession=name=>new {
                sessionId="session-"+name,userId="user-"+name,email="account-"+name+"@example.org",
                selectedWorkspaceAccountId=scenario=="workspace" && current=="two"?"unexpected":"workspace-"+name,
                workspaces=new[]{new {accountId="workspace-"+name,name="Team "+name}}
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
                    else if(current==null)reply(new {account=(object)null});
                    else reply(new {account=new {type="chatgpt",planType="plus",email="account-"+current+"@example.org",
                        workspaceName="Team "+current},userId=scenario=="mismatch"?"different":"user-"+current});
                }else if(method=="accountSession/list"){
                    if(!line.Contains("\"refreshWorkspaceMetadata\":false"))return 10;
                    if(scenario=="missing"){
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
                    File.WriteAllText(Path.Combine(home,"cancelled"),"");
                    return 0;
                }else if(method=="accountSession/switch"){
                    if(!line.Contains("\"sessionId\":\"session-two\"") || !line.Contains("\"accountId\":\"workspace-two\"") ||
                        !line.Contains("\"allowBrowserLogin\":true"))return 12;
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
            scenario("wrong");
            Test(Denied(()=>SharedAuth.Select(stub,home,two,cancel)),"refuse stale session after reported switch");
            scenario("workspace");
            Test(Denied(()=>SharedAuth.Select(stub,home,two,cancel)),"refuse different workspace after switching");
            scenario("mismatch");
            Test(Denied(()=>SharedAuth.Select(stub,home,two,cancel)),"refuse different current ChatGPT identity");
            scenario("disabled");
            Test(SharedAuth.Select(stub,home,one,cancel).workspace=="Team one" &&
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
