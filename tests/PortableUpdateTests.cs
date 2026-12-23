// SPDX-License-Identifier: AGPL-3.0-only
// Synthetic release only. No calls to the production release endpoints or to
// the installed launcher. The test restart delegate checks the committed files.
using System;
using System.CodeDom.Compiler;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Microsoft.CSharp;

namespace AIWhale {
    internal static partial class Suite {
        static byte[] PortableFixtureExe(string home){
            string exe=Path.Combine(home,"portable-fixture.exe");
            using(var provider=new CSharpCodeProvider()){
                var options=new CompilerParameters{GenerateExecutable=true,OutputAssembly=exe};
                var result=provider.CompileAssemblyFromSource(options,
                    "using System.Reflection;[assembly:AssemblyFileVersion(\"7.8.9.0\")]"+
                    "[assembly:AssemblyCompany(\"AI Whale\")][assembly:AssemblyProduct(\"AI Whale 启动器\")]"+
                    "static class Fixture { static void Main(){} }");
                if(result.Errors.HasErrors)throw new Exception("Portable update fixture build failed");
            }
            return File.ReadAllBytes(exe);
        }
        static byte[] PortableArchive(byte[] exe,string fault=""){
            var names=new[]{
                "AIWhaleLauncher.exe","portable.txt","WebView2Loader.dll","Tomlyn.dll","libzstd.dll",
                "Microsoft.Web.WebView2.Core.dll","Microsoft.Web.WebView2.WinForms.dll","Newtonsoft.Json.dll",
                "LICENSE","NOTICE.md","使用说明.txt","只读检查.cmd","项目路径预览.cmd","licenses/Tomlyn.txt",
                "licenses/CodexPlusNative.txt","licenses/Newtonsoft.Json.txt","licenses/Zstandard.txt",
                "licenses/Codex-App-Manager.txt","licenses/WebView2.txt","licenses/NSIS.txt"
            };
            using(var bytes=new MemoryStream()){
                using(var zip=new ZipArchive(bytes,ZipArchiveMode.Create,true)){
                    foreach(string name in names){
                        if(fault=="missing" && name=="Tomlyn.dll")continue;
                        var entry=zip.CreateEntry(name);
                        if(name=="Tomlyn.dll" && fault=="symlink")entry.ExternalAttributes=unchecked((int)0xa0000000);
                        if(name=="Tomlyn.dll" && fault=="reparse")entry.ExternalAttributes=0x400;
                        byte[] data=name=="AIWhaleLauncher.exe"?exe:
                            name=="portable.txt"?IO.Utf8.GetBytes("AI Whale Launcher "+(fault=="marker"?"1.0.0":"7.8.9")+" - Windows x64"):
                            IO.Utf8.GetBytes("new "+name);
                        using(var writer=entry.Open()){
                            if(name=="Tomlyn.dll" && fault=="oversize"){
                                var block=new byte[1024*1024];
                                for(int i=0;i<33;i++)writer.Write(block,0,block.Length);
                            }else writer.Write(data,0,data.Length);
                        }
                    }
                    if(fault.StartsWith("extra:")){
                        using(var output=zip.CreateEntry(fault.Substring(6)).Open())output.WriteByte(1);
                    }
                }
                return bytes.ToArray();
            }
        }
        static void PortableUpdateTests(){
            string home=Directory.CreateDirectory(IO.Data("portable 更新")).FullName;
            string folder=Directory.CreateDirectory(Path.Combine(home,"旧版 1")).FullName;
            string launcher=Path.Combine(folder,"AIWhaleLauncher.exe"),marker=Path.Combine(folder,"portable.txt");
            string loader=Path.Combine(folder,"WebView2Loader.dll"),custom=Path.Combine(folder,"user.txt");
            string nested=Path.Combine(Directory.CreateDirectory(Path.Combine(folder,"licenses")).FullName,"custom.txt");
            foreach(var path in new[]{launcher,marker,loader,custom,nested})File.WriteAllText(path,"keep "+Path.GetFileName(path));
            var fixture=PortableFixtureExe(home);
            var complete=PortableArchive(fixture);
            Func<string> snapshot=()=>String.Join("\n",Directory.GetFiles(folder,"*",SearchOption.AllDirectories)
                .OrderBy(x=>x).Select(file=>file+IO.HashFile(file)+File.GetLastWriteTimeUtc(file).Ticks));
            string original=snapshot();
            int calls=0;
            Action<byte[],Action> apply=(zip,restart)=>{
                using(var stream=new MemoryStream(zip,false))PortableUpdate.Apply(folder,stream,"7.8.9",restart);
            };
            Func<byte[],bool> refused=zip=>Denied(()=>apply(zip,()=>calls++)) && calls==0 && original==snapshot();
            Test(new[]{"extra:../escape.txt","extra:licenses/../escape.txt","extra:other.dll","extra:tomlyn.dll",
                "extra:Tomlyn.dll","extra:LICENSE:stream","symlink","reparse","missing","oversize","marker"}
                .All(fault=>refused(PortableArchive(fixture,fault))) && !File.Exists(Path.Combine(home,"escape.txt")),
                "portable upgrade rejects traversal, duplicate files, special types, extra or missing files, oversize and wrong marker");
            Test(refused(complete.Take(complete.Length/2).ToArray()) &&
                refused(PortableArchive(File.ReadAllBytes(typeof(Suite).Assembly.Location))),
                "portable upgrade rejects truncated archive and incorrect executable version");
            using(var locked=new FileStream(launcher,FileMode.Open,FileAccess.Read,FileShare.Read)){
                Test(refused(complete),"locked final executable rolls back dependencies and newly added files");
            }
            Test(Denied(()=>apply(complete,()=>{
                calls++;
                if(File.ReadAllText(loader)!="new WebView2Loader.dll")calls++;
                throw new IOException("simulated restart failure");
            })) && calls==1 && snapshot()==original && Directory.GetDirectories(folder,".whale-update-*").Length==0,
                "restart failure restores original portable release and timestamps");
            bool verified=false;
            apply(complete,()=>{
                calls++;
                verified=File.ReadAllBytes(launcher).SequenceEqual(fixture) &&
                    File.ReadAllText(marker)=="AI Whale Launcher 7.8.9 - Windows x64" &&
                    File.ReadAllText(Path.Combine(folder,"licenses","NSIS.txt"))=="new licenses/NSIS.txt";
            });
            Test(verified && calls==2 && File.ReadAllText(custom)=="keep user.txt" &&
                File.ReadAllText(nested)=="keep custom.txt" && Directory.GetDirectories(folder,".whale-update-*").Length==0,
                "portable restart occurs once after the complete update and custom files survive");
            File.WriteAllText(loader,"previous loader");
            bool warned=false;
            try{
                apply(complete,()=>{File.WriteAllText(loader,"concurrent change");throw new IOException();});
            }catch(Notice note){warned=note.Message.Contains(".whale-update-");}
            var backup=Directory.GetDirectories(folder,".whale-update-*").Single();
            Test(warned && File.ReadAllText(loader)=="concurrent change" &&
                File.ReadAllText(Path.Combine(backup,"old","WebView2Loader.dll"))=="previous loader",
                "blocked rollback preserves concurrent changes and identifies the backup");
        }
    }
}
