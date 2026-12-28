// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace AIWhale {
    // A one-shot conversation with the launcher's own new desktop process.
    // No network port, cookie access, persistent profile edits or reloads.
    internal sealed partial class OfflineChinese {
        readonly LocaleChild child;
        readonly Stopwatch clock=Stopwatch.StartNew();
        // Give a slow renderer time to finish loading translations after
        // finding the local page. Keep missing / unresponsive targets bounded.
        const int DiscoveryLimit=16000,Limit=26000,MaxRequests=198;
        const string Check="location.protocol==='app:' && location.host==='-' && window===window.top && "+
            "window[Symbol.for('aiwhale.offline-zh.v1')]?.ready===true && document.documentElement?.lang==='zh-CN'";
        int seq;
        string session;

        OfflineChinese(LocaleChild peer){child=peer;}
        internal static bool Supported(StoreApp app){
            try {
                if(app==null || !String.Equals(Path.GetFileName(app.PathName),"ChatGPT.exe",StringComparison.OrdinalIgnoreCase))return false;
                var archive=new FileInfo(Path.Combine(Path.GetDirectoryName(app.PathName),"resources","webview.asar"));
                return archive.Exists && archive.Length>0 && (archive.Attributes&FileAttributes.ReparsePoint)==0;
            }catch{return false;}
        }
        internal static bool LocalPage(string type,string url){
            return type=="page" && url!=null && url.StartsWith("app://-/",StringComparison.Ordinal);
        }
        internal static string SinglePage(JArray targets){
            bool invalid;
            return SinglePage(targets,out invalid);
        }
        static string SinglePage(JArray targets,out bool invalid){
            string id=null;
            invalid=true;
            if(targets==null || targets.Count>128)return null;
            foreach(var t in targets){
                if(!(t is JObject))return null;
                if(!LocalPage((string)t["type"],(string)t["url"]))continue;
                if(id!=null || !Regex.IsMatch((string)t["targetId"]??"","\\A[a-fA-F0-9]{32}\\z"))return null;
                id=(string)t["targetId"];
            }
            invalid=false;
            return id;
        }
        JObject Send(string method,object parameters,bool toPage,bool cleanup=false){
            if(cleanup){
                if(seq>=MaxRequests+2)throw new TimeoutException();
            }else if(clock.ElapsedMilliseconds>=Limit || seq>=MaxRequests)throw new TimeoutException();
            var id=++seq;
            child.WriteFrame(toPage?IO.Serialize(new {id,method,@params=parameters,sessionId=session}):
                IO.Serialize(new {id,method,@params=parameters}));
            // Reserve two short cleanup exchanges even after the normal
            // deadline / message budget has been exhausted.
            int until=cleanup?(int)clock.ElapsedMilliseconds+400:
                Math.Min(Limit,(int)clock.ElapsedMilliseconds+(id==1?11000:3000));
            while(true){
                // Discard unrelated lifecycle notifications and never persist response data.
                var msg=JObject.Parse(child.ReadFrame(clock,until));
                if((int?)msg["id"]!=id || (string)msg["sessionId"]!=(toPage?session:null))continue;
                return msg["result"] as JObject;
            }
        }
        bool Apply(){
            var script=IO.Utf8.GetString(Embedded.Read("offlineChinese"));
            if(script.Length==0 || script.Length>4096)return false;
            string page=null;
            while(clock.ElapsedMilliseconds<DiscoveryLimit && page==null){
                var targets=Send("Target.getTargets",new {filter=new[]{new {type="page"}}},false);
                if(targets==null)return false;
                bool invalid;
                page=SinglePage(targets["targetInfos"] as JArray,out invalid);
                if(invalid)return false;
                if(page==null)Thread.Sleep(clock.ElapsedMilliseconds<2000?75:180);
            }
            if(page==null)return false;
            var joined=Send("Target.attachToTarget",new {targetId=page,flatten=true},false);
            if(joined==null)return false;
            session=(string)joined["sessionId"];
            if(!Regex.IsMatch(session??"","\\A[a-fA-F0-9]{32}\\z"))return false;
            string registration=null;
            bool confirmed=false;
            try{
                // New documents require Page to be enabled in this desktop.
                // Never enable Runtime, Network or logging notifications.
                if(Send("Page.enable",new {},true)==null)return false;
                var added=Send("Page.addScriptToEvaluateOnNewDocument",new {source=script},true);
                if(added==null)return false;
                registration=(string)added["identifier"];
                if(String.IsNullOrEmpty(registration) || registration.Length>64)return false;
                Send("Runtime.evaluate",new {expression=script,returnByValue=true},true);
                while(clock.ElapsedMilliseconds<Limit){
                    var result=Send("Runtime.evaluate",new {expression=Check,returnByValue=true},true);
                    var value=result==null?null:result.SelectToken("result.value");
                    if(value!=null && value.Type==JTokenType.Boolean && (bool)value){
                        OnReady();
                        confirmed=true;
                        return true;
                    }
                    Thread.Sleep(160);
                }
                return false;
            }finally{
                // Detaching drops the bootstrap on reload. On success leave
                // only the target-scoped registration in this desktop process.
                // The caller closes both active endpoints in either case.
                if(!confirmed){
                    try{
                        if(!String.IsNullOrEmpty(registration) && registration.Length<=64)
                            Send("Page.removeScriptToEvaluateOnNewDocument",new {identifier=registration},true,true);
                    }catch{}
                    try{Send("Target.detachFromTarget",new {sessionId=session},false,true);}catch{}
                }
            }
        }
        // Only the isolated desktop test suite implements this hook.
        partial void OnReady();
        internal static bool TryApply(LocaleChild peer){
            try{return new OfflineChinese(peer).Apply();}
            catch(Exception){return false;}
        }
    }
}
