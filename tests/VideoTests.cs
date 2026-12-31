// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Windows.Forms;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace AIWhale {
    internal static partial class Suite {
        static Account VideoUser(bool on=true){
            var a=ImageFixture();
            a.video=new VideoCapabilities{enabled=on,can_poll=on,available=true,can_submit=on,group_id=33,mode=VideoPolicy.Mode,
                models=VideoPolicy.Models.Reverse().Concat(new[]{"unknown","rh-seedance-2.5"}).ToArray()};
            return a;
        }
        sealed class VideoRelayFixture:RelayApi {
            internal Account current=VideoUser(false);
            internal int writes;
            internal override Account Status(string session){return current;}
            internal override void SetVideo(string session,bool enabled){writes++;current=VideoUser(enabled);}
        }
        static byte[] ContainerBytes(){
            using(var buf=new MemoryStream()){
                foreach(var tag in new[]{"ftyp","moov","mdat"}){
                    buf.Write(new byte[]{0,0,0,16},0,4);
                    buf.Write(IO.Utf8.GetBytes(tag),0,4);
                    buf.Write(new byte[8],0,8);
                }
                return buf.ToArray();
            }
        }
        sealed class FakeVideo:VideoApi {
            internal int quotes,orders,queries,files;
            internal decimal balance=10m;
            internal bool timeout,failDownload,wrongGroup,wrongReceipt,missing,rejected;
            internal string status="running";
            internal string request;
            internal byte[] bytes;
            internal const string Link="https://cdn.example.test/stub?signature=never-expose";
            internal const string Receipt="rhv_052f532a-6288-42a4-8ebc-811f2fdc3bc4";
            internal static string Permit {get{return "awv1_7:"+new string('y',43)+".1999999999."+new string('q',43);}}
            internal override VideoQuote Quote(string session,string id,VideoInput v,byte[] body){
                quotes++;request=id;bytes=body??QuoteBody(v,null);
                var input=JObject.Parse(IO.Utf8.GetString(QuoteBody(v,body)));
                return new VideoQuote{device_id=7,group_id=wrongGroup?32:33,model=(string)input["model"],
                    duration=(int)input["duration"],resolution=(string)input["resolution"],ratio=(string)input["ratio"],
                    generate_audio=(bool)input["generate_audio"],hold_balance=2.10m,balance=balance,token=balance>=2.10m?Permit:null};
            }
            VideoResult Response(){
                return new VideoResult{id=wrongReceipt?"rhv_bad":Receipt,model=VideoPolicy.DefaultModel,resolution="480p",duration=4,status=status,
                    content=new VideoResult.Content{video_url=Link},error=new VideoResult.Error{code="review_required"},
                    usage=new VideoResult.Usage{cost_balance=1.05m}};
            }
            internal override VideoResult Submit(string token,string id,byte[] body){
                Test(id==request && body.SequenceEqual(bytes) && token==Permit,"submitted bytes, identifier and permit match the quote");
                ++orders;
                if(timeout)throw new IOException("test connection interrupted");
                if(rejected)throw new Notice("fixture busy",429);
                return Response();
            }
            internal override VideoResult Query(string session,long device,string receipt,string id){
                ++queries;
                if(missing)throw new Notice("not found",404);
                if(device!=7 || receipt!=null && receipt!=Receipt || !VideoPolicy.RequestID(id))throw new Exception("wrong scope");
                return Response();
            }
            internal override void Download(string url,string path){
                ++files;
                if(failDownload || url!=Link)throw new IOException();
                var data=ContainerBytes();
                using(var src=new MemoryStream(data))VideoDownload.Save(src,data.Length,path);
            }
        }
        static Dictionary<string,object> VideoArgs(string prompt){
            return new Dictionary<string,object>{{"prompt",prompt}};
        }
        static void VideoChecks(){
            string oldRoot=IO.Root,oldHome=Environment.GetEnvironmentVariable("CODEX_HOME");
            var scratch=SourceFolder();
            try{
                IO.Root=FolderIn(scratch,"video");
                var home=FolderIn(scratch,"视频 Codex");
                Environment.SetEnvironmentVariable("CODEX_HOME",home);
                string session="awdev_"+new string('e',64);
                IO.SaveSession(session);
                var account=VideoUser();
                var api=new VideoRelayFixture();
                Test(VideoPolicy.Allowed(account).SequenceEqual(VideoPolicy.Models),"seven known video models ordered, deduplicated and filtered");
                Test(VideoAccount.Switch(api,session,VideoUser(false),true,()=>{}).video.enabled && api.writes==1,"consent provisions the video key exactly once");
                Test(VideoAccount.Switch(api,session,account,true,()=>{}).video.enabled && api.writes==1,"local reconnect does not allocate another key");
                api.current.video.group_id=32;
                Test(Denied(()=>VideoAccount.Switch(api,session,account,true,()=>{})) && api.writes==1,"a changed video group invalidates the offer");
                var bad=ImageAccount.ReadStatus(IO.Parse<Dictionary<string,object>>("{\"device_id\":7,\"video\":{\"enabled\":\"true\",\"models\":1}}"));
                Test(bad.video==null && bad.ImageShape==ImageResponseShape.Omitted && bad.device_id==7,"malformed optional video data cannot enable a key or break chat");
                var text=IO.Parse<Dictionary<string,object>>(IO.Serialize(account));
                var both=ImageAccount.ReadStatus(text);
                Test(VideoPolicy.Enabled(both) && ImageAccount.Models(both).Length==2,"video and image capabilities coexist");
                VideoSetup(home,session,account);
                VideoOrders(session);
                VideoProjects(session,scratch,home);
                VideoFiles();
            }finally{
                IO.Root=oldRoot;
                Environment.SetEnvironmentVariable("CODEX_HOME",oldHome);
            }
        }
        static void VideoSetup(string home,string session,Account account){
            const string plain="# preferences\r\n[features]\r\nshell_tool=true\r\n[mcp_servers.notes]\r\ncommand='notes'\r\n";
            var cfg=new Provider(home);
            File.WriteAllText(cfg.FileName,plain,IO.Utf8);
            Action idle=()=>{};
            var v=ManagedMcpConfig.Video;
            var exe=VideoRegistration.Exe;
            var other=Path.Combine(home,"WhaleImageMcp.exe");
            string video=v.Plan(plain,exe),dual=ImageMcpConfig.Plan(video,other);
            Test(v.Plan(video,exe)==video && v.Remove(video,exe)==plain && v.Remove(ImageMcpConfig.Remove(dual,other),exe)==plain,
                "two verified MCP blocks can be independently detached and restored");
            Test(v.Remove(dual,exe)==ImageMcpConfig.Plan(plain,other),"removing video alone leaves image configuration unchanged");
            Test(video.Contains("tool_timeout_sec = 480") &&
                v.Plan(video.Replace("tool_timeout_sec = 480","tool_timeout_sec = 210"),exe)==video &&
                v.Remove(video.Replace("tool_timeout_sec = 480","tool_timeout_sec = 210.0"),exe)==plain &&
                v.Remove(video.Replace("tool_timeout_sec = 480","tool_timeout_sec = 480.0"),exe)==plain,
                "Codex decimal timeout normalization remains removable");
            Test(Denied(()=>v.Plan("[mcp_servers.ai_whale_video]\ncommand='somebody'",exe)) &&
                Denied(()=>v.Remove(video.Replace("tool_timeout_sec = 480","tool_timeout_sec = 999"),exe)) &&
                Denied(()=>v.Plan("[mcp_servers.alias]\ncommand='WhaleVideoMcp'",exe)),
                "preserve foreign servers, modified timeouts and aliases");
            using(var first=new ImageLaunch()){
                first.Select(account,session);
                Test(first.Prepare(home,plain)==plain && !first.AnyPrepared && first.Video.Warning!=null,
                    "an enabled website flag alone never registers a paid video tool");
            }
            VideoRegistration.Save(account,session,home);
            string active=null;
            for(int i=0;i<2;i++){
                using(var launch=new ImageLaunch()){
                    launch.Select(account,session);
                    Test(SharedConfig.Apply(true,false,idle,null,CancellationToken.None,true,launch).ok &&
                        launch.Video.Prepared && launch.Executable==null && !VideoRegistration.Applied(account,session,home),
                        "video registration published inactive until final account verification");
                    launch.Activate(home,account,idle);
                    Test(launch.Video.Warning==null && VideoRegistration.Applied(account,session,home),
                        "fresh activation survives paired launcher restart");
                    var grant=VideoGrant.Connect(exe,out session);
                    Test(grant.activation!=active && grant.models.SequenceEqual(VideoPolicy.Models) &&
                         !File.ReadAllText(cfg.FileName).Contains(session),"cold-start worker verifies its own binary and a fresh protected grant");
                    active=grant.activation;
                    var original=File.ReadAllBytes(VideoGrant.Gate);
                    VideoGrant.Disarm();
                    Test(Denied(()=>grant.Recheck(exe,session)),"an open worker immediately detects local opt-out");
                    IO.Write(VideoGrant.Gate,original);
                    IO.SaveSession("awdev_"+new string('f',64));
                    Test(Denied(()=>grant.Recheck(exe,session)),"device change cancels an in-flight confirmation");
                    IO.SaveSession(session);
                }
            }
            var published=File.ReadAllText(cfg.FileName);
            Test(published.Split(new[]{"[mcp_servers.ai_whale_video]"},StringSplitOptions.None).Length==2,
                "repeated launches do not duplicate the video MCP");
            Test(SharedConfig.Apply(false,true,idle,null,CancellationToken.None).ok && File.ReadAllText(cfg.FileName)==plain &&
                Denied(()=>VideoGrant.Read(VideoGrant.Gate)),"official restore disarms video and restores the exact original file");
            VideoRegistration.Uninstall(idle,ImageRegistration.Installation);
            Test(!File.Exists(VideoGrant.Choice),"video uninstall clears only its own preference");
        }
        static void VideoOrders(string session){
            var api=new FakeVideo();
            Func<VideoJobs> open=()=>new VideoJobs(api,session,7,33,()=>{},IO.Data("mp4"));
            var jobs=open();
            var models=VideoPolicy.Models;
            const string prompt="机密示例 Tibetan lake 远处的船";
            var keys=VideoArgs(prompt);
            var input=VideoInput.Parse(keys,models,false);
            Test(input.Seconds==4 && input.Resolution=="480p" && !input.Audio && input.Model==VideoPolicy.DefaultModel,"baseline Mini default is 4s 480p silent");
            var frameArgs=VideoArgs(prompt);
            frameArgs["first_frame_url"]="https://cdn.example.test/first.png";
            frameArgs["last_frame_url"]="https://cdn.example.test/last.png";
            var frameInput=VideoInput.Parse(frameArgs,models,false);
            var frameBody=IO.Utf8.GetString(frameInput.Body());
            Test(frameInput.HasFrames && frameInput.ReferenceSummary=="首帧 + 尾帧" && frameBody.Contains("first_frame") && frameBody.Contains("last_frame"),"first and last frame references are serialized");
            var referenceArgs=VideoArgs(prompt);
            referenceArgs["reference_images"]=new object[]{"https://cdn.example.test/reference.png"};
            referenceArgs["reference_videos"]=new object[]{"https://cdn.example.test/reference.mp4"};
            referenceArgs["reference_audios"]=new object[]{"https://cdn.example.test/reference.mp3"};
            var referenceInput=VideoInput.Parse(referenceArgs,models,false);
            var referenceBody=IO.Utf8.GetString(referenceInput.Body());
            Test(referenceInput.HasReferences && referenceBody.Contains("reference_image") && referenceBody.Contains("reference_video") && referenceBody.Contains("reference_audio"),"image, video and audio references are serialized");
            foreach(var bad in new[]{
                new Dictionary<string,object>{{"last_frame_url","https://cdn.example.test/last.png"}},
                new Dictionary<string,object>{{"first_frame_url","https://cdn.example.test/first.png"},{"reference_images",new object[]{"https://cdn.example.test/reference.png"}}},
                new Dictionary<string,object>{{"first_frame_url","file:///C:/first.png"}},
                new Dictionary<string,object>{{"reference_images",new object[]{"data:image/png;base64,abc"}}}
            }){
                var args=VideoArgs(prompt);
                foreach(var pair in bad)args[pair.Key]=pair.Value;
                Test(Denied(()=>VideoInput.Parse(args,models,false)),"invalid video reference rejected");
            }
            foreach(var model in models){
                var args=VideoArgs("被测试的分镜");
                args["model"]=model;args["ratio"]="9:16";args["duration"]=15;
                var choice=VideoInput.Parse(args,models,false);
                Test(choice.Resolution==(model=="rh-seedance-2.6"?"720p":"480p") && choice.Ratio=="9:16" && choice.Seconds==15,
                    "validate accepted settings "+model);
            }
            foreach(var bad in new[]{new {key="duration",value=(object)3},new {key="duration",value=(object)"5"},
                new {key="duration",value=(object)16},new {key="ratio",value=(object)"3:2"},new {key="model",value=(object)"other"},
                new {key="generate_audio",value=(object)"true"},new {key="resolution",value=(object)"1080p"},
                new {key="prompt",value=(object)new string('云',2001)},new {key="path",value=(object)"target.mp4"},
                new {key="image_url",value=(object)"external"},new {key="confirmed",value=(object)true}}){
                var a=VideoArgs(prompt);a[bad.key]=bad.value;
                Test(Denied(()=>VideoInput.Parse(a,models,false)),"unsupported video argument rejected "+bad.key);
            }
            var quoteMsg=JObject.Parse(IO.Utf8.GetString(VideoApi.QuoteBody(input,input.Body())));
            Test(quoteMsg["content"]==null && !quoteMsg.ToString().Contains(prompt) &&
                (string)quoteMsg["request_sha256"]==IO.Hash(input.Body()),"an exact order quote transmits only price fields and a digest");
            var referenceQuote=JObject.Parse(IO.Utf8.GetString(VideoApi.QuoteBody(referenceInput,referenceInput.Body(),true)));
            Test(referenceQuote["content"]!=null && referenceQuote["content"].Any(x=>x["role"]!=null && (string)x["role"]=="reference_video") &&
                !referenceQuote.ToString().Contains(prompt),"reference quote carries media metadata without transmitting the prompt");
            var priced=VideoMcp.Invoke(jobs,models,"estimate_video",new Dictionary<string,object>(),(x,y)=>true);
            Test(IO.Serialize(priced).Contains("2.10") && !IO.Serialize(priced).Contains("awv1_") && api.orders==0 &&
                !jobs.All().Any() && !IO.Utf8.GetString(api.bytes).Contains(prompt),"free estimate reveals no permit or prompt and creates no receipt");
            api.balance=1;
            int asks=0;
            Func<VideoInput,VideoQuote,bool> confirm=(x,y)=>{++asks;return true;};
            Test(Denied(()=>jobs.Create(input,confirm)) && asks==0 && api.orders==0,"insufficient funds cannot reach consent or submit");
            api.balance=5;api.wrongGroup=true;
            Test(Denied(()=>jobs.Create(input,confirm)) && asks==0 && api.orders==0,"cross-group quotes cannot reach consent");
            api.wrongGroup=false;
            Test(Denied(()=>jobs.Create(input,(x,y)=>false)) && !jobs.All().Any() && api.orders==0,"cancel never submits or stores an order");
            api.timeout=true;
            var j=jobs.Create(input,confirm);
            Test(j.state=="confirming" && j.receipt==null && api.orders==1 && asks==1,"interrupted POST leaves a durable request and never retries");
            jobs=open();
            Test(jobs.Create(input,confirm).request==j.request && api.orders==1 && asks==1,"identical pending request reopens its receipt after restart");
            api.missing=true;
            Test(jobs.Refresh(j.request,true).state=="confirming" && api.queries==1 && api.orders==1,"brief missing receipt is not a new submission");
            Test(open().Refresh(j.request,false).networkFailures==1 && api.queries==1,"backoff survives launcher restart without traffic");
            api.missing=false;api.wrongReceipt=true;
            var delayed=jobs.Refresh(j.request,true);
            Test(delayed.receipt==null && delayed.networkFailures==2 && delayed.next>=VideoJobs.Now+115,
                "malformed server task id rejected and repeated network errors slow down");
            api.wrongReceipt=false;
            j=jobs.Refresh(j.request,true);
            Test(j.receipt==FakeVideo.Receipt && j.state=="running" && api.orders==1 && j.networkFailures==0,"reconcile a missing receipt with a read-only lookup");
            api.status="review";
            Test(jobs.Refresh(j.receipt,true).state=="review" && jobs.Create(input,confirm).request==j.request && api.orders==1,
                "manual review cannot trigger another order");
            api.status="succeeded";api.failDownload=true;
            j=jobs.Refresh(j.receipt,true);
            Test(j.state=="download" && j.cost==1.05m && api.orders==1,"download error preserves settled cost and receipt");
            Test(open().Refresh(j.request,false).downloadFailures==1 && api.files==1,
                "a failed download does not immediately restart in the background");
            var retry=open().Refresh(j.request,true);
            Test(retry.downloadFailures==2 && retry.next>=VideoJobs.Now+235 && api.files==2,
                "manual retries bypass the delay without resetting the failed download counter");
            for(int i=0;i<60;i++)retry.Delay(true);
            Test(retry.next<=VideoJobs.Now+1800 && retry.next>=VideoJobs.Now+1795,"backoff remains bounded for long outages");
            api.failDownload=false;
            j=jobs.Refresh(j.request,true);
            var result=IO.Serialize(jobs.Public(j));
            Test(jobs.Saved(j) && result.Contains("mp4") && !result.Contains("signature=") && api.files==3 && api.orders==1 && j.downloadFailures==0,
                "download retry only fetches the same clip and never reveals the upstream URL");
            var journal=Directory.GetFiles(IO.Data("VideoTasks"),"*.dpapi",SearchOption.AllDirectories).Single();
            string content=IO.Utf8.GetString(IO.Unprotect(journal));
            Test(!content.Contains(session) && !content.Contains(prompt) && !content.Contains(FakeVideo.Permit) && !content.Contains("signature="),
                "journal contains no prompt, credential or signed URL even after decrypting");
            var other=new VideoJobs(api,session,8,33,()=>{},IO.Data("mp4"));
            Test(!other.All().Any() && Denied(()=>other.Find(j.request)) && Denied(()=>other.Find(j.receipt)),
                "account and device scoped history rejects a foreign identifier");
            api.timeout=false;api.rejected=true;
            Test(Denied(()=>jobs.Create(input,confirm)) && jobs.All().Any(x=>x.state=="rejected"),"explicit admission refusal does not imply a pending charge");
            api.rejected=false;api.status="failed";
            Test(jobs.Create(input,confirm).state=="failed","failed result reports a released hold");
        }
        static void VideoProjects(string session,string scratch,string home){
            var a=FolderIn(scratch,"项目 A");
            var b=FolderIn(scratch,"项目 B");
            var reserve=FolderIn(scratch,"my videos");
            var api=new FakeVideo();
            Func<string,VideoJobs> open=project=>new VideoJobs(api,session,7,33,()=>{},reserve,project,home);
            var input=VideoInput.Parse(VideoArgs("项目隔离"),VideoPolicy.Models,false);
            Func<VideoInput,VideoQuote,bool> consent=(i,q)=>!String.IsNullOrEmpty(q.Destination);
            var first=open(a).Create(input,consent);
            Test(first.useProject && !open(b).All().Any() && Denied(()=>open(b).Find(first.request)),
                "video receipts isolated between Codex projects");
            api.status="succeeded";
            var tray=open(null);
            var saved=tray.Refresh(first.request,false);
            if(!tray.Saved(saved))saved=tray.Refresh(first.request,true);
            Test(tray.Saved(saved) && Path.GetDirectoryName(tray.PathFor(saved))==Path.Combine(a,"videos"),
                "launcher resumes into the approved original project directory");
            var second=open(b).Create(input,consent);
            File.WriteAllText(Path.Combine(b,"videos"),"user file");
            var fallback=tray.Refresh(second.request,true);
            Test(tray.Saved(fallback) && Path.GetDirectoryName(tray.PathFor(fallback))==reserve &&
                File.ReadAllText(Path.Combine(b,"videos"))=="user file","unavailable project falls back safely without replacing files");
            Test(VideoDownload.ProjectOutput(home,home)==null && VideoDownload.ProjectOutput(IO.Root,home)==null &&
                VideoDownload.ProjectOutput(Path.GetPathRoot(a),home)==null,"app data, profile and drive root never used for project output");
        }
        // Run in its own process so no other WinForms test has a pre-existing HWND.
        static void VideoConsentChecks(string file){
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            const string prompt="清晨的海面，镜头从近处的浪花缓缓向前移动，远处一艘白帆船驶入画面。画面保持安静，轻微的自然光晕。";
            var input=VideoInput.Parse(VideoArgs(prompt),VideoPolicy.Models,false);
            var quote=new VideoQuote{device_id=7,group_id=33,hold_balance=2.10m,balance=17.8m,
                Destination=@"D:\创意项目\海上日出\videos"};
            using(var dialog=VideoConsent.Build(input,quote)){
                dialog.ShowInTaskbar=false;
                dialog.TopMost=false;
                dialog.StartPosition=FormStartPosition.Manual;
                dialog.Location=new System.Drawing.Point(-12000,-12000);
                dialog.Opacity=0;
                dialog.Show();
                Application.DoEvents();
                dialog.PerformLayout();
                var sheet=(TableLayoutPanel)dialog.Controls[0];
                sheet.PerformLayout();
                var bar=sheet.Controls.OfType<FlowLayoutPanel>().Single();
                Test(dialog.AcceptButton==null && dialog.CancelButton!=null &&
                    sheet.Controls.OfType<TextBox>().Single().Text==prompt,
                    "native consent shows the exact prompt without an implicit accept action");
                Test(bar.Bottom<=sheet.ClientSize.Height && bar.Controls.OfType<Button>().Count()==2 &&
                     bar.Controls.OfType<Button>().All(b=>b.Right<=bar.ClientSize.Width && b.Height>=38 &&
                         TextRenderer.MeasureText(b.Text,b.Font).Width<=b.ClientSize.Width),
                     "fee confirmation and cancel buttons remain visible");
                var promptBox=sheet.Controls.OfType<TextBox>().Single();
                Test(promptBox.Bottom<sheet.GetControlFromPosition(0,4).Top,"fee summary and prompt stay in separate rows");
                if(!String.IsNullOrEmpty(file)){
                    using(var preview=new System.Drawing.Bitmap(sheet.Width,sheet.Height)){
                        sheet.DrawToBitmap(preview,sheet.ClientRectangle);
                        preview.Save(file,System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
            }
            Test(!VideoConsent.Ask(input,quote,new CancellationToken(true)),
                "an interrupted MCP request cannot launch a late confirmation");
        }
        static void VideoFiles(){
            foreach(string url in new[]{"http://cdn.example.test/a","https://127.0.0.1/a","https://host.local/a",
                "https://a.example.test:8443/a","https://a@cdn.example.test/a","file:///C:/anything","https://[::1]/a"})
                Test(Denied(()=>VideoDownload.Address(url)),"block unsafe video location");
            foreach(var ip in new[]{"127.0.0.1","0.0.0.0","10.1.1.1","192.168.1.1","172.16.0.1","100.64.0.1","169.254.169.254","::1","::ffff:127.0.0.1","fd00::1","fe80::1"})
                Test(!VideoDownload.Public(IPAddress.Parse(ip)),"video peer must be public "+ip);
            Test(VideoDownload.Public(IPAddress.Parse("1.1.1.1")) && VideoDownload.Public(IPAddress.Parse("2606:4700:4700::1111")),
                "public IPv4 and IPv6 destinations supported");
            var bytes=ContainerBytes();
            var target=IO.Data("invalid.mp4");
            Test(Denied(()=>VideoDownload.Save(new MemoryStream(bytes),bytes.Length+1,target)) && !File.Exists(target),
                "interrupted transfer never publishes a partial file");
            bytes[5]=0;
            Test(Denied(()=>VideoDownload.Save(new MemoryStream(bytes),bytes.Length,target)) && !File.Exists(target) &&
                Directory.GetFiles(IO.Root,"*.part").Length==0,"invalid container discarded without leftovers");
        }
    }
}
