// SPDX-License-Identifier: AGPL-3.0-only
// Compiled only into Suite.exe. Production always requires the pinned digest.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AIWhale {
    internal static partial class CuratedMarket {
        internal static byte[] DownloadFixture(Stream data,long length,string url=Address,HttpStatusCode status=HttpStatusCode.OK){
            return ReadArchive(new Uri(url),status,length,data);
        }
        internal static bool ShortCopyRejected(int actual,int declared){
            using(var input=new MemoryStream(new byte[actual]))
            using(var output=new MemoryStream()){
                try{CopyEntry(input,output,declared,new byte[100]);return false;}
                catch(Notice){return output.Length<=declared;}
            }
        }
        internal static bool ExtractFixture(string home,string stage,byte[] bytes){
            var created=new List<CreatedPath>();
            try{Extract(bytes,stage,created);return true;}
            catch(Notice){return false;}
            catch(InvalidDataException){return false;}
            finally{CleanStage(home,stage,created);}
        }
        internal static bool ReplaceFixture(string home,string stage,string backup,Func<bool> verify){
            return Commit(home,stage,backup,verify,CurrentDirectoryId(home),Identity(stage));
        }
    }

    internal static partial class Suite {
        sealed class InterruptedMarketStream:MemoryStream {
            internal InterruptedMarketStream():base(new byte[32768]){}
            public override int Read(byte[] buffer,int offset,int count){
                if(Position>0)throw new IOException("private-fixture-detail");
                return base.Read(buffer,offset,count);
            }
        }
        const string MarketPrefix="plugins-"+CuratedMarket.Revision+"/";
        const string DemoPlugin="{\"name\":\"demo\",\"source\":{\"source\":\"local\",\"path\":\"./plugins/demo\"}}";
        static string CatalogJson(bool api,string entry=DemoPlugin){
            return "{\"name\":\"openai-"+(api?"api-":"")+"curated\",\"plugins\":["+entry+"]}";
        }
        static Dictionary<string,string> CatalogFiles(){
            return new Dictionary<string,string>{
                {".agents/plugins/marketplace.json",CatalogJson(false)},
                {".agents/plugins/api_marketplace.json",CatalogJson(true)},
                {"plugins/demo/.codex-plugin/plugin.json","{\"name\":\"demo\"}"}
            };
        }
        static void PutCatalog(string path,string label){
            foreach(var pair in CatalogFiles()){
                string file=Path.Combine(path,pair.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file,pair.Value,IO.Utf8);
            }
            File.WriteAllText(Path.Combine(path,"version.txt"),label,IO.Utf8);
        }
        static byte[] CatalogZip(string extra=null,int attributes=0,string value=""){
            using(var bytes=new MemoryStream()){
                using(var zip=new ZipArchive(bytes,ZipArchiveMode.Create,true)){
                    foreach(var pair in CatalogFiles()){
                        var entry=zip.CreateEntry(MarketPrefix+pair.Key);
                        using(var writer=new StreamWriter(entry.Open(),IO.Utf8))writer.Write(pair.Value);
                    }
                    if(extra!=null){
                        var entry=zip.CreateEntry(MarketPrefix+extra);
                        entry.ExternalAttributes=attributes;
                        using(var writer=new StreamWriter(entry.Open(),IO.Utf8))writer.Write(value);
                    }
                }
                return bytes.ToArray();
            }
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        static extern SafeFileHandle CreateFileW(string name,uint access,uint share,IntPtr security,uint mode,uint flags,IntPtr template);
        static SafeFileHandle LockMarket(string path){
            return CreateFileW(path,0x80000000,3,IntPtr.Zero,3,0x02000000,IntPtr.Zero);
        }
        static void MarketSafetyTests(){
            string home=FolderIn(IO.Root,"市场 测试 🐳"),tmp=FolderIn(home,".tmp");
            string dest=Path.Combine(tmp,"plugins"),stage=Path.Combine(tmp,"whale-new-fixture");
            string backup=Path.Combine(tmp,"whale-before-fixture");
            PutCatalog(dest,"old");
            var previous=Fingerprint(dest);
            Func<bool> intact=()=>Directory.Exists(dest) && CuratedMarket.Valid(dest) && Fingerprint(dest)==previous;
            Func<string,bool> owns=path=>CuratedMarket.OwnEntry(home,new MarketEntry{name="openai-curated",root=path});
            Test(intact() && owns(@"\\?\"+dest) && owns(dest.ToUpperInvariant().Replace('\\','/')+"/") &&
                 CuratedMarket.HasManifest(@"\\?\"+dest),"extended drive, case and slash variants resolve to one local market");
            Test(new[]{null,"",dest+"-remote",dest+" ",dest+".",dest+@"\..\plugins",dest+@"\.",dest+":data",
                 @"\\host\share\plugins",@"\\?\UNC\host\plugins",@"\\.\C:\plugins", @"C:plugins",@"\plugins",
                 dest.Replace(@"\.tmp\",@"\CON\.tmp\"),dest.Replace(@"\.tmp\",@"\foo\..\.tmp\")}
                 .All(path=>!owns(path)),"foreign, network, device, ambiguous and traversal roots are not official");
            var remote=new MarketEntry{name="openai-api-curated",root=dest+"-remote"};
            Test(!CuratedMarket.Inspect(home,new[]{remote}).repair && !CuratedMarket.Inspect(home,new[]{remote}).ok,
                 "a remote catalog cannot authorize a local directory swap");

            var bad=CatalogZip();
            Test(Denied(()=>CuratedMarket.DownloadFixture(new MemoryStream(bad),bad.Length+1)) &&
                 Denied(()=>CuratedMarket.DownloadFixture(new MemoryStream(bad),-1)) &&
                 Denied(()=>CuratedMarket.DownloadFixture(new MemoryStream(bad),bad.Length)) &&
                 Denied(()=>CuratedMarket.DownloadFixture(new MemoryStream(bad),128L*1024*1024+1)) &&
                 Denied(()=>CuratedMarket.Install(home,bad,()=>true,text=>{})) && intact(),"truncated, oversize and wrong-hash archives cannot affect the old market");
            var unused=new MemoryStream(bad);
            Test(Denied(()=>CuratedMarket.DownloadFixture(unused,bad.Length,CuratedMarket.Address+"?other")) &&
                Denied(()=>CuratedMarket.DownloadFixture(unused,bad.Length,CuratedMarket.Address,HttpStatusCode.PartialContent)) &&
                Denied(()=>CuratedMarket.DownloadFixture(unused,bad.Length,CuratedMarket.Address,HttpStatusCode.Redirect)) &&
                unused.Position==0,"unexpected origin or response status rejected before reading");
            bool interrupted=false;
            try{CuratedMarket.DownloadFixture(new InterruptedMarketStream(),-1);}
            catch(Notice notice){interrupted=notice.Message.Contains("中断") && !notice.Message.Contains("private-fixture");}
            Test(interrupted && intact() && !Directory.Exists(stage),"interrupted stream stops before staging without exposing IO details");

            Test(CuratedMarket.ExtractFixture(home,stage,bad) && !Directory.Exists(stage),"valid synthetic ZIP stages and cleans up");
            Test(new[]{"/","x//y","x/./y","x/../y","x%2fy","COM¹.txt","aux .txt","CONOUT$","NUL",
                 "a:b","a\\b",".GiT/hooks","bad. ",".AGENTS/plugins/marketplace.json",
                 "plugins/demo/.codex-plugin/plugin.json","plugins/demo/.codex-plugin/plugin.json/child",
                 "plugins/demo","plugins/demo/.codex-plugin"}.All(x=>!CuratedMarket.ExtractFixture(home,stage,CatalogZip(x))) &&
                 !Directory.Exists(stage) && intact(),"unsafe names, repeated names and file versus folder collisions never extract");
            Test(!CuratedMarket.ExtractFixture(home,stage,CatalogZip("link",unchecked((int)0xa0000000))) &&
                 !CuratedMarket.ExtractFixture(home,stage,CatalogZip("junction",0x400)) &&
                 !CuratedMarket.ExtractFixture(home,stage,CatalogZip("pipe",0x10000000)) &&
                 !CuratedMarket.ExtractFixture(home,stage,CatalogZip("directory/",0,"data")) &&
                 !CuratedMarket.ExtractFixture(home,stage,bad.Take(bad.Length/2).ToArray()) &&
                 CuratedMarket.ShortCopyRejected(8,7) && CuratedMarket.ShortCopyRejected(6,7) && intact(),
                 "special files, broken ZIP and forged sizes refused");

            PutCatalog(stage,"new");
            string manifest=Path.Combine(stage,".agents","plugins","api_marketplace.json");
            Test(new[]{CatalogJson(true,DemoPlugin+","+DemoPlugin),CatalogJson(true).Replace("./plugins/","./other/../plugins/"),
                CatalogJson(true).Replace("\"source\":\"local\"","\"source\":\"other\",\"source\":\"local\""),
                CatalogJson(true).Replace("\"local\"","\"other\""),CatalogJson(false),"{}",new string('x',1024*1024+1)}
                .All(json=>{File.WriteAllText(manifest,json,IO.Utf8);return !CuratedMarket.Valid(stage);}) &&
                Denied(()=>CuratedMarket.ReplaceFixture(home,stage,backup,()=>true)) && intact(),
                "both manifests must match and cannot contain duplicate fields, unknown sources or unsafe paths");
            PutCatalog(stage,"new");
            Test(PreflightHardLink(Path.Combine(tmp,"second-name"),manifest,IntPtr.Zero) && !CuratedMarket.Valid(stage),
                "hard-linked manifest rejected");
            File.Delete(Path.Combine(tmp,"second-name"));
            var conflict=FolderIn(IO.Root,"file-conflict");
            File.WriteAllText(Path.Combine(conflict,".tmp"),"preserve");
            Test(!CuratedMarket.Inspect(conflict,new MarketEntry[0]).repair &&
                 File.ReadAllText(Path.Combine(conflict,".tmp"))=="preserve","regular file in place of the parent blocks repair");
            var linked=FolderIn(IO.Root,"linked-market");
            var link=new ProcessStartInfo("powershell.exe","-NoProfile -NonInteractive -Command \"New-Item -ItemType Junction -Path $env:MARKET_LINK -Target $env:MARKET_TEST_ROOT | Out-Null\""){
                CreateNoWindow=true,UseShellExecute=false
            };
            link.EnvironmentVariables["MARKET_LINK"]=Path.Combine(linked,".tmp");
            link.EnvironmentVariables["MARKET_TEST_ROOT"]=tmp;
            using(var process=Process.Start(link)){
                Test(process.WaitForExit(15000) && process.ExitCode==0 && Directory.Exists(Path.Combine(linked,".tmp","plugins")) &&
                    !CuratedMarket.Inspect(linked,new MarketEntry[0]).repair &&
                    !CuratedMarket.HasManifest(Path.Combine(linked,".tmp","plugins")) &&
                    !CuratedMarket.GitTarget(linked,"demo",null) && intact(),"junction ancestor cannot redirect market reads or writes");
            }
            bool called=false;
            using(var handle=LockMarket(dest)){
                Test(!handle.IsInvalid && Denied(()=>CuratedMarket.ReplaceFixture(home,stage,backup,()=>{called=true;return true;})) &&
                     !called && intact() && !Directory.Exists(backup),"occupied old directory is never overwritten");
            }
            using(var handle=LockMarket(stage)){
                Test(!handle.IsInvalid && Denied(()=>CuratedMarket.ReplaceFixture(home,stage,backup,()=>{called=true;return true;})) &&
                     !called && intact() && !Directory.Exists(backup),"failed staging rename restores the old directory and file timestamps");
            }
            Test(Denied(()=>CuratedMarket.ReplaceFixture(home,stage,backup,()=>{
                called=true;
                File.WriteAllText(Path.Combine(dest,"unexpected.txt"),"preserve");
                throw new IOException("private CLI message");
            })) && called && intact() && File.ReadAllText(Path.Combine(stage,"unexpected.txt"))=="preserve",
                 "CLI exception restores previous catalog and retains new files separately");
            Test(Denied(()=>CuratedMarket.ReplaceFixture(home,stage,backup,()=>{
                File.WriteAllText(Path.Combine(dest,".agents","plugins","marketplace.json"),"{}");return true;
            })) && intact(),"a positive CLI result cannot hide a damaged replacement");
            PutCatalog(stage,"new");
            Test(CuratedMarket.ReplaceFixture(home,stage,backup,()=>true) && CuratedMarket.Valid(dest) &&
                CuratedMarket.Valid(backup) && File.ReadAllText(Path.Combine(dest,"version.txt"))=="new" &&
                File.ReadAllText(Path.Combine(backup,"version.txt"))=="old","retry succeeds with original fully usable in separate backup");
            PutCatalog(stage,"more");
            Test(Denied(()=>CuratedMarket.ReplaceFixture(home,stage,backup,()=>true)) &&
                File.ReadAllText(Path.Combine(backup,"version.txt"))=="old","existing backup is never overwritten");
            string older=backup+"-occupied";
            SafeFileHandle lockNew=null;
            bool warned=false;
            try{
                CuratedMarket.ReplaceFixture(home,stage,older,()=>{
                    lockNew=LockMarket(dest);return false;
                });
            }catch(Notice e){warned=e.Message.Contains(Path.GetFileName(older));}
            finally{if(lockNew!=null)lockNew.Dispose();}
            Test(warned && CuratedMarket.Valid(older) && File.ReadAllText(Path.Combine(older,"version.txt"))=="new",
                "blocked rollback explicitly identifies the preserved backup");
            var prior=backup+"-racing";
            PutCatalog(stage,"expected");
            Test(Denied(()=>CuratedMarket.ReplaceFixture(home,stage,prior,()=>{
                Directory.Move(dest,stage+"-moved");
                PutCatalog(dest,"unrelated");
                return true;
            })) && File.ReadAllText(Path.Combine(dest,"version.txt"))=="unrelated" &&
                File.ReadAllText(Path.Combine(prior,"version.txt"))=="more" &&
                File.ReadAllText(Path.Combine(stage+"-moved","version.txt"))=="expected",
                "concurrent replacement is neither accepted nor moved during rollback");
        }
    }
}
