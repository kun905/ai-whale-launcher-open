// SPDX-License-Identifier: AGPL-3.0-only
// Compiled only into the loopback interop fixture, never into the launcher.
using System;
using System.IO;
using System.Linq;
namespace AIWhale {
    static class InteropFixture {
        static int Main(string[] args) {
            try{
                var here=AppDomain.CurrentDomain.BaseDirectory;
                if(!new Uri(Net.Site).IsLoopback || !File.Exists(Path.Combine(here,"port.txt")))return 2;
                IO.Root=Path.Combine(here,"device");
                var home=Path.Combine(here,"codex");
                Environment.SetEnvironmentVariable("CODEX_HOME",home);
                var session="awdev_"+new string('b',64);
                var api=new RelayApi();
                var first=api.Status(session);
                if(first.device_id!=9 || first.group_id!=6 || first.image.group_id!=14 ||
                    first.image.mode!="local" || first.image.can_poll || !ImageAccount.Available(first))return 3;
                var cfg=new Provider(home);
                if(args[0]=="disable"){
                    ImageRegistration.Remove(()=>{});
                    ImagePreference.Clear();
                    var off=ImageAccount.Change(api,session,first,"image-disable","",()=>{});
                    return !ImageAccount.Enabled(off) && IO.ReadSession()==session &&
                        !ImageMcpConfig.Marked(IO.Utf8.GetString(cfg.Read()))?0:4;
                }
                if(!File.Exists(IO.SessionFile))IO.SaveSession(session);
                Action guard=()=>{if(IO.ReadSession()!=session)throw new InvalidDataException();};
                if(args[0]!="enable" && args[0]!="model" && args[0]!="default")return 5;
                var before=cfg.Read();
                string plain=IO.Utf8.GetString(ImageRegistration.Plain(home,before));
                using(ImageMcp.Prepare(home,plain)){}
                var model=args.Length>1?args[1]:"";
                Account active;
                if(args[0]=="default"){
                    using(var launch=new ImageLaunch())active=launch.EnableDefault(api,first,first,session,home,guard);
                    if(active==null || ImagePreference.Read(active,session,home).model!="")return 11;
                }else{
                    active=ImageAccount.Change(api,session,first,"image-"+args[0],model,guard);
                    ImagePreference.Save(active,session,model,false,home);
                }
                if(!active.image.can_submit || active.image.can_poll || active.image.mode!="local")return 9;
                // Keep the offline model provider, and use the launcher's actual
                // registration, executable verification and authorization handoff.
                using(var image=new ImageLaunch()){
                    image.Select(active,session);
                    var text=image.Prepare(home,plain);
                    if(image.Executable==null || text.Contains(session) || !ImageMcpConfig.Marked(text))return 6;
                    ImageRegistration.Begin(home,image.Executable);
                    IO.Write(cfg.FileName,IO.Utf8.GetBytes(text),before);
                    ImageRegistration.Complete(home,image.Executable);
                    image.Activate(home,api.Status(session));
                    var gate=IO.Data("image-access.dpapi");
                    if(!image.HostReady || !String.IsNullOrEmpty(image.Warning) || !File.Exists(gate))return 7;
                    var grant=Newtonsoft.Json.Linq.JObject.Parse(IO.Utf8.GetString(IO.Unprotect(gate)));
                    if(!ImageRegistration.HostReady((string)grant["activation"]))return 10;
                }
                return 0;
            }catch(Exception e){
                Console.Error.WriteLine("Interop driver: "+e.GetType().Name);
                return 8;
            }
        }
    }
}
