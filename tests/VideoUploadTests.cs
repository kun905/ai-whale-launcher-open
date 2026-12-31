// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Collections.Generic;

namespace AIWhale {
    internal static partial class Suite {
        // Test process only, never included in the launcher or MCP. Redirect
        // HTTPS requests to a synthetic Go fixture on IPv4 loopback.
        sealed class LocalMediaServer:IWebRequestCreate {
            internal string Origin;
            public WebRequest Create(Uri uri){
                if(uri.GetLeftPart(UriPartial.Authority)!=Net.Site)throw new InvalidOperationException();
                var req=WebRequest.Create(Origin+uri.PathAndQuery);
                req.Proxy=null;
                return req;
            }
        }
        sealed class LocalMediaRelay:VideoApi {
            internal LocalMediaRelay():base(true){}
            internal override void Download(string url,string path){
                if(url!=Net.Site+"/fixture-result")throw new InvalidOperationException();
                using(var response=Net.Request(url).GetResponse())
                using(var stream=response.GetResponseStream())VideoDownload.Save(stream,response.ContentLength,path);
            }
        }
        static void VideoLocalInterop(string origin){
            var uri=new Uri(origin);
            if(uri.Scheme!="http" || uri.Host!="127.0.0.1" || uri.GetLeftPart(UriPartial.Authority)!=origin)
                throw new InvalidOperationException("Loopback fixture required.");
            if(!WebRequest.RegisterPrefix(Net.Site+"/",new LocalMediaServer{Origin=origin}))
                throw new InvalidOperationException("Could not bind the loopback test fixture.");
            var folder=Environment.GetEnvironmentVariable("AIWHALE_VIDEO_SAMPLE_DIR");
            string session="awdev_"+new string('b',64);
            var account=Net.Call<Account>("status",null,session);
            var mode=VideoPolicy.UploadMode(account);
            Test(mode!=VideoUploadMode.Disabled,"local Sub2API advertises uploads to the fixture device: "+mode);
            var models=VideoPolicy.Allowed(account);
            var jobs=new VideoJobs(new LocalMediaRelay(),session,account.device_id,account.video.group_id,()=>{},IO.Data("mp4"));
            var cache=new VideoUploadCache();
            var args=new Dictionary<string,object>{
                {"reference_images",new[]{Path.Combine(folder,"dog.jpg").Replace('\\','/')}},
                {"reference_videos",new[]{Path.Combine(folder,"flower.mp4")}},
                {"reference_audios",new[]{Path.Combine(folder,"bark2.wav")}},{"generate_audio",true}
            };
            int uploads=0,fees=0;
            bool accept=false;
            Func<bool,object> run=estimate=>{
                var data=new Dictionary<string,object>(args);
                if(!estimate)data["prompt"]="Three local references.";
                using(var media=new VideoUploads(session,"fixture",cache,new VideoUploadClient(),(files,destination,cancel)=>{
                    uploads++;return destination==mode && files.Length==3;
                },()=>{},CancellationToken.None,mode,models,estimate,data)){
                    return VideoMcp.Invoke(jobs,models,estimate?"estimate_video":"create_video",data,(v,q)=>{fees++;return accept;},media);
                }
            };
            Test(IO.Serialize(run(true)).Contains("hold_balance") && uploads==1 && fees==0,"real HTTP upload and estimate");
            Test(Denied(()=>run(false)) && fees==1 && !jobs.All().Any(),"cancel before payment and revoke three references");
            accept=true;
            run(true);
            run(false);run(false);
            Test(uploads==2 && fees==2 && jobs.All().Count()==1,"second selection reuses the estimate and suppresses duplicates");
            var job=jobs.Refresh(jobs.All().Single().request,true);
            Test(job.state=="saved" && IO.HashFile(jobs.PathFor(job))==IO.HashFile(Path.Combine(folder,"flower.mp4")),
                "mock channel received the exact order and delivered the sample MP4 to the isolated test folder");
        }
        sealed class SampleUploadClient:VideoUploadClient {
            internal int sends,releases,failAt;
            internal bool badHost,wrongHash,stale;
            internal VideoUploadMode lastMode;
            internal override VideoMaterial Upload(string session,VideoLocal file,VideoUploadMode mode,CancellationToken cancel){
                lastMode=mode;
                if(++sends==failAt)throw new Notice("upload denied");
                Test(file.Bytes.Length>0 && file.Sha256==IO.Hash(file.Bytes),"send only the exact bytes approved");
                return new VideoMaterial{
                    url=(badHost?"https://example.test/":VideoMaterial.Prefix)+sends.ToString("x64"),
                    sha256=wrongHash?"bad":file.Sha256,expires_at=VideoJobs.Now+(stale?5:1800)
                };
            }
            internal override void Release(string session,VideoMaterial item,CancellationToken cancel){
                Test(item.Trusted,"cleanup never sends credentials to an untrusted host");
                ++releases;
            }
        }
        static void VideoUploadChecks(){
            var root=SourceFolder();
            var old=IO.Root;
            try{
                IO.Root=FolderIn(root,"jobs");
                var media=FolderIn(root,"素材");
                var image=Path.Combine(media,"dog.jpg");
                var video=Path.Combine(media,"flower.mp4");
                var audio=Path.Combine(media,"bark2.wav");
                var samples=Environment.GetEnvironmentVariable("AIWHALE_VIDEO_SAMPLE_DIR");
                if(!String.IsNullOrEmpty(samples)){
                    foreach(string f in new[]{image,video,audio})File.Copy(Path.Combine(samples,Path.GetFileName(f)),f);
                }else{
                    image=Path.Combine(media,"sample.png");
                    File.WriteAllBytes(image,Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII="));
                    File.WriteAllBytes(video,ContainerBytes());
                    File.WriteAllBytes(audio,new byte[]{82,73,70,70,38,0,0,0,87,65,86,69,102,109,116,32,16,0,0,0,
                        1,0,1,0,64,31,0,0,128,62,0,0,2,0,16,0,100,97,116,97,2,0,0,0,0,0});
                }
                var models=VideoPolicy.Models;
                var account=VideoUser();account.video.reference_mode="url-v1";
                Test(VideoPolicy.UploadMode(account)==VideoUploadMode.Disabled && VideoPolicy.References(account),"older servers stay URL only");
                account.video.upload_mode="local-v1";
                var oldServer=ImageAccount.ReadStatus(IO.Parse<Dictionary<string,object>>(IO.Serialize(account)));
                Test(VideoPolicy.UploadMode(oldServer)==VideoUploadMode.Local,
                    "local upload capability survives the launcher account reader");
                account.video.upload_mode="runninghub-v1";
                var current=ImageAccount.ReadStatus(IO.Parse<Dictionary<string,object>>(IO.Serialize(account)));
                var grant=new VideoGrant{device=current.device_id,group=current.video.group_id};
                Test(VideoPolicy.UploadMode(current,grant)==VideoUploadMode.RunningHub && !VideoPolicy.SameChoices(oldServer,current),
                    "RunningHub capability survives the account reader and invalidates an older offer");
                foreach(var change in new Action<Account>[]{
                    a=>a.video.upload_mode="runninghub-v2",a=>a.video.upload_mode="RUNNINGHUB-V1",a=>a.video.reference_mode=null,
                    a=>a.video.available=false,a=>a.video.enabled=false,a=>a.video.can_submit=false,
                    a=>a.video.group_id++,a=>a.device_id++,a=>a.video.models=new string[0]}){
                    var restricted=IO.Parse<Account>(IO.Serialize(account));
                    change(restricted);
                    Test(VideoPolicy.UploadMode(restricted,grant)==VideoUploadMode.Disabled,
                        "unknown provider, unavailable video or mismatched grant cannot upload");
                }
                var officialTools=IO.Serialize(VideoMcp.Tools(models,true,VideoUploadMode.RunningHub));
                Test(officialTools.Contains("RunningHub") && officialTools.Contains("first_frame_path") &&
                    !IO.Serialize(VideoMcp.Tools(models,true,VideoUploadMode.Local)).Contains("RunningHub") &&
                    IO.Serialize(VideoMcp.Tools(models,true,VideoUploadMode.Local)).Contains("first_frame_path") &&
                    !IO.Serialize(VideoMcp.Tools(models,true)).Contains("first_frame_path") &&
                    !IO.Serialize(VideoMcp.Tools(models,false,VideoUploadMode.RunningHub)).Contains("reference_images"),
                    "tool list follows both capability gates and explains uploads before estimates");
                var selected=VideoLocal.Read(image,"image");
                foreach(var target in new[]{VideoUploadMode.Local,VideoUploadMode.RunningHub}){
                    var req=VideoUploadClient.UploadRequest("fixture",selected,target);
                    Test(req.Method=="POST" && req.RequestUri.AbsoluteUri==Net.Site+"/api/v1/launcher/video-upload?kind=image" &&
                        !req.AllowAutoRedirect && req.Headers["Authorization"]=="Bearer fixture" &&
                        req.Headers["X-AIWhale-Upload-Mode"]==(target==VideoUploadMode.RunningHub?"runninghub-v1":null) &&
                        req.ContentLength==selected.Bytes.Length && req.ContentType==selected.Mime,
                        "send only to the fixed gateway with a mode-specific upload header: "+target);
                    req.Abort();
                }
                Test(Denied(()=>VideoUploadClient.UploadRequest("fixture",selected,VideoUploadMode.Disabled)),
                    "disabled transport cannot silently fall back to legacy upload");
                var input=new Dictionary<string,object>{
                    {"reference_images",new[]{image.Replace('\\','/')}},
                    {"reference_videos",new[]{video}},{"reference_audios",new[]{audio}},{"generate_audio",true}
                };
                var cache=new VideoUploadCache();
                var transport=new SampleUploadClient();
                var api=new FakeVideo();
                var jobs=new VideoJobs(api,"test-session",7,33,()=>{},IO.Data("mp4"));
                int prompts=0,fees=0;
                bool approve=true,charge=true;
                var mode=VideoUploadMode.Disabled;
                var scope="project-a";
                Func<Dictionary<string,object>,object> call=args=>{
                    bool quote=!args.ContainsKey("prompt");
                    using(var selection=new VideoUploads("test-session",scope,cache,transport,(files,destination,cancel)=>{
                        ++prompts;
                        Test(destination==mode && files.All(f=>f.Path.StartsWith(media)),"upload confirmation shows the selected paths and provider");
                        return approve;
                    },()=>{},CancellationToken.None,mode,models,quote,args)){
                        return VideoMcp.Invoke(jobs,models,quote?"estimate_video":"create_video",args,(v,q)=>{
                            ++fees;return charge;
                        },selection);
                    }
                };
                Test(Denied(()=>call(input)) && prompts==0 && transport.sends==0,"no upload when server capability is absent");
                mode=VideoUploadMode.RunningHub;
                var mixed=new Dictionary<string,object>(input){{"first_frame_path",image}};
                Test(Denied(()=>call(mixed)) && prompts==0,"mixed frame/omni arguments rejected before consent");
                Test(Denied(()=>call(new Dictionary<string,object>{{"last_frame_path",image}})) && prompts==0,
                    "local last frame needs a first frame");
                approve=false;
                Test(Denied(()=>call(input)) && transport.sends==0 && api.quotes==0,"declining upload sends nothing");
                approve=true;prompts=0;
                var estimate=IO.Serialize(call(input));
                Test(prompts==1 && transport.sends==3 && fees==0 && api.quotes==1 && api.orders==0 &&
                    !estimate.Contains(media) && !estimate.Contains("token="),"three-file estimate: one consent and no private data in result");
                var create=new Dictionary<string,object>(input){{"prompt","Follow the three selected references."}};
                var first=IO.Serialize(call(create));
                string body=IO.Utf8.GetString(api.bytes);
                Test(prompts==1 && fees==1 && transport.sends==3 && api.orders==1 && transport.releases==0 &&
                    body.Contains("reference_image") && body.Contains("reference_video") && body.Contains("reference_audio") &&
                    body.Contains("video-material") && !body.Contains("local.invalid") && !body.Contains(media) && !first.Contains("token="),
                    "create reuses only the approved files and requires a separate fee confirmation");
                Test(IO.Serialize(call(create))==first && api.orders==1 && prompts==1 && fees==1 && transport.sends==3,
                    "pending order detected by immutable contents before another upload");
                var frames=new Dictionary<string,object>{{"first_frame_path",image},{"last_frame_path",image},{"prompt","transition"}};
                charge=false;
                Test(Denied(()=>call(frames)) && transport.releases==2 && api.orders==1,"payment declined: release both local frames");
                charge=true;
                call(frames);body=IO.Utf8.GetString(api.bytes);
                Test(api.orders==2 && body.Contains("first_frame") && body.Contains("last_frame"),"local first and last frames keep their roles");
                transport.failAt=transport.sends+2;
                Test(Denied(()=>call(input)) && transport.releases==3,"partial batch failure releases earlier files");
                transport.badHost=true;
                Test(Denied(()=>call(input)) && transport.releases==3,"foreign response URL never accepted or deleted");
                transport.badHost=false;transport.wrongHash=true;
                Test(Denied(()=>call(input)) && transport.releases==4,"mismatched digest rejected and cleaned up");
                transport.wrongHash=false;transport.stale=true;
                Test(Denied(()=>call(input)) && transport.releases==5,"expiry checked before quoting");
                transport.stale=false;
                call(input);int n=prompts;
                scope="project-b";call(input);
                Test(prompts==n+1,"no reuse in another project");
                var bytes=File.ReadAllBytes(audio);bytes[bytes.Length-1]^=1;File.WriteAllBytes(audio,bytes);
                call(input);
                Test(prompts==n+2,"changed bytes require a new upload confirmation");
                cache.until=0;call(input);
                Test(prompts==n+3,"expired approval cannot be used");
                api.timeout=true;var before=transport.releases;
                var uncertain=IO.Serialize(call(create));
                Test(uncertain.Contains("confirming") && transport.releases==before && IO.Serialize(call(create))==uncertain &&
                    api.orders==3,"uncertain submission retains media and never replays");
                api.timeout=false;api.rejected=true;
                var refused=new Dictionary<string,object>(input){{"prompt","Reject this order"}};
                Test(Denied(()=>call(refused)) && transport.releases==before+3 &&
                    api.orders==4,"definitive channel rejection promptly reclaims all three local references");
                var revoked=new CancellationTokenSource();
                int sends=transport.sends;
                using(var selection=new VideoUploads("test-session","test",cache,transport,(files,destination,token)=>{
                    revoked.Cancel();return true;
                },()=>{},revoked.Token,mode,models,true,input)){
                    Test(Denied(()=>selection.Resolve()) && sends==transport.sends,"cancel after selecting files never starts upload");
                }
                revoked.Dispose();
                var combo=new Dictionary<string,object>{{"first_frame_url","https://cdn.example.test/start.png"},{"last_frame_path",image}};
                Test(IO.Serialize(call(combo)).Contains("首帧 + 尾帧") && transport.sends==sends+1,
                    "existing HTTPS and local frame can be combined without reuploading remote media");
                int prompted=prompts;
                mode=VideoUploadMode.Local;call(combo);
                Test(prompts==prompted+1 && transport.sends==sends+2 && transport.lastMode==VideoUploadMode.Local,
                    "provider change invalidates the RunningHub estimate");
                mode=VideoUploadMode.RunningHub;call(combo);
                Test(prompts==prompted+2 && transport.sends==sends+3 && transport.lastMode==VideoUploadMode.RunningHub,
                    "reconfirm before forwarding bytes previously approved for legacy hosting");
            }finally{IO.Root=old;}
        }
    }
}
