// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace AIWhale {
    internal static partial class Suite {
        static void ImageRegistrationChecks(){
            string previous=Environment.GetEnvironmentVariable("CODEX_HOME"),root=IO.Root;
            string scratch=SourceFolder(),home=FolderIn(scratch,"MCP test home");
            EventWaitHandle hostEvent=null;
            try{
                IO.Root=FolderIn(scratch,"launcher");
                Environment.SetEnvironmentVariable("CODEX_HOME",home);
                string file=Path.Combine(home,"config.toml");
                string session="awdev_"+new string('d',64);
                var account=ImageFixture(true);
                var stop=CancellationToken.None;
                Action idle=()=>{};
                const string original="# local preferences\r\n[features]\r\nshell_tool=true\r\n[mcp_servers.notes]\r\ncommand='notes'\r\n";
                File.WriteAllText(file,original,IO.Utf8);
                IO.SaveSession(session);
                var initial=ImageFixture();
                var defaultApi=new ImageFixtureApi();
                Test(ImagePreference.DefaultOn(initial,home) && !ImagePreference.DefaultOn(account,home),
                    "only a new eligible device offers default images");
                var skill=Path.Combine(home,"skills","aigcwhale-imagegen","SKILL.md");
                Directory.CreateDirectory(Path.GetDirectoryName(skill));
                File.WriteAllText(skill,"personal");
                using(var conflict=new ImageLaunch()){
                    Test(!ImagePreference.DefaultOn(initial,home) &&
                        conflict.EnableDefault(defaultApi,initial,initial,session,home,idle)==null &&
                        defaultApi.writes==0 && File.ReadAllText(skill)=="personal",
                        "a personal Skill is preserved and never triggers automatic key creation");
                }
                File.Delete(skill);
                using(var staleOffer=new ImageLaunch()){
                    var mismatch=new ImageFixtureApi();
                    mismatch.before.image.models=new[]{ImageSecond};
                    Test(staleOffer.EnableDefault(mismatch,initial,initial,session,home,idle)==null &&
                        mismatch.writes==0 && ImagePreference.DefaultOn(initial,home),
                        "stale model list blocks preflight without consuming default activation");
                }
                var initialRoot=IO.Root;
                try{
                    // Keep the fixture no deeper than the launcher directory.
                    // Helper installation also needs room for a temporary file.
                    IO.Root=FolderIn(scratch,"lost");
                    IO.SaveSession(session);
                    using(var uncertain=new ImageLaunch()){
                        var lost=new ImageFixtureApi{missingReceipt=true};
                        Test(uncertain.EnableDefault(lost,initial,initial,session,home,idle)==null &&
                            !ImagePreference.DefaultOn(initial,home) &&
                            uncertain.EnableDefault(lost,initial,initial,session,home,idle)==null &&
                            lost.writes==1,"a missing receipt does not trigger automatic re-enrolment");
                    }
                }finally{IO.Root=initialRoot;}
                using(var automatic=new ImageLaunch()){
                    var first=automatic.EnableDefault(defaultApi,initial,initial,session,home,idle);
                    Test(ImageAccount.Enabled(first) && defaultApi.writes==1 &&
                        ImagePreference.Read(first,session,home).model=="" &&
                        File.ReadAllText(file)==original,"first launch confirms default auto once without changing configuration");
                    ImagePreference.Clear();
                    Test(!ImagePreference.DefaultOn(initial,home) &&
                        automatic.EnableDefault(defaultApi,initial,initial,session,home,idle)==null && defaultApi.writes==1,
                        "legacy cleared choice and manual disable prevent automatic re-enrolment");
                }
                ImagePreference.Save(account,session,ImageFirst,false,home);
                var pref=ImagePreference.Read(account,session,home);
                int starts=0;
                ProcessStartInfo command=null;
                bool armedAtStart=false;
                Func<ProcessStartInfo,string> fakeHost=info=>{
                    ++starts;
                    command=info;
                    var bound=Newtonsoft.Json.Linq.JObject.Parse(IO.Utf8.GetString(IO.Unprotect(IO.Data("image-access.dpapi"))));
                    if(hostEvent!=null)hostEvent.Dispose();
                    hostEvent=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\AIWhale.Image."+(string)bound["activation"]);
                    armedAtStart=ImageRegistration.Applied(home,pref);
                    return "READY";
                };
                Test(pref.model==ImageFirst && !pref.reviewed &&
                    ImagePreference.Read(account,session+"x",home)==null,"image choice belongs only to its paired device");
                var other=FolderIn(scratch,"different Codex home");
                Test(ImagePreference.Read(account,session,other)==null,"new Codex home cannot inherit image consent");
                var previousChoice=ImagePreference.Read(account,session,home);
                previousChoice.mode=null;
                IO.Protect(IO.Data("image-choice.dpapi"),IO.Utf8.GetBytes(IO.Serialize(previousChoice)));
                Test(ImagePreference.Read(account,session,home)==null,"old remote consent does not enable local storage");
                ImagePreference.Save(account,session,ImageFirst,false,home);
                using(var legacy=new ImageLaunch(fakeHost)){
                    var remote=ImageFixture(true);
                    remote.image.mode="async";
                    legacy.Select(remote,session);
                    Test(legacy.Prepare(home,original)==original && legacy.Executable==null && legacy.Warning.Contains("升级"),
                        "an old gateway leaves chat intact and requests an upgrade");
                }
                using(var limited=new ImageLaunch(fakeHost)){
                    var restricted=ImageAccount.ReadStatus(IO.Parse<System.Collections.Generic.Dictionary<string,object>>(
                        @"{""device_id"":7,""image"":{""enabled"":true,""available"":false,""can_submit"":false,""can_poll"":false}}"));
                    limited.Select(restricted,session);
                    Test(limited.Prepare(home,original)==original && limited.Executable==null && limited.Warning.Contains("关闭生图"),
                        "a restricted device keeps chat and the off switch without requesting unavailable consent");
                }
                Action launch=()=>{
                    int previousStarts=starts;
                    using(var images=new ImageLaunch(fakeHost)){
                        images.Select(account,session);
                        Test(SharedConfig.Apply(true,false,idle,null,stop,true,images).ok &&
                            images.Executable!=null && images.Warning==null,"shared switch commits verified image MCP");
                        Test(!ImageRegistration.Applied(home,pref),"config publication by itself does not authorize requests");
                        images.Activate(home,account);
                        Test(images.HostReady && images.Warning==null && starts==previousStarts+1 && armedAtStart &&
                            command.FileName==images.Executable && command.Arguments=="local-host" &&
                            command.WorkingDirectory==Path.GetDirectoryName(images.Executable) &&
                            command.CreateNoWindow && !command.UseShellExecute && command.RedirectStandardOutput &&
                            !command.EnvironmentVariables.ContainsKey("CODEX_HOME") &&
                            !command.EnvironmentVariables.ContainsKey("AIGCWHALE_API_KEY"),
                            "one independent verified host starts after the grant with no launcher credentials");
                    }
                };
                launch();
                var provider=new Provider(home);
                var active=provider.Read();
                Test(ImageRegistration.Applied(home,pref) && provider.State()=="relay" &&
                    ImageMcpConfig.Marked(IO.Utf8.GetString(active)) && !IO.Utf8.GetString(active).Contains("awdev_"),
                    "AI Whale launch arms the MCP with no credential in TOML");
                var gate=IO.Data("image-access.dpapi");
                var grantBytes=IO.Unprotect(gate);
                var grant=Newtonsoft.Json.Linq.JObject.Parse(IO.Utf8.GetString(grantBytes));
                var activation=(string)grant["activation"];
                Test(!hostEvent.WaitOne(0) && ImageRegistration.HostReady(activation) && !hostEvent.WaitOne(0),
                    "checking the local host never wakes it");
                hostEvent.Set();
                Test(ImageRegistration.HostReady(activation) && hostEvent.WaitOne(0),
                    "checking the host never consumes a pending dispatch");
                hostEvent.Dispose();
                Test(!ImageRegistration.Applied(home,pref) && !ImageRegistration.HostReady(activation),
                    "a persisted grant alone is not a running host after reboot");
                hostEvent=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\AIWhale.Image."+activation);
                foreach(string bad in new[]{null,"",activation.Substring(1),new string('A',32),activation+"\n"})
                    Test(!ImageRegistration.HostReady(bad),"invalid host activation is ignored");
                grant["group_id"]=15;
                IO.Protect(gate,IO.Utf8.GetBytes(grant.ToString()));
                Test(!ImageRegistration.Applied(home,pref),"a different image group cannot appear active");
                grant.Remove("group_id");
                grant["version"]=1;
                IO.Protect(gate,IO.Utf8.GetBytes(grant.ToString()));
                Test(!ImageRegistration.Applied(home,pref),"legacy opt-in without a billing group cannot appear active");
                IO.Protect(gate,grantBytes);
                Test(Denied(()=>ImageRegistration.RequireHome(other)),"do not provision a second home over an existing image registration");
                Test(IO.Unprotect(SharedConfig.ArchiveFor(home,IO.Utf8.GetBytes(original))).SequenceEqual(IO.Utf8.GetBytes(original)),
                    "channel and image registration share the verified original backup");
                // Simulate a launcher upgrade with the old activation still serving
                // work. Its owner, grant and TOML agree, even the protocol matches.
                var oldBytes=IO.Utf8.GetBytes("previous helper build");
                var oldHash=IO.Hash(oldBytes);
                var oldExe=IO.Data(Path.Combine("ImageMcp","v"+ImageMcp.Version+"-"+oldHash,"WhaleImageMcp.exe"));
                Directory.CreateDirectory(Path.GetDirectoryName(oldExe));
                File.WriteAllBytes(oldExe,oldBytes);
                var oldConfig=IO.Utf8.GetBytes(ImageMcpConfig.Plan(IO.Utf8.GetString(active),oldExe,command.FileName));
                ImageRegistration.Begin(home,oldExe);
                IO.Write(file,oldConfig,active);
                ImageRegistration.Complete(home,oldExe);
                var oldGrant=Newtonsoft.Json.Linq.JObject.Parse(IO.Utf8.GetString(grantBytes));
                oldGrant["helper_sha256"]=oldHash;
                IO.Protect(gate,IO.Utf8.GetBytes(oldGrant.ToString()));
                var savedGrant=File.ReadAllBytes(gate);
                Test(!ImageRegistration.Applied(home,pref) && ImageRegistration.HostReady(activation) &&
                    File.ReadAllBytes(gate).SequenceEqual(savedGrant) && provider.Read().SequenceEqual(oldConfig),
                    "same-version old helper is pending upgrade without revoking its in-flight work");
                launch();
                Test(ImageRegistration.Applied(home,pref) && provider.Read().SequenceEqual(active) &&
                    File.ReadAllBytes(oldExe).SequenceEqual(oldBytes),
                    "guarded relaunch publishes the current helper without deleting the old executable");
                launch();
                Test(provider.Read().SequenceEqual(active),"repeated launches produce one identical registration");
                ImageRegistration.Uninstall(idle,Path.Combine(scratch,"unrelated installation"));
                Test(ImageRegistration.Applied(home,pref) && provider.Read().SequenceEqual(active) &&
                    ImagePreference.Read(account,session,home)!=null,
                    "other installer cannot detach active image MCP");
                var owner=IO.Data("image-owner.dpapi");
                Test(ImageRegistration.Plain(other,active)==active,"a different home cannot adopt the image registration");
                File.Delete(owner);
                Test(Denied(()=>ImageRegistration.Uninstall(idle,ImageRegistration.Installation)) &&
                    provider.Read().SequenceEqual(active),"uninstall refuses to ignore an active grant without ownership evidence");
                // A deleted install can leave Codex with the last registration but
                // without the local owner or even the versioned helper directory.
                File.Delete(oldExe);
                IO.Write(file,oldConfig,active);
                var orphan=IO.Utf8.GetString(oldConfig);
                var unmanaged=ImageMcpConfig.Plan(original,Path.Combine(scratch,"external","WhaleImageMcp.exe"));
                foreach(var unsafeText in new[]{unmanaged,orphan.Replace(oldHash,"not-a-digest"),
                    orphan.Replace("stdio","custom"),orphan+"enabled = false\n",orphan.Replace("# <<<","# invalid"),
                    orphan.Replace("# >>>","# invalid"),orphan+"\n# >>> AI Whale launcher / image MCP v1\n",
                    "notes='''"+ImageMcpConfig.Plan("",oldExe)+"'''",
                    "[mcp_servers.ai_whale_image]\ncommand='"+oldExe+"'\nargs=['stdio']\n"}){
                    var bytes=IO.Utf8.GetBytes(unsafeText);
                    Test(ImageRegistration.Plain(home,bytes)==bytes,"never adopt foreign, ambiguous or customized image settings");
                }
                var preflight=IO.Utf8.GetString(ImageRegistration.Plain(home,provider.Read()));
                Test(!ImageMcpConfig.Marked(preflight) && Provider.SharedPlain(preflight)==original &&
                    !File.Exists(owner) && provider.Read().SequenceEqual(oldConfig) && !ImageRegistration.Applied(home,pref),
                    "reinstall preflight recognizes a leftover image block without writing or authorizing it");
                using(ImageMcp.Prepare(home,preflight)){}
                launch();
                Test(ImageRegistration.Applied(home,pref) && provider.Read().SequenceEqual(active) &&
                    !File.Exists(oldExe) && IO.Unprotect(SharedConfig.ArchiveFor(home,oldConfig)).SequenceEqual(oldConfig),
                    "reinstall archives the original and replaces only the obsolete image helper");
                IO.Write(file,oldConfig,active);
                launch();
                Test(provider.Read().SequenceEqual(active),"a stale owner for a different helper build is repaired");
                // Codex CLI appends a new tool before the closing image marker.
                const string added="\n# added by Codex\n[mcp_servers.reader]\ncommand = 'reader'\n[projects.'D:\\demo']\ntrust_level = 'trusted'\n";
                const string imageEnd="# <<< AI Whale launcher / image MCP v1";
                var moved=orphan.Replace(imageEnd,added+imageEnd).Replace("args = [\"stdio\"]","args=['stdio']").TrimEnd();
                IO.Protect(owner,IO.Utf8.GetBytes("{}"));
                IO.Write(file,IO.Utf8.GetBytes(moved),active);
                launch();
                Test(ImageRegistration.Applied(home,pref) && File.ReadAllText(file).Contains(added) &&
                    !File.ReadAllText(file).Contains(oldHash),"cleared owner and moved end marker preserve intervening tables");
                ImageRegistration.Uninstall(idle,ImageRegistration.Installation);
                Test(!ImageMcpConfig.Marked(File.ReadAllText(file)) && File.ReadAllText(file).Contains(added),
                    "recovered registration can be uninstalled without deleting the user's MCP or projects");
                ImagePreference.Save(account,session,ImageFirst,false,home);
                File.WriteAllBytes(file,active);
                launch();
                Test(Denied(()=>ImageRegistration.Remove(()=>{throw new Notice("busy");})) &&
                    !ImageRegistration.Applied(home,pref) && provider.Read().SequenceEqual(active),
                    "running Codex blocks TOML cleanup but not local deactivation");
                ImageRegistration.Uninstall(idle,ImageRegistration.Installation);
                Test(!ImageMcpConfig.Marked(File.ReadAllText(file)) && provider.State()=="relay" &&
                    Provider.SharedPlain(File.ReadAllText(file))==original && IO.ReadSession()==session,
                    "uninstall removes only owned image block, preserving chat, user MCP and login");
                Test(ImagePreference.Read(account,session,home)==null,"reinstall requires new local image consent");
                ImagePreference.Save(account,session,ImageFirst,false,home);
                launch();
                Test(SharedConfig.Apply(false,false,idle,null,stop,true).ok && provider.State()=="direct" &&
                    File.ReadAllText(file)==original && !ImageRegistration.Applied(home,pref),
                    "switch to official removes image registration without touching another server");
                launch();
                var changed=File.ReadAllText(file).Replace("args = [\"stdio\"]","args = [\"changed\"]");
                File.WriteAllText(file,changed,IO.Utf8);
                Test(!ImageRegistration.Applied(home,pref),"an edited MCP entry no longer appears as active");
                Test(Denied(()=>ImageRegistration.Remove(idle)) && File.ReadAllText(file)==changed &&
                    !ImageRegistration.Applied(home,pref),"modified image block remains untouched and is no longer authorized");
                using(var edited=new ImageLaunch(fakeHost)){
                    edited.Select(account,session);
                    Test(SharedConfig.Apply(true,false,idle,null,stop,true,edited).ok && edited.Executable==null &&
                        !String.IsNullOrEmpty(edited.Warning) && Provider.SharedPlain(File.ReadAllText(file))==Provider.SharedPlain(changed),
                        "a valid user-edited block does not prevent launching chat or get overwritten");
                }
                File.WriteAllText(file,original,IO.Utf8);
                launch();
                Test(SharedConfig.Apply(false,true,idle,null,stop).ok && File.ReadAllText(file)==original,
                    "shared restore retains unrelated preferences and drops image MCP");
                const string broken="[mcp_servers.unclosed\ncommand='user tool'\n";
                File.WriteAllText(file,broken,IO.Utf8);
                Test(Denied(()=>SharedConfig.Apply(true,false,idle,null,stop,true)) &&
                    File.ReadAllText(file)==broken && !SharedConfig.Pending(home),
                    "route replacement refuses to erase malformed user MCP settings");
                File.WriteAllText(file,original,IO.Utf8);
                int attempts=starts;
                using(var lost=new ImageLaunch(fakeHost)){
                    lost.Select(account,session);
                    SharedConfig.Apply(true,false,idle,null,stop,true,lost);
                    lost.Activate(home,ImageFixture(false),idle);
                    Test(starts==attempts && !String.IsNullOrEmpty(lost.Warning) && !ImageRegistration.Applied(home,pref) &&
                        provider.State()=="relay" && Provider.SharedPlain(File.ReadAllText(file))==original &&
                        IO.Utf8.GetString(IO.Unprotect(owner))=="{}",
                        "loss of image permission leaves chat and personal MCP without a disconnected image entry");
                }
                foreach(string reply in new[]{null,"READY ","ready","exception","READY"}){
                    bool attempted=false;
                    using(var failed=new ImageLaunch(info=>{
                        attempted=true;
                        if(reply=="exception")throw new IOException("private fixture text");
                        return reply;
                    })){
                        failed.Select(account,session);
                        SharedConfig.Apply(true,false,idle,null,stop,true,failed);
                        failed.Activate(home,account,idle);
                        Test(attempted && !failed.HostReady && !String.IsNullOrEmpty(failed.Warning) &&
                            !failed.Warning.Contains("private fixture text") && !ImageRegistration.Applied(home,pref) &&
                            IO.Utf8.GetString(IO.Unprotect(gate))=="{}" && provider.State()=="relay" &&
                            Provider.SharedPlain(File.ReadAllText(file))==original && IO.Utf8.GetString(IO.Unprotect(owner))=="{}" &&
                            IO.ReadSession()==session && ImagePreference.Read(account,session,home).model==pref.model,
                            "timeout, bad greeting or READY without this event removes only the failed image registration");
                    }
                }
                foreach(var race in new[]{"busy","config","owner","grant"}){
                    using(var failed=new ImageLaunch(info=>null)){
                        failed.Select(account,session);
                        SharedConfig.Apply(true,false,idle,null,stop,true,failed);
                        var expected=provider.Read();
                        var receipt=File.ReadAllBytes(owner);
                        int guards=0;
                        Action interrupted=()=>{
                            if(++guards!=2)return;
                            if(race=="busy")throw new Notice("busy");
                            if(race=="config"){
                                File.AppendAllText(file,"# later preference\r\n",IO.Utf8);
                                expected=provider.Read();
                            }else if(race=="owner"){
                                ImageRegistration.Begin(home,failed.Executable);
                                ImageRegistration.Complete(home,failed.Executable);
                                receipt=File.ReadAllBytes(owner);
                            }else IO.Protect(gate,grantBytes);
                        };
                        Test(Denied(()=>failed.Activate(home,account,interrupted)) && guards==2 &&
                            provider.Read().SequenceEqual(expected) && File.ReadAllBytes(owner).SequenceEqual(receipt) &&
                            (race!="grant" || IO.Unprotect(gate).SequenceEqual(grantBytes)),
                            "failed host cannot remove a changed registration: "+race);
                        if(race=="config")IO.Write(file,active,expected);
                    }
                }
                using(var delayed=new ImageLaunch(info=>{launch();return "READY";})){
                    delayed.Select(account,session);
                    SharedConfig.Apply(true,false,idle,null,stop,true,delayed);
                    Test(Denied(()=>delayed.Activate(home,account,idle)) && !delayed.HostReady &&
                        ImageRegistration.Applied(home,pref) && provider.Read().SequenceEqual(active),
                        "an unrelated READY cannot adopt or revoke a newer live grant");
                }
                using(var aborted=new ImageLaunch(fakeHost)){
                    aborted.Select(account,session);
                    SharedConfig.Apply(true,false,idle,null,stop,true,aborted);
                    aborted.Activate(home,account);
                    aborted.Abort();
                    Test(!aborted.HostReady && !ImageRegistration.Applied(home,pref),"a failed desktop handoff revokes its new image grant");
                }
                using(var older=new ImageLaunch(fakeHost)){
                    older.Select(account,session);
                    SharedConfig.Apply(true,false,idle,null,stop,true,older);
                    older.Activate(home,account);
                    launch();
                    older.Abort();
                    Test(ImageRegistration.Applied(home,pref),"an older failed launch cannot revoke a newer activation");
                }
                SharedConfig.Apply(false,true,idle,null,stop);
                using(var resume=new ImageLaunch(fakeHost)){
                    var paused=ImageFixture(true);
                    paused.image.available=false;
                    paused.image.can_submit=false;
                    resume.Select(paused,session);
                    SharedConfig.Apply(true,false,idle,null,stop,true,resume);
                    resume.Activate(home,paused);
                    Test(resume.HostReady && !ImageAccount.Available(paused) && ImageRegistration.Applied(home,pref),
                        "an already confirmed device can inspect local results when new submissions are paused");
                }
                SharedConfig.Apply(false,true,idle,null,stop);
                const string foreign="[mcp_servers.ai_whale_image]\ncommand='personal'\n";
                File.WriteAllText(file,foreign,IO.Utf8);
                using(var conflict=new ImageLaunch(fakeHost)){
                    conflict.Select(account,session);
                    Test(SharedConfig.Apply(true,false,idle,null,stop,true,conflict).ok &&
                        conflict.Executable==null && !String.IsNullOrEmpty(conflict.Warning) &&
                        Provider.SharedPlain(File.ReadAllText(file))==foreign,"foreign image MCP blocks only automatic image registration");
                }
                SharedConfig.Apply(false,true,idle,null,stop);
                File.WriteAllText(file,original,IO.Utf8);
                using(var images=new ImageLaunch(fakeHost)){
                    images.Select(account,session);
                    bool blocked=false;
                    Action interrupt=()=>{
                        if(!blocked && ImageMcpConfig.Marked(File.ReadAllText(file))){
                            blocked=true;throw new Notice("simulated interruption");
                        }
                    };
                    Test(Denied(()=>SharedConfig.Apply(true,false,interrupt,null,stop,true,images)) &&
                        blocked && SharedConfig.Pending(home) && File.ReadAllText(file)==original,
                        "interruption restores exact pre-image TOML and keeps channel recovery marker");
                }
                Test(SharedConfig.Apply(false,true,idle,null,stop).ok && !SharedConfig.Pending(home) &&
                    !ImageMcpConfig.Marked(File.ReadAllText(file)),"restore resolves interrupted image publication");
                ImageRegistration.Uninstall(idle,ImageRegistration.Installation);
                Test(ImagePreference.Read(account,session,home)==null && File.ReadAllText(file)==original,
                    "uninstall also clears preference when the image registration was already removed");
            }finally{
                if(hostEvent!=null)hostEvent.Dispose();
                IO.Root=root;
                Environment.SetEnvironmentVariable("CODEX_HOME",previous);
            }
        }
    }
}
