// SPDX-License-Identifier: AGPL-3.0-only
// Exercise the actual worker in an archived v0.4.0 or v0.4.1-beta.1 launcher.
// No network or account operations. Packages.ps1 provides a fresh fixture,
// validates the old archives and opens the resulting WebView in isolation.
using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Diagnostics;
using System.Text.RegularExpressions;

static class PreviousUpdater {
    const BindingFlags Static=BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
    static Assembly updater;
    static object Call(string name,string method,params object[] args) {
        return updater.GetType("AIWhale."+name,true).GetMethod(method,Static).Invoke(null,args);
    }
    static void Check(bool b){if(!b)throw new InvalidDataException();}
    static void Run(string[] args){
        Check(args.Length==5 && (args[0]=="portable" || args[0]=="setup"));
        bool portable=args[0]=="portable";
        var folder=Path.GetFullPath(args[1]);
        string prior=args[3], expected=Path.GetFullPath(args[4]);
        bool beta=prior=="0.4.1-beta.1";
        Check(beta || prior=="0.4.0");
        var temp=Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory);
        Check(Regex.IsMatch(temp.Substring(Path.GetTempPath().Length),@"^AIWhalePackageTest-[a-f0-9]{32}\\$") &&
            temp.StartsWith(Path.GetTempPath(),StringComparison.OrdinalIgnoreCase) &&
            folder.StartsWith(temp,StringComparison.OrdinalIgnoreCase) &&
            expected.StartsWith(temp,StringComparison.OrdinalIgnoreCase));
        Check((expected!=folder)==(beta && !portable));
        var exe=Path.Combine(folder,"AIWhaleLauncher.exe");
        var oldVersion=FileVersionInfo.GetVersionInfo(exe).FileVersion;
        Check(beta?oldVersion=="0.4.1.1":oldVersion.StartsWith("0.4.0.",StringComparison.Ordinal));
        var old=Assembly.Load(File.ReadAllBytes(exe));
        using(var stream=old.GetManifestResourceStream("updater"))
        using(var memory=new MemoryStream()){
            stream.CopyTo(memory);
            updater=Assembly.Load(memory.ToArray());
        }
        var type=updater.GetType("AIWhale.Updates+Release",true);
        var release=Activator.CreateInstance(type,true);
        const string tag="v0.4.1";
        type.GetProperty("tag_name").SetValue(release,tag,null);
        Check((bool)Call("Updates","IsNewer",release,prior));
        var target=(string)Call("UpdateTarget","Destination",exe,portable);
        Check(target==expected);
        string newExe=Path.Combine(target,"AIWhaleLauncher.exe");
        bool acquired;
        using(var gate=new Mutex(true,@"Local\AIWhaleLauncher.Updating",out acquired)){
            Check(acquired);
            int starts=0;
            Action restart=()=>{
                Call("UpdateTarget","RequireVersion",newExe,"0.4.1");
                Check(FileVersionInfo.GetVersionInfo(newExe).FileVersion=="0.4.1.2");
                if(beta && !portable)Check(FileVersionInfo.GetVersionInfo(exe).FileVersion==oldVersion);
                starts++;
            };
            using(var file=(FileStream)Call("UpdateWorker","Package",args[2],tag,portable)){
                if(portable)Call("PortableUpdate","Apply",folder,file,"0.4.1",restart);
                else Call("InstalledUpdate","Apply",folder,target,file.Name,"0.4.1",restart);
            }
            Check(starts==1);
            gate.ReleaseMutex();
        }
        Console.WriteLine("PASS archived v{0} {1} worker verified signed v0.4.1, updated and requested one restart",prior,args[0]);
    }
    static int Main(string[] args){
        try{Run(args);return 0;}
        catch(Exception ex){Console.Error.WriteLine(ex.GetBaseException());return 1;}
    }
}
