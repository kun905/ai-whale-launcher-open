// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (c) 2026 AI Whale contributors.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace AIWhale {
    // Only the official app-server can manage sign-in and workspace selection.
    // Its internal identifiers must never be returned through the UI bridge.
    internal sealed partial class CodexAppServer {
        internal sealed class Workspace {
            public string accountId {get;set;}
            public string name {get;set;}
            public bool isDeactivated {get;set;}
        }
        internal sealed class OfficialAccount {
            public string email {get;set;}
            public string sessionId {get;set;}
            public string userId {get;set;}
            public string selectedWorkspaceAccountId {get;set;}
            public Workspace[] workspaces {get;set;}
            internal string Id {
                get {
                    if(String.IsNullOrWhiteSpace(sessionId))throw Unavailable();
                    return IO.Hash(IO.Utf8.GetBytes("AIWhale/Codex/profile/"+sessionId)).Substring(0,32);
                }
            }
            internal Workspace Selected(){
                var available=(workspaces??new Workspace[0]).Where(w=>w!=null && !w.isDeactivated &&
                    !String.IsNullOrWhiteSpace(w.accountId) &&
                    (String.IsNullOrEmpty(selectedWorkspaceAccountId) || w.accountId==selectedWorkspaceAccountId)).ToList();
                return available.Count==1 ? available[0] : null;
            }
        }
        internal class Accounts {
            public string activeSessionId {get;set;}
            public bool supportsChatgptAccountSwitching {get;set;}
            public OfficialAccount[] sessions {get;set;}
            internal OfficialAccount Active(){
                if(String.IsNullOrEmpty(activeSessionId))return null;
                return sessions.FirstOrDefault(a=>a.sessionId==activeSessionId);
            }
        }
        sealed class AddResponse {
            public string type {get;set;}
            public string loginId {get;set;}
            public string authUrl {get;set;}
        }
        sealed class SessionIdentity {
            public Identity account {get;set;}
            public string userId {get;set;}
        }
        sealed class SwitchResponse : Accounts {
            public string login_id {get;set;}
            public string auth_url {get;set;}
        }
        sealed class LoginEvent {
            public string method {get;set;}
            public LoginResult @params {get;set;}
        }
        sealed class LoginResult {
            public string loginId {get;set;}
            public bool success {get;set;}
        }
        internal Accounts ListAccounts(bool singleAccountFallback=false){
            Accounts accounts;
            try {accounts=Call<Accounts>("accountSession/list",new {refreshWorkspaceMetadata=false});}
            catch(Notice){
                if(!singleAccountFallback)throw;
                // Pre-session servers still implement account/read and
                // account/login/start. Never fall back over an active login.
                return new Accounts{sessions=new OfficialAccount[0]};
            }
            if(accounts.sessions==null || accounts.sessions.Any(a=>a==null) ||
                accounts.sessions.Select(a=>a.Id).Distinct().Count()!=accounts.sessions.Length ||
                (!String.IsNullOrEmpty(accounts.activeSessionId) && accounts.Active()==null))throw Unavailable();
            return accounts;
        }
        internal OfficialSummary ReadCurrent(OfficialAccount expected){
            if(expected==null)return ReadAccount();
            var data=Call<SessionIdentity>("account/read",new {refreshToken=false});
            var current=data.account;
            if(current==null || current.type!="chatgpt")return null;
            if((!String.IsNullOrEmpty(expected.userId) && !String.IsNullOrEmpty(data.userId) && expected.userId!=data.userId) ||
                (!String.IsNullOrEmpty(expected.email) && !String.IsNullOrEmpty(current.email) &&
                !String.Equals(expected.email,current.email,StringComparison.OrdinalIgnoreCase)))
                throw new Notice("Codex 当前登录与所选账号不一致。请重新选择官方账号。");
            return OfficialSummary.From(current.email,current.planType,current.workspaceName);
        }
        internal void StartLogin(){
            // A signed-out Codex may report account switching as unavailable.
            // Start a normal browser login only if it cannot displace a login.
            var data=Call<Dictionary<string,object>>("account/read",new {refreshToken=false});
            if(!data.ContainsKey("account") || data["account"]!=null)
                throw new Notice("当前 Codex 已有登录记录。请在 Codex 中确认账号后再添加。");
            var login=Call<AddResponse>("account/login/start",new {type="chatgpt"},30000);
            if(login.type!="chatgpt")throw Unavailable();
            Authorize(login.loginId,login.authUrl);
        }
        internal void AddAccount(){
            var login=Call<AddResponse>("accountSession/add",new {switchToAddedAccount=true},30000);
            Authorize(login.loginId,login.authUrl);
        }
        internal void SwitchAccount(string sessionId,string accountId){
            var result=Call<SwitchResponse>("accountSession/switch",new {sessionId,accountId,allowBrowserLogin=true},30000);
            if(result.login_id!=null || result.auth_url!=null)Authorize(result.login_id,result.auth_url);
            else if(result.sessions==null || result.activeSessionId!=sessionId)throw Unavailable();
        }
        internal static bool OfficialPage(string url){
            Uri page;
            return !String.IsNullOrEmpty(url) && !Regex.IsMatch(url,@"[\s""\\\p{Cc}\p{Cf}]") &&
                Uri.TryCreate(url,UriKind.Absolute,out page) && page.Scheme=="https" && page.IsDefaultPort &&
                page.UserInfo.Length==0 && page.Host=="auth.openai.com" && page.AbsolutePath=="/oauth/authorize";
        }
        readonly Action<string> openAuthorization=OpenBrowser;
        internal CodexAppServer(string cli,string home,CancellationToken token,Action<string> open):this(cli,home,token,true,false,true){
            if(open!=null)openAuthorization=open;
        }
        static void OpenBrowser(string url){
            using(var browser=Process.Start(new ProcessStartInfo(url){UseShellExecute=true})){}
        }
        void Authorize(string loginId,string url){
            if(String.IsNullOrWhiteSpace(loginId))throw Unavailable();
            bool complete=false;
            try {
                cancellation.ThrowIfCancellationRequested();
                if(!OfficialPage(url))throw new Notice("无法确认官方授权页地址。请更新 Codex 后重试。");
                try {openAuthorization(url);}
                catch{throw new Notice("无法打开官方授权页，请检查系统默认浏览器。");}
                var elapsed=Stopwatch.StartNew();
                while(elapsed.Elapsed.TotalSeconds<300) {
                    cancellation.ThrowIfCancellationRequested();
                    var line=process.StandardOutput.ReadLineAsync();
                    while(!line.Wait(100,cancellation)){
                        if(elapsed.Elapsed.TotalSeconds>=300)throw new Notice("官方授权已超时，请再次登录。");
                    }
                    if(line.Result==null || line.Result.Length>1024*1024)throw Unavailable();
                    var msg=IO.Parse<LoginEvent>(line.Result);
                    if(msg==null || msg.method!="account/login/completed" || msg.@params==null ||
                        msg.@params.loginId!=loginId)continue;
                    complete=true;
                    if(!msg.@params.success)throw new Notice("官方授权未完成，请重新登录。");
                    return;
                }
                throw new Notice("官方授权已超时，请再次登录。");
            }finally{
                if(!complete)try{
                    Write(new {id=++sequence,method="account/login/cancel",@params=new {loginId}});
                }catch{}
            }
        }
    }

    internal static class SharedAuth {
        internal sealed class Snapshot {
            public List<Profile> profiles=new List<Profile>();
            public OfficialSummary current;
            public string activeId="";
        }
        sealed class Label {
            public string name {get;set;}
            public bool hidden {get;set;}
        }
        static readonly object gate=new object();
        static string LabelFile { get {return IO.Data("official-labels.dpapi");} }
        static bool Valid(string id){return Regex.IsMatch(id??"",@"\A[0-9a-f]{32}\z");}
        static string Title(string value){
            string name=(value??"").Trim();
            if(name.Length>28 || Regex.IsMatch(name,@"[@\p{Cc}\p{Cf}]"))
                throw new Notice("请输入 28 字以内的账号备注，请勿填写邮箱。");
            return name;
        }
        static Dictionary<string,Label> Labels(){
            lock(gate){
                if(!File.Exists(LabelFile))return new Dictionary<string,Label>();
                try {
                    var items=IO.Parse<Dictionary<string,Label>>(IO.Utf8.GetString(IO.Unprotect(LabelFile)));
                    if(items!=null && items.All(p=>Valid(p.Key) && p.Value!=null && Title(p.Value.name)==p.Value.name))return items;
                }catch{}
                throw new Notice("无法打开本机账号备注，请检查当前 Windows 账号。");
            }
        }
        static void Save(string id,string name,bool hidden){
            if(!Valid(id))throw new Notice("请选择已有的官方账号。");
            lock(gate){
                var items=Labels();
                Label label;
                if(!items.TryGetValue(id,out label))items[id]=label=new Label{name=""};
                if(!String.IsNullOrEmpty(name))label.name=name;
                label.hidden=hidden;
                IO.Protect(LabelFile,IO.Utf8.GetBytes(IO.Serialize(items)));
            }
        }
        internal static void Rename(string id,string name){
            name=Title(name);
            if(name.Length==0)throw new Notice("请输入账号备注。");
            Save(id,name,false);
        }
        internal static void Hide(string id){Save(id,null,true);}
        internal static Snapshot Profiles(CodexAppServer.Accounts accounts,OfficialSummary current){
            var result=new Snapshot{current=current};
            var labels=Labels();
            foreach(var item in accounts.sessions){
                var id=item.Id;
                var workspace=item.Selected();
                var summary=OfficialSummary.From(item.email,null,workspace==null?null:workspace.name);
                if(item.sessionId==accounts.activeSessionId){
                    result.activeId=id;
                    if(current!=null)summary=current;
                }
                Label label;
                if(labels.TryGetValue(id,out label) && label.hidden)continue;
                var name=label==null || label.name.Length==0 ? "官方账号 "+id.Substring(0,6) : label.name;
                result.profiles.Add(new Profile{id=id,title=name,summary=summary});
            }
            return result;
        }
        internal static Snapshot List(string cli,string home,CancellationToken cancel){
            using(var client=new CodexAppServer(cli,home,cancel,(Action<string>)null)){
                var accounts=client.ListAccounts(true);
                return Profiles(accounts,client.ReadCurrent(accounts.Active()));
            }
        }
        internal static void Verify(CodexAppServer.Accounts accounts,string id,string workspace,OfficialSummary current){
            var active=accounts.Active();
            if(current==null || active==null || active.Id!=id ||
                (workspace!=null && (active.Selected()==null || active.Selected().accountId!=workspace)))
                throw new Notice("未能确认所选官方账号或工作区，已停止启动。请在 Codex 中核对。");
        }
        internal static OfficialSummary Select(string cli,string home,string id,CancellationToken cancel){
            using(var client=new CodexAppServer(cli,home,cancel,(Action<string>)null)){
                if(id=="")return RequireCurrent(client.ReadAccount());
                Label label;
                if(!Valid(id) || (Labels().TryGetValue(id,out label) && label.hidden))
                    throw new Notice("请重新选择官方账号。");
                var accounts=client.ListAccounts();
                var item=accounts.sessions.FirstOrDefault(a=>a.Id==id);
                if(item==null)throw new Notice("该官方账号不在本机登录列表中，请重新添加。");
                var selected=item.Selected();
                if(item.sessionId!=accounts.activeSessionId){
                    if(!accounts.supportsChatgptAccountSwitching)
                        throw new Notice("当前 Codex 不支持切换账号，请先更新。");
                    if(selected==null)throw new Notice("请先在 Codex 中为此账号选择工作区。");
                    client.SwitchAccount(item.sessionId,selected.accountId);
                }
                var after=client.ListAccounts();
                var current=client.ReadCurrent(after.Active());
                Verify(after,id,selected==null?null:selected.accountId,current);
                return current;
            }
        }
        static OfficialSummary RequireCurrent(OfficialSummary current){
            if(current==null)throw new Notice("请先登录官方账号。");
            return current;
        }
        internal static string Login(string cli,string home,string title,CancellationToken cancel){
            return Login(cli,home,title,cancel,null);
        }
        internal static string Login(string cli,string home,string title,CancellationToken cancel,Action<string> open){
            title=Title(title);
            using(var client=new CodexAppServer(cli,home,cancel,open)){
                var before=client.ListAccounts(true);
                bool first=before.sessions.Length==0 && String.IsNullOrEmpty(before.activeSessionId);
                if(first)client.StartLogin();
                else {
                    if(!before.supportsChatgptAccountSwitching)
                        throw new Notice("当前 Codex 未启用多账号登录，请更新桌面端后再添加账号。");
                    client.AddAccount();
                }
                var after=client.ListAccounts(first);
                var active=after.Active();
                RequireCurrent(client.ReadCurrent(active));
                // Single-account versions can confirm a successful login via
                // account/read without assigning a switchable session ID.
                if(first && after.sessions.Length==0 && String.IsNullOrEmpty(after.activeSessionId) &&
                    !after.supportsChatgptAccountSwitching)return "";
                if(active==null || after.sessions.Any(s=>s.sessionId!=active.sessionId &&
                    !before.sessions.Any(b=>b.sessionId==s.sessionId)))
                    throw new Notice("无法确认新登录的官方账号，请在 Codex 中核对。");
                cancel.ThrowIfCancellationRequested();
                Save(active.Id,title,false);
                return active.Id;
            }
        }
    }
}
