using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Text.RegularExpressions;
using System.Globalization;

namespace AIWhale {
    // AGPL-3.0-only. Port of maskToken/maskEmail from BigPizzaV3,
    // CodexPlusPlus 52538d9, apps/codex-plus-manager/src/gateway-model.ts.
    // 2026-12-19: mask before writing preferences or sending a UI message.
    internal sealed class OfficialSummary {
        public string email {get;set;}
        public string plan {get;set;}
        public string workspace {get;set;}
        internal static string NormalizeEmail(string value){
            if(String.IsNullOrWhiteSpace(value) || value.Length>254 ||
                !Regex.IsMatch(value,@"\A[^\s@\p{Cc}\p{Cf}]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\z"))return "";
            return value.ToLowerInvariant();
        }
        static string MaskToken(string value){
            var parts=StringInfo.ParseCombiningCharacters(value);
            if(parts.Length==0)return "";
            if(parts.Length<=4)return value.Substring(0,parts.Length==1?value.Length:parts[1])+"***";
            return value.Substring(0,parts[2])+"****"+value.Substring(parts[parts.Length-2]);
        }
        internal static string MaskEmail(string value){
            if(NormalizeEmail(value)=="")return "";
            int at=value.IndexOf('@');
            return MaskToken(value.Substring(0,at))+value.Substring(at);
        }
        internal static OfficialSummary From(string email,string planType,string workspace){
            string plan;
            switch((planType??"").ToLowerInvariant()){
                case "free":plan="Free";break;
                case "plus":plan="Plus";break;
                case "pro":plan="Pro";break;
                case "prolite":plan="Pro Lite";break;
                case "promax":plan="Pro Max";break;
                case "go":plan="Go";break;
                case "team":plan="Team";break;
                case "business":case "self_serve_business_prolite":case "self_serve_business_usage_based":plan="Business";break;
                case "enterprise":case "ent26":case "enterprise_cbp_automation":case "enterprise_cbp_usage_based":plan="Enterprise";break;
                case "edu":plan="Edu";break;
                case "edu_plus":plan="Edu Plus";break;
                case "edu_pro":plan="Edu Pro";break;
                default:plan="";break;
            }
            string clean=Regex.Replace(workspace??"",@"[\p{Cc}\p{Cf}]","").Trim();
            if(clean.Length>42 || clean.Contains("@"))clean="";
            return new OfficialSummary{email=MaskEmail(email),plan=plan,workspace=clean};
        }
    }
    // Only Codex handles browser authorization and local ChatGPT credentials.
    // The bridge receives a masked summary, never CLI output or callback data.
    internal static class Official {
        internal static OfficialSummary Describe(string cli,string home,CancellationToken cancel){
            // The optional profile view must not turn a successful CLI login
            // into an error on an older build without this RPC.
            try {
                using(var client=new CodexAppServer(cli,home,cancel))return client.ReadAccount();
            }catch(OperationCanceledException){throw;}
            catch(Exception){return null;}
        }
        internal static bool SignedIn(int exitCode,string status) {
            return exitCode==0 && Regex.IsMatch(status??"", @"(?im)^\s*Logged in (?:using|with) ChatGPT(?:\s|$)");
        }
        static bool Run(string cli,string home,bool login,CancellationToken cancel,int seconds) {
            cancel.ThrowIfCancellationRequested();
            if(!File.Exists(cli))throw new Notice("请先安装或更新 Codex 桌面端。");
            var info=StoreApp.Isolated(cli,login?"login":"login status",home);
            info.CreateNoWindow=true;
            info.RedirectStandardOutput=info.RedirectStandardError=info.RedirectStandardInput=true;
            using(var p=new Process{StartInfo=info}) {
                int confirmed=0;
                DataReceivedEventHandler read=(s,e)=>{
                    if(!login && e.Data!=null && SignedIn(0,e.Data))Interlocked.Exchange(ref confirmed,1);
                };
                p.OutputDataReceived+=read;
                p.ErrorDataReceived+=read;
                p.Start();
                p.StandardInput.Close();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                try {
                    var elapsed=Stopwatch.StartNew();
                    while(!p.WaitForExit(200)){
                        cancel.ThrowIfCancellationRequested();
                        if(elapsed.Elapsed.TotalSeconds>seconds)
                            throw new Notice(login?"官方授权已超时，请再次登录。":"无法确认官方登录状态，请更新 Codex 后重试。");
                    }
                    p.WaitForExit();
                    cancel.ThrowIfCancellationRequested();
                    return p.ExitCode==0 && (login || confirmed==1);
                } finally {
                    // Only the child login command we started, never the user's desktop app.
                    if(!p.HasExited)try{p.Kill();p.WaitForExit(2000);}catch{}
                }
            }
        }
        internal static bool Status(string cli,string home,CancellationToken cancel) {
            Provider.PrepareHome(home,false);
            return Run(cli,home,false,cancel,15);
        }
        internal static void Login(string cli,string home,CancellationToken cancel,int timeoutSeconds=300) {
            Provider.PrepareHome(home,false);
            if(!Run(cli,home,true,cancel,timeoutSeconds) || !Run(cli,home,false,cancel,15))
                throw new Notice("官方登录未完成。请允许默认浏览器打开登录页，完成授权后重试。");
        }
    }
}
