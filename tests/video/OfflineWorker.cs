// SPDX-License-Identifier: AGPL-3.0-only
// Linked only in an ephemeral, loopback-only TEST assembly. No production test mode.
using System;
using System.IO;
using System.Reflection;
using System.Threading;
namespace AIWhale {
    internal static class VideoConsent {
        internal static bool Ask(VideoInput input,VideoQuote quote,CancellationToken cancel){
            return !cancel.IsCancellationRequested && File.ReadAllText(IO.Data("mock-confirm.txt"))=="yes";
        }
    }
    internal static class OfflineWorker {
        internal static void FileFixture(string url,string path){
            if(url!="https://fixture.invalid/only.mp4?hidden=fixture" ||
               Path.GetDirectoryName(path)!=Path.Combine(Directory.GetParent(IO.Root).FullName,"project A","videos"))throw new InvalidOperationException();
            using(var src=File.OpenRead(IO.Data("fixture.mp4")))VideoDownload.Save(src,src.Length,path);
        }
        static int Main(string[] args){
            string me=Assembly.GetExecutingAssembly().Location;
            bool setup=args.Length==1 && args[0]=="init";
            IO.Root=setup?Path.GetDirectoryName(me):Directory.GetParent(Path.GetDirectoryName(me)).Parent.FullName;
            if(!Net.Site.StartsWith("http://127.0.0.1:",StringComparison.Ordinal) ||
               !File.Exists(IO.Data("isolated-fixture-only")))return 2;
            if(setup){
                var hash=IO.HashFile(me);
                var installed=VideoGrant.Executable(hash);
                Directory.CreateDirectory(Path.GetDirectoryName(installed));
                File.Copy(me,installed);
                var session="awdev_"+new string('e',64);
                IO.SaveSession(session);
                VideoGrant.Save(VideoGrant.Gate,new VideoGrant{mode=VideoPolicy.Mode,approved=true,
                    activation=Guid.NewGuid().ToString("N"),session_sha256=VideoPolicy.Digest(session),
                    device=7,group=33,models=VideoPolicy.Models,home=IO.Root,installation=IO.Root,helper_sha256=hash});
                return 0;
            }
            if(args.Length!=1 || args[0]!="stdio")return 2;
            new VideoMcp(Console.OpenStandardOutput()).Run(Console.OpenStandardInput());
            return 0;
        }
    }
}